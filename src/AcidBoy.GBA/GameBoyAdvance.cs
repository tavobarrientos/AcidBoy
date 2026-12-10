using AcidBoy.Core;
using AcidBoy.GBA.Audio;
using AcidBoy.GBA.Bios;
using AcidBoy.GBA.Saves;

namespace AcidBoy.GBA;

/// <summary>
/// A Game Boy Advance: the CPU, bus, BIOS layer and system components, behind the facade. Its components are
/// public for the tests and the headless runner.
/// </summary>
public sealed class GameBoyAdvance : IEmulator, IMemoryInspector
{
    public const int ScreenWidth = 240, ScreenHeight = 160;
    public const int CyclesPerFrame = 280_896;
    public const int ClockRate = 16_777_216;

    private readonly SilentAudio _audio;

    /// <exception cref="InvalidDataException"><see cref="EmulatorOptions.GbaBiosPath"/> isn't a 16K file.</exception>
    public GameBoyAdvance(GbaCartridge cartridge, EmulatorOptions options)
    {
        Cartridge = cartridge;
        Options = options;
        Bios = new GbaBios(options.GbaBiosPath);
        Interrupts.Attach(Io);
        Bus = new GbaBus(Scheduler, Io, Interrupts, cartridge.Rom, Bios.Image);
        Cpu = new Arm7Tdmi(Bus);
        Timers = new Timers(Scheduler, Io, Interrupts);
        Dma = new Dma(Scheduler, Io, Interrupts, Bus);
        DirectSound = new DirectSound(Io, Timers, Dma);
        cartridge.ResetSaveState();
        Bus.SaveChip = cartridge.SaveChip;
        if (cartridge.SaveChip is Eeprom eeprom) eeprom.DmaCount = () => Dma.LatchedCount(3);
        Keypad = new Keypad(Io, Interrupts);
        Lcd = new Lcd(Scheduler, Io, Interrupts, Dma, Bus.Palette, Bus.Vram, Bus.Oam);
        Interrupts.HaltRequested += _ => Cpu.Halted = true; // Stop waits like Halt until there is a low-power state
        Bios.Boot(Cpu, Bus, Interrupts, Io);
        _audio = new SilentAudio(options.AudioSampleRate, FramesPerSecond);
    }

    public GbaCartridge Cartridge { get; }
    public EmulatorOptions Options { get; }

    public Scheduler Scheduler { get; } = new();
    public IoRegisters Io { get; } = new();
    public InterruptController Interrupts { get; } = new();

    /// <summary>The CPU.</summary>
    public Arm7Tdmi Cpu { get; }

    /// <summary>The memory map.</summary>
    public GbaBus Bus { get; }

    /// <summary>The BIOS: a real image, or the HLE one with its SWI emulation.</summary>
    public GbaBios Bios { get; }

    public Timers Timers { get; }
    public Dma Dma { get; }

    /// <summary>The sound FIFOs A and B, which feed nothing yet but keep the sound DMAs running.</summary>
    public DirectSound DirectSound { get; }

    public Keypad Keypad { get; }
    public Lcd Lcd { get; }

    IGameMedia IEmulator.Media => Cartridge;
    public ConsoleFamily Family => ConsoleFamily.GameBoyAdvance;
    public int FrameWidth => ScreenWidth;
    public int FrameHeight => ScreenHeight;
    public ReadOnlySpan<uint> FrameBuffer => Lcd.FrameBuffer;
    public ScreenArea ScreenArea => new(0, 0, ScreenWidth, ScreenHeight);
    public double FramesPerSecond => (double)ClockRate / CyclesPerFrame;
    public int MaxPlayers => 1;
    public ColorCorrection ColorCorrection => ColorCorrection.Gba;
    public IAudioSource Audio => _audio;

    public void SetButton(int player, Button button, bool pressed)
    {
        if (player == 0) Keypad.SetButton(button, pressed);
    }

    /// <summary>Runs until the LCD enters VBlank, or one frame's worth of cycles.</summary>
    public void RunFrame()
    {
        Lcd.FrameCompleted = false;
        long end = Scheduler.Now + CyclesPerFrame;
        while (!Lcd.FrameCompleted && Scheduler.Now < end)
            Cpu.Step();
        Lcd.FrameCompleted = false;
        _audio.Produce();
    }

    /// <summary>Reads memory without side effects or time (automation, the headless runner).</summary>
    public byte Peek(uint address) => Bus.Peek(address);

    /// <summary>
    /// Silence at the right rate: the hosts pace emulation by the audio they get, so each frame makes
    /// SampleRate / FramesPerSecond stereo frames of it, until there is sound emulation.
    /// </summary>
    private sealed class SilentAudio(int sampleRate, double framesPerSecond) : IAudioSource
    {
        private readonly Lock _lock = new();
        private readonly double _perFrame = sampleRate / framesPerSecond;
        private double _pending;

        public int SampleRate => sampleRate;

        public int AvailableFrames
        {
            get { lock (_lock) return (int)_pending; }
        }

        public void Produce()
        {
            lock (_lock) _pending = Math.Min(_pending + _perFrame, sampleRate);
        }

        public int ReadSamples(Span<float> destination)
        {
            int frames;
            lock (_lock)
            {
                frames = Math.Min(destination.Length / 2, (int)_pending);
                _pending -= frames;
            }
            destination[..(frames * 2)].Clear();
            return frames * 2;
        }

        public void DiscardSamples()
        {
            lock (_lock) _pending = 0;
        }
    }
}
