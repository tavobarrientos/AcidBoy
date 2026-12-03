using System.Diagnostics;
using AcidBoy.Core;

namespace AcidBoy.Client;

/// <summary>Where a button press comes from; each source keeps its own state, and a button is down if any source holds it.</summary>
public enum InputSource { Touch, Gamepad }

/// <summary>
/// Runs a session on its own thread, for apps whose UI thread can't drive the emulator (the mobile app).
/// With sound on it is paced by audio like the desktop: it keeps about 50 ms queued in <see cref="Audio"/>,
/// which the platform's audio device drains. With sound off it runs at the console's 59.73 fps.
/// The UI reads the newest picture with <see cref="CopyFrame"/>.
/// </summary>
public sealed class EmulatorHost : IDisposable
{
    /// <summary>Stereo frames kept queued ahead of the audio device (~50 ms at 48 kHz), as on the desktop.</summary>
    public const int TargetBufferedFrames = 2400;
    /// <summary>Battery saves are written at most this often (frames), like the desktop.</summary>
    public const int SaveIntervalFrames = 120;
    private const int MaxFramesPerWake = 4;

    private static readonly double FrameTicks = Stopwatch.Frequency / GameBoy.FramesPerSecond;

    private readonly EmulatorSession _session;
    private readonly Thread _thread;
    private readonly object _emulation = new(); // held while frames run; Pause and Reset take it to touch the session
    private readonly object _frameLock = new();
    private readonly ManualResetEventSlim _resume = new(false);
    private readonly FrameBlender _blender = new();
    private readonly float[] _scratch = new float[4096];
    private readonly int[] _inputs = new int[2];
    private uint[] _frame = [];
    private int _frameWidth, _frameHeight;
    private long _frameVersion;
    private int _framesSinceSave;
    private long _nextFrameAt;
    private uint[] _palette = Ppu.GreenPalette;
    private volatile bool _running = true;
    private volatile bool _paused = true;
    private volatile bool _soundEnabled = true;
    private volatile bool _rumble;
    private volatile int _fastForward = 1;
    private bool? _sgbBorder;

    public EmulatorHost(EmulatorSession session, int sampleRate = 48000)
    {
        _session = session;
        Audio = new AudioRingBuffer(sampleRate); // 0.5 s of stereo samples
        _thread = new Thread(Loop) { IsBackground = true, Name = "AcidBoy emulation" };
        _thread.Start();
    }

    public EmulatorSession Session => _session;

    /// <summary>Samples for the audio device; empty while paused or with sound off.</summary>
    public AudioRingBuffer Audio { get; }

    public bool IsPaused => _paused;

    /// <summary>A rumble cartridge (MBC5) has its motor on.</summary>
    public bool RumbleActive => _rumble;

    /// <summary>Off: no samples are produced and the clock paces the emulation.</summary>
    public bool SoundEnabled
    {
        get => _soundEnabled;
        set
        {
            if (_soundEnabled == value) return;
            lock (_emulation)
            {
                _soundEnabled = value;
                _nextFrameAt = Stopwatch.GetTimestamp();
            }
            if (!value) Audio.Clear();
        }
    }

    /// <summary>Show the average of the last two frames (see <see cref="FrameBlender"/>).</summary>
    public bool Blending { get; set; }

    /// <summary>The colors for original Game Boy games.</summary>
    public uint[] DmgPalette
    {
        get => _palette;
        set
        {
            lock (_emulation)
            {
                _palette = value;
                _session.GameBoy.Ppu.DmgPalette = value;
            }
        }
    }

    public void SetButton(InputSource source, Button button, bool pressed)
    {
        int bit = 1 << (int)button;
        int index = (int)source;
        int current, updated;
        do
        {
            current = Volatile.Read(ref _inputs[index]);
            updated = pressed ? current | bit : current & ~bit;
        } while (Interlocked.CompareExchange(ref _inputs[index], updated, current) != current);
    }

    /// <summary>Releases every button a source holds (its controller went away, the touch was cancelled).</summary>
    public void ReleaseAll(InputSource source) => Interlocked.Exchange(ref _inputs[(int)source], 0);

    /// <summary>The buttons currently down, one bit per <see cref="Button"/>.</summary>
    public int Buttons => Volatile.Read(ref _inputs[0]) | Volatile.Read(ref _inputs[1]);

    /// <summary>
    /// Shows or hides the Super Game Boy border at once (SGB models only; it changes the frame size). Kept across
    /// <see cref="Reset"/>.
    /// </summary>
    public bool SgbBorder
    {
        set
        {
            lock (_emulation)
            {
                _sgbBorder = value;
                if (_session.GameBoy.Sgb is { } sgb) sgb.BorderEnabled = value;
            }
        }
    }

    /// <summary>
    /// How many frames run for each one at normal speed: 1 is normal, more fast-forwards. Only the normal-speed
    /// frame's sound is played.
    /// </summary>
    public int FastForward
    {
        get => _fastForward;
        set => _fastForward = Math.Max(1, value);
    }

    /// <summary>Starts or continues the emulation.</summary>
    /// <summary>Does nothing once disposed.</summary>
    public void Resume()
    {
        if (!_paused || !_running) return;
        lock (_emulation) _nextFrameAt = Stopwatch.GetTimestamp();
        _paused = false;
        _resume.Set();
    }

    /// <summary>Stops after the current frame and writes the battery save if it changed.</summary>
    /// <summary>Stops the emulation and writes the save; does nothing once disposed (the page closing after Quit).</summary>
    public void Pause()
    {
        if (!_running) return;
        _paused = true;
        _resume.Reset();
        lock (_emulation) _session.SaveIfDirty();
        Audio.Clear();
    }

    /// <summary>
    /// Power-cycles the console (the battery save is written first). New <paramref name="options"/> take effect,
    /// such as another hardware model; without them the console restarts as it was.
    /// </summary>
    public void Reset(GameBoyOptions? options = null)
    {
        lock (_emulation)
        {
            _session.SaveIfDirty();
            _session.Reset(options);
            _session.GameBoy.Ppu.DmgPalette = _palette;
            if (_sgbBorder is { } border && _session.GameBoy.Sgb is { } sgb) sgb.BorderEnabled = border;
            _blender.Reset();
        }
        Audio.Clear();
    }

    /// <summary>
    /// Copies the newest picture (RGBA pixels, see <see cref="GameBoy.FrameBuffer"/>) into <paramref name="destination"/>,
    /// resizing it when the frame size changed. Returns a number that grows with every new frame (0: none yet).
    /// </summary>
    public long CopyFrame(ref uint[] destination, out int width, out int height)
    {
        lock (_frameLock)
        {
            width = _frameWidth;
            height = _frameHeight;
            if (_frameVersion == 0) return 0;
            if (destination.Length != _frame.Length) destination = new uint[_frame.Length];
            _frame.CopyTo(destination, 0);
            return _frameVersion;
        }
    }

    /// <summary>The number of the newest frame, to skip redrawing when nothing changed.</summary>
    public long FrameVersion
    {
        get { lock (_frameLock) return _frameVersion; }
    }

    private void Loop()
    {
        while (_running)
        {
            if (_paused)
            {
                _resume.Wait();
                continue;
            }

            int ran = 0;
            long waitTicks = 0;
            lock (_emulation)
            {
                if (_paused || !_running) continue;
                if (_soundEnabled)
                {
                    while (ran < MaxFramesPerWake && Audio.AvailableFrames < TargetBufferedFrames)
                    {
                        RunFrame();
                        ran++;
                    }
                }
                else
                {
                    long now = Stopwatch.GetTimestamp();
                    if (now >= _nextFrameAt)
                    {
                        RunFrame();
                        ran++;
                        _nextFrameAt += (long)FrameTicks;
                        // Far behind (the app was busy): start over instead of racing to catch up.
                        if (now - _nextFrameAt > 4 * FrameTicks) _nextFrameAt = now + (long)FrameTicks;
                    }
                    else
                    {
                        waitTicks = _nextFrameAt - now;
                    }
                }
            }

            if (ran == 0)
                Thread.Sleep(Math.Clamp((int)(waitTicks * 1000 / Stopwatch.Frequency), 1, 16));
        }
    }

    private void RunFrame()
    {
        GameBoy gb = _session.GameBoy;
        int buttons = Buttons;
        for (int b = 0; b <= (int)Button.Start; b++)
            gb.SetButton((Button)b, (buttons & (1 << b)) != 0);

        // Fast-forward: the extra frames run silently, so the sound keeps its pitch and pacing.
        for (int extra = _fastForward - 1; extra > 0; extra--)
        {
            gb.RunFrame();
            gb.Apu.DiscardSamples();
        }

        gb.RunFrame();

        if (_soundEnabled)
        {
            int count;
            while ((count = gb.Apu.ReadSamples(_scratch)) > 0)
                Audio.Write(_scratch.AsSpan(0, count));
        }
        else
        {
            gb.Apu.DiscardSamples();
        }

        PublishFrame(gb);
        _rumble = _session.Cartridge.RumbleActive;

        if (++_framesSinceSave >= SaveIntervalFrames)
        {
            _framesSinceSave = 0;
            _session.SaveIfDirty();
        }
    }

    private void PublishFrame(GameBoy gb)
    {
        ReadOnlySpan<uint> pixels = gb.FrameBuffer;
        if (Blending)
        {
            _blender.Push(pixels);
            pixels = _blender.Output;
        }
        lock (_frameLock)
        {
            if (_frame.Length != pixels.Length) _frame = new uint[pixels.Length];
            pixels.CopyTo(_frame);
            _frameWidth = gb.FrameWidth;
            _frameHeight = gb.FrameHeight;
            _frameVersion++;
        }
    }

    /// <summary>Stops the thread and writes the battery save (always, to keep a real-time clock current).</summary>
    public void Dispose()
    {
        if (!_running) return;
        _running = false;
        _resume.Set();
        _thread.Join(TimeSpan.FromSeconds(2));
        lock (_emulation) _session.SaveIfDirty(force: true);
        _resume.Dispose();
    }
}
