using AcidBoy.Core;

namespace AcidBoy.Tests.Client;

/// <summary>
/// A core for ROMs that start with "FAKE": a 240x160 console at 60 fps that paints every pixel with its frame count
/// and remembers player 0's buttons. Its state (the frame count and picture) saves and loads. It shows that the client code runs any <see cref="IEmulator"/>, not just the
/// Game Boy.
/// </summary>
internal sealed class FakeEmulatorCore : IEmulatorCore
{
    public static byte[] Rom() => [.. "FAKE"u8, 0, 0, 0, 0];

    public ConsoleFamily Family => ConsoleFamily.GameBoyAdvance;

    public bool Recognizes(ReadOnlySpan<byte> rom) => rom.StartsWith("FAKE"u8);

    public IGameMedia Load(byte[] rom, TimeProvider? time = null) => new Media();

    public IEmulator Create(IGameMedia media, EmulatorOptions options) => new Emulator((Media)media);

    public sealed class Media : IGameMedia
    {
        public string Title => "FAKE GAME";
        public GamePlatform Platform => GamePlatform.GameBoyAdvance;
        public string RomExtension => ".gba";
        public bool HasBattery => false;
        public bool SaveDirty { get; set; }
        public byte[] ExportSaveData() => [];
        public void ImportSaveData(ReadOnlySpan<byte> data) { }
        public bool RumbleActive => false;
    }

    public sealed class Emulator(Media media) : IEmulator, IAudioSource, ISaveStates
    {
        private readonly uint[] _frame = new uint[240 * 160];

        public int Frames { get; private set; }
        public int HeldButtons { get; private set; }

        public IGameMedia Media => media;
        public ConsoleFamily Family => ConsoleFamily.GameBoyAdvance;
        public int FrameWidth => 240;
        public int FrameHeight => 160;
        public ReadOnlySpan<uint> FrameBuffer => _frame;
        public ScreenArea ScreenArea => new(0, 0, 240, 160);
        public double FramesPerSecond => 60;
        public int MaxPlayers => 1;
        public IAudioSource Audio => this;
        public ColorCorrection ColorCorrection => ColorCorrection.Gba;

        public void SetButton(int player, Button button, bool pressed)
        {
            int bit = 1 << (int)button;
            HeldButtons = pressed ? HeldButtons | bit : HeldButtons & ~bit;
        }

        public void RunFrame() => Array.Fill(_frame, (uint)++Frames);

        public int SampleRate => 48000;
        public int AvailableFrames => 0;
        public int ReadSamples(Span<float> destination) => 0;
        public void DiscardSamples() { }

        public void SaveState(StateWriter writer)
        {
            writer.BeginChunk("FAKE", 1);
            writer.Write(Frames);
            writer.Write(_frame);
            writer.EndChunk();
        }

        public void LoadState(StateReader reader)
        {
            reader.OpenChunk("FAKE", 1);
            Frames = reader.ReadInt32();
            reader.ReadInto<uint>(_frame);
            reader.EndChunk();
        }
    }
}
