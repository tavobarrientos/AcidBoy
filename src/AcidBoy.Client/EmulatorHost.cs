using System.Diagnostics;
using AcidBoy.Client.Link;
using AcidBoy.Client.SaveStates;
using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GB.Link;

namespace AcidBoy.Client;

/// <summary>What <see cref="EmulatorHost.RunBenchmark"/> measured: <see cref="Speed"/> is 1 at real time.</summary>
public readonly record struct BenchmarkResult(long Frames, double Seconds, double FramesPerSecond, double Speed);

/// <summary>Where a button press comes from; each source keeps its own state, and a button is down if any source holds it.</summary>
public enum InputSource { Touch, Gamepad }

/// <summary>
/// Runs a session on its own thread, for apps whose UI thread can't drive the emulator (the mobile app).
/// With sound on it is paced by audio like the desktop: it keeps about 50 ms queued in <see cref="Audio"/>,
/// which the platform's audio device drains. With sound off it runs at the console's frame rate
/// (<see cref="IEmulator.FramesPerSecond"/>).
/// The UI reads the newest picture with <see cref="CopyFrame(ref uint[], out int, out int)"/>.
/// <para>
/// <b>Link cable</b>, like the desktop: a second game in the same host (<see cref="AttachPartner"/>; console 1,
/// played by player 1) or a partner across a <see cref="NetworkLink"/> (<see cref="AttachNetwork"/>), for any console
/// with a link port (<see cref="ILinkPort"/>), both ends the same family. The link's methods are only called on the emulation thread, under the same lock as the frames.
/// A network link that turns mirrored (<see cref="LinkMode.Mirrored"/>) runs both consoles here: the partner's is a
/// hidden copy made with <see cref="EmulatorSession.CreateCopy"/>, which never writes a file, and only this player's
/// console is shown and heard. Resetting while mirrored ends the link (the partner's copy of this console would differ).
/// </para>
/// </summary>
public sealed class EmulatorHost : IDisposable
{
    /// <summary>Stereo frames kept queued ahead of the audio device (~50 ms at 48 kHz), as on the desktop.</summary>
    public const int TargetBufferedFrames = 2400;
    /// <summary>Battery saves are written at most this often (frames), like the desktop.</summary>
    public const int SaveIntervalFrames = 120;
    /// <summary>Players with their own buttons: player 0 plays console 0, player 1 the linked second game.</summary>
    public const int MaxPlayers = 2;
    private const int MaxFramesPerWake = 4;
    private const int SourceCount = 2;
    /// <summary>How long a network frame may wait for the partner, as on the desktop.</summary>
    private const int NetworkWaitMs = 8;

    private readonly EmulatorSession _session;
    private readonly double _frameTicks; // Stopwatch ticks per frame at the console's rate
    private readonly Thread _thread;
    private readonly object _emulation = new(); // held while frames run; Pause and Reset take it to touch the session
    private readonly object _frameLock = new();
    private readonly ManualResetEventSlim _resume = new(false);
    private readonly Screen[] _screens = [new(), new()];
    private readonly float[] _scratch = new float[4096];
    private readonly int[] _inputs = new int[MaxPlayers * SourceCount];
    private long _frameVersion;
    private int _framesSinceSave;
    private long _nextFrameAt;
    private uint[] _palette = Ppu.GreenPalette;
    private volatile bool _running = true;
    private volatile bool _paused = true;
    private volatile bool _soundEnabled = true;
    private volatile bool _rumble;
    private volatile int _fastForward = 1;
    private volatile int _audioConsole;
    private bool? _sgbBorder;

    // Scripted input (automation): steps of "hold these buttons for N frames", consumed one emulated frame at a time.
    private readonly object _scriptLock = new();
    private readonly Queue<ScriptStep> _script = new();
    private ScriptStep? _step;
    private long _framesRun;

    // Benchmark (automation): frames run unpaced until the deadline, the sound discarded.
    private Benchmark? _bench; // set under _emulation

    private sealed class Benchmark(long ticks, TaskCompletionSource<BenchmarkResult> done)
    {
        public readonly long Ticks = ticks;
        public readonly TaskCompletionSource<BenchmarkResult> Done = done;
        public long StartedAt, StartFrames;
    }

    private sealed class ScriptStep(int buttons, int frames, TaskCompletionSource? done)
    {
        public readonly int Buttons = buttons;
        public int Remaining = frames;
        public readonly TaskCompletionSource? Done = done;
    }

    // Link cable; changed under _emulation.
    private volatile EmulatorSession? _partner;
    private LocalLink? _localLink;
    private volatile NetworkLink? _net;
    private Action<IEmulator>? _netFrameDone; // with _net, under _emulation
    private long _netCycles; // cycles run in lockstep since the last whole frame, under _emulation

    private sealed class Screen
    {
        public readonly FrameBlender Blender = new();
        public uint[] Frame = [];
        public int Width, Height;
    }

    public EmulatorHost(EmulatorSession session, int sampleRate = 48000)
    {
        _session = session;
        _frameTicks = Stopwatch.Frequency / session.Emulator.FramesPerSecond;
        Audio = new AudioRingBuffer(sampleRate); // 0.5 s of stereo samples
        _thread = new Thread(Loop) { IsBackground = true, Name = "AcidBoy emulation" };
        _thread.Start();
    }

    public EmulatorSession Session => _session;

    /// <summary>The second game linked in this host (console 1), or null.</summary>
    public EmulatorSession? Partner => _partner;

    /// <summary>
    /// The network link plugged in, or null. The UI may read its status (<see cref="NetworkLink.State"/>,
    /// <see cref="NetworkLink.Stalled"/>, <see cref="NetworkLink.PeerTitle"/>, ...); everything else is the host's.
    /// </summary>
    public NetworkLink? Network => _net;

    /// <summary>Any link cable is plugged in (fast-forward is off then, as on the desktop).</summary>
    public bool Linked => _partner is not null || _net is not null;

    /// <summary>
    /// Raised on the emulation thread when the network link closes, with the reason (null for a normal close).
    /// The host has already unplugged it and keeps running alone.
    /// </summary>
    public event Action<string?>? LinkClosed;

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

    /// <summary>
    /// Which console is heard while two games are linked here (0 or 1); the other is muted, like the
    /// desktop's focused side.
    /// </summary>
    public int AudioConsole
    {
        get => _audioConsole;
        set => _audioConsole = Math.Clamp(value, 0, 1);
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
                ApplyPalette(_session.Emulator);
                if (_partner is { } partner) ApplyPalette(partner.Emulator);
            }
        }
    }

    /// <summary>Presses or releases a button of player 0.</summary>
    public void SetButton(InputSource source, Button button, bool pressed) => SetButton(0, source, button, pressed);

    /// <summary>Presses or releases a button of <paramref name="player"/> (0 or 1).</summary>
    public void SetButton(int player, InputSource source, Button button, bool pressed)
    {
        int bit = 1 << (int)button;
        int index = Index(player, source);
        int current, updated;
        do
        {
            current = Volatile.Read(ref _inputs[index]);
            updated = pressed ? current | bit : current & ~bit;
        } while (Interlocked.CompareExchange(ref _inputs[index], updated, current) != current);
    }

    /// <summary>Releases every button a source holds for every player (its controller went away, the touch was cancelled).</summary>
    public void ReleaseAll(InputSource source)
    {
        for (int player = 0; player < MaxPlayers; player++) ReleaseAll(player, source);
    }

    /// <summary>Releases every button a source holds for one player.</summary>
    public void ReleaseAll(int player, InputSource source) => Interlocked.Exchange(ref _inputs[Index(player, source)], 0);

    /// <summary>The buttons player 0 holds, one bit per <see cref="Button"/>.</summary>
    public int Buttons => PlayerButtons(0);

    /// <summary>The buttons <paramref name="player"/> holds, from every source.</summary>
    public int PlayerButtons(int player)
    {
        int buttons = 0;
        for (int source = 0; source < SourceCount; source++) buttons |= Volatile.Read(ref _inputs[Index(player, (InputSource)source)]);
        return buttons;
    }

    private static int Index(int player, InputSource source)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(player);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(player, MaxPlayers);
        return player * SourceCount + (int)source;
    }

    // ------------------------------------------------------------------ automation

    /// <summary>Frames console 0 has run, fast-forwarded ones included.</summary>
    public long FramesRun => Interlocked.Read(ref _framesRun);

    /// <summary>
    /// Queues scripted input for player 0: each step holds <c>Buttons</c> (one bit per <see cref="Button"/>, 0 for
    /// none) for exactly <c>Frames</c> emulated frames, after any steps already queued. It adds to what the player
    /// holds and counts fast-forwarded frames, so timing is exact at any speed. The task completes after the last
    /// frame of the last step, and is cancelled when the host is disposed or the script is cleared.
    /// </summary>
    public Task RunScript(IEnumerable<(int Buttons, int Frames)> steps)
    {
        var list = steps.Where(s => s.Frames > 0).ToList();
        if (list.Count == 0 || !_running) return _running ? Task.CompletedTask : Task.FromCanceled(new CancellationToken(true));
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_scriptLock)
        {
            for (int i = 0; i < list.Count; i++)
                _script.Enqueue(new ScriptStep(list[i].Buttons, list[i].Frames, i == list.Count - 1 ? done : null));
        }
        return done.Task;
    }

    /// <summary>Drops the queued scripted input; pending <see cref="RunScript"/> tasks are cancelled.</summary>
    public void ClearScript()
    {
        lock (_scriptLock)
        {
            _step?.Done?.TrySetCanceled();
            _step = null;
            while (_script.TryDequeue(out var step)) step.Done?.TrySetCanceled();
        }
    }

    /// <summary>
    /// Runs <paramref name="read"/> on console 0 between frames (under the emulation lock), for tools that watch
    /// game state, such as <see cref="IMemoryInspector.Peek"/>.
    /// </summary>
    public T Inspect<T>(Func<IEmulator, T> read)
    {
        lock (_emulation) return read(_session.Emulator);
    }

    /// <summary>
    /// Runs the game as fast as it goes for <paramref name="duration"/>: no pacing, the sound produced and thrown
    /// away, the picture still published. Normal play (or the pause) continues afterwards. The task gives the frames
    /// run and the speed against the console's frame rate; it is cancelled when the host is disposed.
    /// </summary>
    public Task<BenchmarkResult> RunBenchmark(TimeSpan duration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        var done = new TaskCompletionSource<BenchmarkResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_emulation)
        {
            if (!_running) return Task.FromCanceled<BenchmarkResult>(new CancellationToken(true));
            if (_bench is not null) throw new InvalidOperationException("a benchmark is already running");
            _bench = new Benchmark((long)(duration.TotalSeconds * Stopwatch.Frequency), done);
        }
        _resume.Set(); // wakes a paused loop
        return done.Task;
    }

    /// <summary>Runs benchmark frames for up to ~16 ms, under <see cref="_emulation"/>; finishes the benchmark at its end.</summary>
    private void RunBenchmarkSlice(Benchmark bench)
    {
        long now = Stopwatch.GetTimestamp();
        if (bench.StartedAt == 0)
        {
            bench.StartedAt = now;
            bench.StartFrames = FramesRun;
            Audio.Clear();
        }
        long sliceEnd = now + Stopwatch.Frequency / 60;
        long end = bench.StartedAt + bench.Ticks;
        while (now < end && now < sliceEnd)
        {
            if (!RunFrame(out _)) break; // waiting for a network partner
            now = Stopwatch.GetTimestamp();
        }
        if (now < end) return;
        _bench = null;
        _nextFrameAt = now;
        double seconds = (double)(now - bench.StartedAt) / Stopwatch.Frequency;
        long frames = FramesRun - bench.StartFrames;
        double fps = frames / seconds;
        if (_paused) _resume.Reset(); // RunBenchmark woke the paused loop
        bench.Done.TrySetResult(new BenchmarkResult(frames, seconds, fps, fps / _session.Emulator.FramesPerSecond));
    }

    /// <summary>The scripted buttons for the frame about to run (0 when nothing is queued).</summary>
    private int ScriptButtons()
    {
        lock (_scriptLock)
        {
            if (_step is null && !_script.TryDequeue(out _step)) return 0;
            return _step.Buttons;
        }
    }

    /// <summary>A frame ran: counts it against the current step and finishes the step after its last frame.</summary>
    private void ScriptFrameDone()
    {
        Interlocked.Increment(ref _framesRun);
        lock (_scriptLock)
        {
            if (_step is null || --_step.Remaining > 0) return;
            _step.Done?.TrySetResult();
            _step = null;
        }
    }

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
                ApplyBorder(_session.Emulator);
                if (_partner is { } partner) ApplyBorder(partner.Emulator);
            }
        }
    }

    /// <summary>
    /// How many frames run for each one at normal speed: 1 is normal, more fast-forwards. Only the normal-speed
    /// frame's sound is played. Ignored while a link cable is plugged in.
    /// </summary>
    public int FastForward
    {
        get => _fastForward;
        set => _fastForward = Math.Max(1, value);
    }

    /// <summary>Starts or continues the emulation. Does nothing once disposed.</summary>
    public void Resume()
    {
        if (!_paused || !_running) return;
        lock (_emulation) _nextFrameAt = Stopwatch.GetTimestamp();
        _paused = false;
        _resume.Set();
    }

    /// <summary>
    /// Stops after the current frame and writes the battery saves if they changed. Does nothing once disposed
    /// (the page closing after Quit). A network link stays connected and tells the partner this side is paused.
    /// </summary>
    public void Pause()
    {
        if (!_running) return;
        _paused = true;
        _resume.Reset();
        lock (_emulation)
        {
            _session.SaveIfDirty();
            _partner?.SaveIfDirty();
        }
        Audio.Clear();
    }

    /// <summary>
    /// Power-cycles the console, and the linked second game (the battery saves are written first). New
    /// <paramref name="options"/> take effect, such as another hardware model; without them the consoles restart as
    /// they were. The link cable stays plugged in.
    /// </summary>
    public void Reset(EmulatorOptions? options = null) => Reset(session => session.Reset(options));

    private void Reset(Action<EmulatorSession> reset)
    {
        lock (_emulation)
        {
            ResetSession(_session, reset, _screens[0]);
            if (_partner is { } partner) ResetSession(partner, reset, _screens[1]);
            Relink();
        }
        Audio.Clear();
    }

    private void ResetSession(EmulatorSession session, Action<EmulatorSession> reset, Screen screen)
    {
        session.SaveIfDirty();
        reset(session);
        ApplyPalette(session.Emulator);
        ApplyBorder(session.Emulator);
        screen.Blender.Reset();
    }

    private void ApplyPalette(IEmulator emulator)
    {
        if (emulator is IHasMonochromePalette monochrome) monochrome.DmgPalette = _palette;
    }

    private void ApplyBorder(IEmulator emulator)
    {
        if (_sgbBorder is { } border && emulator is IHasBorder { HasBorder: true } frame) frame.BorderEnabled = border;
    }

    /// <summary>The link port a cable plugs into.</summary>
    private static ILinkPort LinkConsole(EmulatorSession session, string link) =>
        session.Emulator as ILinkPort ?? throw new InvalidOperationException($"The {link} needs a console with a link port; '{session.DisplayName}' has none.");

    private static string FamilyName(ConsoleFamily family) => family == ConsoleFamily.GameBoyAdvance ? "Game Boy Advance" : "Game Boy";

    /// <summary>Plugs the cable into the current consoles again (a reset creates new ones).</summary>
    private void Relink()
    {
        _localLink?.Disconnect();
        _localLink = _partner is { } partner
            ? new LocalLink(LinkConsole(_session, "link cable"), LinkConsole(partner, "link cable"))
            : null;
        _net?.Attach(LinkConsole(_session, "network link"));
    }

    // ------------------------------------------------------------------ save states

    /// <summary>The clock save states are dated with.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>The game can save and load states now: its console supports them, no link is plugged in and no benchmark runs.</summary>
    public bool CanUseStates => _running && _session.Emulator is ISaveStates && !Linked && _bench is null;

    /// <exception cref="InvalidOperationException">States can't be used now, with a message for the player.</exception>
    private void EnsureStates()
    {
        if (!_running) throw new InvalidOperationException("The game is closed.");
        if (Linked) throw new InvalidOperationException("Save states are off while linked.");
        if (_bench is not null) throw new InvalidOperationException("Save states are off during a benchmark.");
        if (_session.Emulator is not ISaveStates) throw new InvalidOperationException("This game can't use save states.");
    }

    /// <summary>
    /// Saves the game's state into a slot of <paramref name="store"/>, on a background task: the state is taken
    /// between frames, the file written outside the emulation lock.
    /// </summary>
    /// <exception cref="InvalidOperationException">States can't be used now (<see cref="CanUseStates"/>).</exception>
    public Task SaveStateAsync(SaveStateStore store, int slot)
    {
        ArgumentNullException.ThrowIfNull(store);
        store.PathFor(slot); // checks the slot number
        EnsureStates();
        return Task.Run(() =>
        {
            SaveStateHeader header;
            byte[] state;
            lock (_emulation)
            {
                EnsureStates();
                (header, state) = SaveStateFile.Capture(_session.Emulator, _session.RomSha1, Time.GetUtcNow());
            }
            store.Write(slot, header, state);
        });
    }

    /// <summary>
    /// Loads a slot of <paramref name="store"/> into the game, on a background task. The file is read outside the
    /// emulation lock; the game's <c>.sav</c> is backed up before the store's first load. The sound queued so far is
    /// dropped and the loaded picture is published at once, also while paused. If the core refuses the state partway,
    /// the game is put back as it was (or reset).
    /// </summary>
    /// <exception cref="InvalidOperationException">States can't be used now (<see cref="CanUseStates"/>).</exception>
    /// <exception cref="StateException">The slot is empty, damaged or for another game, or the core refused it.</exception>
    public Task LoadStateAsync(SaveStateStore store, int slot)
    {
        ArgumentNullException.ThrowIfNull(store);
        store.PathFor(slot);
        EnsureStates();
        return Task.Run(() =>
        {
            var (header, state) = store.Read(slot);
            lock (_emulation)
            {
                EnsureStates();
                // The .sav on disk may be behind the game's battery RAM; keep the newest one as the backup.
                _session.SaveIfDirty();
                store.BackupBatterySaveOnce();
                try
                {
                    // A half-loaded console's battery RAM must not reach the .sav: no SaveIfDirty before this reset.
                    SaveStateStore.Apply(_session, header, state, () => _session.Reset());
                    // The cartridge's clock kept going since the state was made, as it does when a .sav is loaded.
                    (_session.Emulator as ICatchUpClock)?.CatchUpClock(Time.GetUtcNow() - header.SavedAt);
                }
                finally
                {
                    // Loaded, put back or reset: the picture and the sound start over from here.
                    IEmulator emulator = _session.Emulator;
                    ApplyPalette(emulator);
                    ApplyBorder(emulator);
                    emulator.Audio.DiscardSamples();
                    _screens[0].Blender.Reset();
                    _nextFrameAt = Stopwatch.GetTimestamp();
                    PublishFrames(emulator, null);
                }
            }
            Audio.Clear();
        });
    }

    // ------------------------------------------------------------------ time away

    private DateTimeOffset? _leftAt;

    /// <summary>The app went to the background, or the device to sleep: remembers when, for <see cref="Return"/>.</summary>
    public void Leave()
    {
        lock (_emulation) _leftAt ??= Time.GetUtcNow();
    }

    /// <summary>
    /// The app is back: the cartridge's clock catches up on the time since <see cref="Leave"/>. Not while linked, where
    /// both consoles must keep the same time. Does nothing when the app wasn't away.
    /// </summary>
    public void Return()
    {
        lock (_emulation)
        {
            if (_leftAt is not { } leftAt) return;
            _leftAt = null;
            if (_running && !Linked) (_session.Emulator as ICatchUpClock)?.CatchUpClock(Time.GetUtcNow() - leftAt);
        }
    }

    // ------------------------------------------------------------------ link cable

    /// <summary>
    /// Links a second game in this host (console 1, played by player 1), like the desktop's "two games in this
    /// window". Any other link is unplugged first. The partner's palette and border follow this host's.
    /// </summary>
    /// <exception cref="InvalidOperationException">Either game's console has no link port, or they are different families.</exception>
    public void AttachPartner(EmulatorSession partner)
    {
        ArgumentNullException.ThrowIfNull(partner);
        if (ReferenceEquals(partner, _session)) throw new ArgumentException("The partner must be a second session", nameof(partner));
        LinkConsole(_session, "link cable");
        LinkConsole(partner, "link cable");
        if (partner.Emulator.Family != _session.Emulator.Family)
            throw new InvalidOperationException($"The link cable joins two games of the same console: '{partner.DisplayName}' is a " +
                                                $"{FamilyName(partner.Emulator.Family)} game, '{_session.DisplayName}' a {FamilyName(_session.Emulator.Family)} game.");
        lock (_emulation)
        {
            DetachLocked();
            ApplyPalette(partner.Emulator);
            ApplyBorder(partner.Emulator);
            _screens[1].Blender.Reset();
            _partner = partner;
            Relink();
        }
    }

    /// <summary>
    /// Plugs in a network link (direct TCP, Bluetooth LE or a relay). Any other link is unplugged first. The game
    /// runs alone until the link connects; from then on frames run in lockstep with the partner. The host owns the
    /// link: <see cref="DetachLink"/> and <see cref="Dispose"/> dispose it.
    /// </summary>
    /// <param name="frameDone">
    /// Called on the emulation thread, under the host's lock, after every frame (or part of one) that ran in lockstep
    /// with the partner, or every mirrored frame, for as long as this link is plugged in. AcidBoy Online reads the game's memory there to
    /// track results.
    /// </param>
    /// <exception cref="InvalidOperationException">The game's console has no link port.</exception>
    public void AttachNetwork(NetworkLink link, Action<IEmulator>? frameDone = null)
    {
        ArgumentNullException.ThrowIfNull(link);
        LinkConsole(_session, "network link");
        lock (_emulation)
        {
            DetachLocked();
            _net = link;
            _netFrameDone = frameDone;
            _netCycles = 0;
            link.MirrorPartnerFactory ??= _session.CreateCopy; // the hidden copy of the partner's console, if it mirrors
            link.Closed += OnNetworkClosed;
            link.Attach(LinkConsole(_session, "network link"));
        }
    }

    /// <summary>Unplugs whatever link is plugged in: says goodbye to a network partner, saves and drops the second game.</summary>
    public void DetachLink()
    {
        lock (_emulation) DetachLocked();
    }

    private void DetachLocked()
    {
        _netFrameDone = null;
        if (_net is { } net)
        {
            _net = null;
            net.Closed -= OnNetworkClosed;
            net.Dispose();
        }
        _localLink?.Disconnect();
        _localLink = null;
        if (_partner is { } partner)
        {
            _partner = null;
            partner.SaveIfDirty(force: true);
            lock (_frameLock) _screens[1].Width = _screens[1].Height = 0;
        }
        _audioConsole = 0;
    }

    /// <summary>On the emulation thread, from <see cref="NetworkLink.Poll"/>.</summary>
    private void OnNetworkClosed(NetworkLink link)
    {
        if (!ReferenceEquals(link, _net)) return;
        string? error = link.Error;
        lock (_emulation)
        {
            _net = null;
            _netFrameDone = null;
            link.Closed -= OnNetworkClosed;
            link.Dispose();
        }
        LinkClosed?.Invoke(error);
    }

    /// <summary>Keeps a network link alive while the emulation doesn't run: answers the partner and sends heartbeats.</summary>
    private void PollNetwork(LinkActivity activity)
    {
        lock (_emulation)
        {
            if (_net is not { } net) return;
            net.SetActivity(activity);
            net.Poll();
        }
    }

    // ------------------------------------------------------------------ frames

    /// <summary>
    /// Copies the newest picture of console 0 (RGBA pixels, see <see cref="IEmulator.FrameBuffer"/>) into
    /// <paramref name="destination"/>, resizing it when the frame size changed. Returns a number that grows with every
    /// new frame (0: none yet).
    /// </summary>
    public long CopyFrame(ref uint[] destination, out int width, out int height) => CopyFrame(0, ref destination, out width, out height);

    /// <summary>
    /// Copies the newest picture of <paramref name="console"/>: 0 is this host's game, 1 the linked second game
    /// (width and height are 0 when there is none).
    /// </summary>
    public long CopyFrame(int console, ref uint[] destination, out int width, out int height)
    {
        var screen = _screens[Math.Clamp(console, 0, 1)];
        lock (_frameLock)
        {
            width = screen.Width;
            height = screen.Height;
            if (_frameVersion == 0 || width == 0) return 0;
            if (destination.Length != screen.Frame.Length) destination = new uint[screen.Frame.Length];
            screen.Frame.CopyTo(destination, 0);
            return _frameVersion;
        }
    }

    /// <summary>The number of the newest frame (of both consoles), to skip redrawing when nothing changed.</summary>
    public long FrameVersion
    {
        get { lock (_frameLock) return _frameVersion; }
    }

    private void Loop()
    {
        while (_running)
        {
            if (_paused && _bench is null)
            {
                // A network partner still needs answers and heartbeats; otherwise only wake to notice a new link.
                if (_net is null) _resume.Wait(250);
                else
                {
                    PollNetwork(LinkActivity.Paused);
                    _resume.Wait(16);
                }
                continue;
            }

            int ran = 0;
            long waitTicks = 0;
            lock (_emulation)
            {
                if (!_running) continue;
                if (_bench is { } bench)
                {
                    RunBenchmarkSlice(bench);
                    continue;
                }
                if (_paused) continue;
                _net?.SetActivity(LinkActivity.Running);
                if (_soundEnabled)
                {
                    while (ran < MaxFramesPerWake && Audio.AvailableFrames < TargetBufferedFrames)
                    {
                        bool progressed = RunFrame(out bool complete);
                        if (progressed) ran++;
                        if (!complete) break; // waiting for the network partner
                    }
                }
                else
                {
                    long now = Stopwatch.GetTimestamp();
                    if (now >= _nextFrameAt)
                    {
                        if (RunFrame(out _)) ran++;
                        _nextFrameAt += (long)_frameTicks;
                        // Far behind (the app was busy, or the partner held us back): start over instead of racing.
                        if (now - _nextFrameAt > 4 * _frameTicks) _nextFrameAt = now + (long)_frameTicks;
                    }
                    else
                    {
                        waitTicks = _nextFrameAt - now;
                    }
                }
                if (ran == 0) _net?.Poll(); // nothing ran (no audio room, early): still answer the partner
            }

            if (ran == 0)
                Thread.Sleep(Math.Clamp((int)(waitTicks * 1000 / Stopwatch.Frequency), 1, 16));
        }
    }

    /// <summary>
    /// Emulates one frame: alone, interleaved with the linked second game, or in lockstep with the network partner
    /// (which may stop it early; <paramref name="complete"/> is then false). Returns false if nothing ran.
    /// </summary>
    private bool RunFrame(out bool complete)
    {
        complete = true;
        IEmulator emulator = _session.Emulator;
        EmulatorSession? partner = _partner;
        IEmulator? second = partner?.Emulator;
        int buttons = PlayerButtons(0);
        // The link may close inside (its Closed handler clears _net), so keep our own reference.
        NetworkLink? net = _net is { State: LinkState.Connected } connected ? connected : null;
        bool mirrored = net is { Mode: LinkMode.Mirrored };
        if (!mirrored)
        {
            ApplyButtons(emulator, buttons | ScriptButtons());
            if (second is not null) ApplyButtons(second, PlayerButtons(1));
        }

        if (mirrored)
        {
            // Both consoles run here; this player's buttons go to the partner too and take effect a few frames later.
            if (!net!.RunMirroredFrame(buttons | ScriptButtons(), out complete)) return false;
            _netFrameDone?.Invoke(emulator);
            ScriptFrameDone();
        }
        else if (net is not null)
        {
            var port = (ILinkPort)emulator; // AttachNetwork and Relink made sure of it
            long cycles = LinkStepping.RunNetworkFrame(net, port, NetworkWaitMs, out complete);
            if (cycles == 0) return false;
            _netFrameDone?.Invoke(emulator);
            // A partner can hold the game back partway through a frame (a GBA child follows its parent's clock), so
            // scripts count whole frames of cycles, not calls that happened to run a whole frame.
            _netCycles += cycles;
            while (_netCycles >= port.CyclesPerFrame)
            {
                _netCycles -= port.CyclesPerFrame;
                ScriptFrameDone();
            }
        }
        else if (second is not null)
        {
            LinkStepping.RunLocalFrame((ILinkPort)emulator, (ILinkPort)second); // AttachPartner made sure of it
            ScriptFrameDone();
        }
        else
        {
            // Fast-forward: the extra frames run silently, so the sound keeps its pitch and pacing. Scripted input
            // is applied to each of them, so a script's timing doesn't depend on the speed.
            for (int extra = _net is null ? _fastForward - 1 : 0; extra > 0; extra--)
            {
                emulator.RunFrame();
                ScriptFrameDone();
                emulator.Audio.DiscardSamples();
                ApplyButtons(emulator, buttons | ScriptButtons());
            }
            emulator.RunFrame();
            ScriptFrameDone();
        }

        IEmulator heard = second is not null && _audioConsole == 1 ? second : emulator;
        if (_soundEnabled && _bench is null)
        {
            int count;
            while ((count = heard.Audio.ReadSamples(_scratch)) > 0)
                Audio.Write(_scratch.AsSpan(0, count));
        }
        heard.Audio.DiscardSamples();
        if (second is not null) (heard == emulator ? second : emulator).Audio.DiscardSamples();

        PublishFrames(emulator, second);
        _rumble = _session.Media.RumbleActive || partner?.Media.RumbleActive == true;

        if (++_framesSinceSave >= SaveIntervalFrames)
        {
            _framesSinceSave = 0;
            _session.SaveIfDirty();
            partner?.SaveIfDirty();
        }
        return true;
    }

    /// <summary>
    /// Sets player 0's buttons on a console from a mask (one bit per <see cref="Button"/>). Every button is passed
    /// on; a core ignores the ones its console lacks (the Game Boy's L and R).
    /// </summary>
    private static void ApplyButtons(IEmulator emulator, int buttons)
    {
        for (int b = 0; b < AcidBoy.Core.Buttons.Count; b++)
            emulator.SetButton(0, (Button)b, (buttons & (1 << b)) != 0);
    }

    private void PublishFrames(IEmulator first, IEmulator? second)
    {
        ReadOnlySpan<uint> firstPixels = Blend(_screens[0], first);
        ReadOnlySpan<uint> secondPixels = second is null ? default : Blend(_screens[1], second);
        lock (_frameLock)
        {
            Store(_screens[0], first, firstPixels);
            if (second is not null) Store(_screens[1], second, secondPixels);
            _frameVersion++;
        }
    }

    private ReadOnlySpan<uint> Blend(Screen screen, IEmulator emulator)
    {
        if (!Blending) return emulator.FrameBuffer;
        screen.Blender.Push(emulator.FrameBuffer);
        return screen.Blender.Output;
    }

    private static void Store(Screen screen, IEmulator emulator, ReadOnlySpan<uint> pixels)
    {
        if (screen.Frame.Length != pixels.Length) screen.Frame = new uint[pixels.Length];
        pixels.CopyTo(screen.Frame);
        screen.Width = emulator.FrameWidth;
        screen.Height = emulator.FrameHeight;
    }

    /// <summary>
    /// Stops the thread, unplugs the link (a network partner is told goodbye) and writes the battery saves (always,
    /// to keep a real-time clock current).
    /// </summary>
    public void Dispose()
    {
        if (!_running) return;
        _running = false;
        _resume.Set();
        _thread.Join(TimeSpan.FromSeconds(2));
        lock (_emulation)
        {
            DetachLocked();
            _session.SaveIfDirty(force: true);
            _bench?.Done.TrySetCanceled();
            _bench = null;
        }
        ClearScript();
        _resume.Dispose();
    }
}
