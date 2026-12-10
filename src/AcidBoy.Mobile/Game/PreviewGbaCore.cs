#if ACIDBOY_PREVIEW_GBA
using AcidBoy.Core;
using Button = AcidBoy.Core.Button;

namespace AcidBoy.Mobile.Game;

/// <summary>
/// A stand-in Game Boy Advance core for checking the app before the real one exists: built in only with
/// <c>-p:AcidBoyPreviewGba=true</c>, never in a release. It plays files that start with <see cref="Magic"/> (any length;
/// <c>printf 'ACIDGBA!' &gt; preview.gba</c> makes one) as a 240x160 test pattern: saturated color bars, which show the
/// color correction, a box per button that lights while the button is held, with big L and R boxes in the top corners,
/// and a strip that moves every frame. The automation port's <c>peek C000 4</c> reads the held buttons (two bytes, one
/// bit per <see cref="Button"/>) and every button pressed since the game started (two more).
/// </summary>
internal sealed class PreviewGbaCore : IEmulatorCore
{
    public const string Magic = "ACIDGBA!";

    public ConsoleFamily Family => ConsoleFamily.GameBoyAdvance;

    public bool Recognizes(ReadOnlySpan<byte> rom) => rom.StartsWith("ACIDGBA!"u8);

    public IGameMedia Load(byte[] rom, TimeProvider? time = null) => new Media();

    public IEmulator Create(IGameMedia media, EmulatorOptions options) => new Emulator((Media)media, options.AudioSampleRate);

    private sealed class Media : IGameMedia
    {
        public string Title => "GBA PREVIEW";
        public GamePlatform Platform => GamePlatform.GameBoyAdvance;
        public string RomExtension => ".gba";
        public bool HasBattery => false;
        public bool SaveDirty { get; set; }
        public byte[] ExportSaveData() => [];
        public void ImportSaveData(ReadOnlySpan<byte> data) { }
        public bool RumbleActive => false;
    }

    private sealed class Emulator(Media media, int sampleRate) : IEmulator, IAudioSource, IMemoryInspector
    {
        private const int Width = 240, Height = 160;
        private const double Fps = 59.7275; // the GBA's frame rate
        private readonly uint[] _frame = new uint[Width * Height];
        private readonly Lock _audioLock = new();
        private double _pendingAudio; // silent stereo frames made and not yet read: the host paces itself by them
        private int _held, _everPressed, _frames;

        public IGameMedia Media => media;
        public ConsoleFamily Family => ConsoleFamily.GameBoyAdvance;
        public int FrameWidth => Width;
        public int FrameHeight => Height;
        public ReadOnlySpan<uint> FrameBuffer => _frame;
        public ScreenArea ScreenArea => new(0, 0, Width, Height);
        public double FramesPerSecond => Fps;
        public int MaxPlayers => 1;
        public IAudioSource Audio => this;
        public ColorCorrection ColorCorrection => ColorCorrection.Gba;

        public void SetButton(int player, Button button, bool pressed)
        {
            if (player != 0) return;
            int bit = 1 << (int)button;
            _held = pressed ? _held | bit : _held & ~bit;
            if (pressed) _everPressed |= bit;
        }

        public void RunFrame()
        {
            _frames++;
            Draw();
            lock (_audioLock) _pendingAudio = Math.Min(_pendingAudio + SampleRate / Fps, SampleRate);
        }

        public byte Peek(uint address) => address switch
        {
            0xC000 => (byte)_held,
            0xC001 => (byte)(_held >> 8),
            0xC002 => (byte)_everPressed,
            0xC003 => (byte)(_everPressed >> 8),
            _ => 0xFF,
        };

        // Colors are 0xAABBGGRR.
        private static readonly uint[] Bars = [0xFF0000FF, 0xFF00FF00, 0xFFFF0000, 0xFF00FFFF, 0xFFFFFF00, 0xFFFF00FF, 0xFFFFFFFF, 0xFF808080];
        private static readonly uint[] Lit =
        [
            0xFF3080FF, 0xFF3080FF, 0xFF3080FF, 0xFF3080FF, // directions: orange
            0xFF2020E0, 0xFFE02020, // A red, B blue
            0xFF20C020, 0xFF20C020, // Select, Start green
            0xFF00E0FF, 0xFF00E0FF, // L, R yellow
        ];
        private const uint Dark = 0xFF302020, Off = 0xFF605050, Background = 0xFF201818;

        private void Draw()
        {
            Array.Fill(_frame, Background);
            // Saturated bars across the middle: the color correction changes them most.
            for (int i = 0; i < Bars.Length; i++) Fill(i * 30, 48, 30, 40, Bars[i]);
            // L and R: big boxes in the top corners.
            Fill(4, 4, 72, 36, LitColor(Button.L));
            Fill(Width - 76, 4, 72, 36, LitColor(Button.R));
            // The D-pad as a cross, then A, B, Select and Start.
            Fill(30, 100, 16, 16, LitColor(Button.Up));
            Fill(30, 132, 16, 16, LitColor(Button.Down));
            Fill(14, 116, 16, 16, LitColor(Button.Left));
            Fill(46, 116, 16, 16, LitColor(Button.Right));
            Fill(200, 104, 24, 24, LitColor(Button.A));
            Fill(168, 120, 24, 24, LitColor(Button.B));
            Fill(84, 140, 30, 10, LitColor(Button.Select));
            Fill(124, 140, 30, 10, LitColor(Button.Start));
            // A strip that moves every frame, so a still picture means a stopped core.
            Fill(0, 94, Width, 2, Dark);
            Fill(_frames % Width, 94, 8, 2, 0xFFFFFFFF);
        }

        private uint LitColor(Button button) => (_held & (1 << (int)button)) != 0 ? Lit[(int)button] : Off;

        private void Fill(int x, int y, int width, int height, uint color)
        {
            for (int row = y; row < y + height && row < Height; row++)
                _frame.AsSpan(row * Width + x, Math.Min(width, Width - x)).Fill(color);
        }

        public int SampleRate => sampleRate;

        public int AvailableFrames
        {
            get { lock (_audioLock) return (int)_pendingAudio; }
        }

        public int ReadSamples(Span<float> destination)
        {
            lock (_audioLock)
            {
                int frames = Math.Min(destination.Length / 2, (int)_pendingAudio);
                destination[..(frames * 2)].Clear();
                _pendingAudio -= frames;
                return frames * 2;
            }
        }

        public void DiscardSamples()
        {
            lock (_audioLock) _pendingAudio = 0;
        }
    }
}
#endif
