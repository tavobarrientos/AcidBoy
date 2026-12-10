using AcidBoy.Core;

namespace AcidBoy.GBA;

/// <summary>
/// A Game Boy Advance: the CPU, bus, BIOS layer and system components, behind the facade. CONTRACT (phase 3, T0):
/// the public surface below is shared by the tests and the headless runner; task T2 assembles it.
/// </summary>
public sealed class GameBoyAdvance : IEmulator, IMemoryInspector
{
    public const int ScreenWidth = 240, ScreenHeight = 160;
    public const int CyclesPerFrame = 280_896;
    public const int ClockRate = 16_777_216;

    private readonly uint[] _frame = new uint[ScreenWidth * ScreenHeight];

    public GameBoyAdvance(GbaCartridge cartridge, EmulatorOptions options)
    {
        Cartridge = cartridge;
        Options = options;
    }

    public GbaCartridge Cartridge { get; }
    public EmulatorOptions Options { get; }

    public Scheduler Scheduler { get; } = new();
    public IoRegisters Io { get; } = new();
    public InterruptController Interrupts { get; } = new();

    /// <summary>The CPU; built by the constructor (T2).</summary>
    public Arm7Tdmi Cpu { get; } = null!;

    // T2 adds: GbaBus Bus, GbaBios Bios. T3 adds: Timers, Dma, Keypad, Lcd.

    IGameMedia IEmulator.Media => Cartridge;
    public ConsoleFamily Family => ConsoleFamily.GameBoyAdvance;
    public int FrameWidth => ScreenWidth;
    public int FrameHeight => ScreenHeight;
    public ReadOnlySpan<uint> FrameBuffer => _frame;
    public ScreenArea ScreenArea => new(0, 0, ScreenWidth, ScreenHeight);
    public double FramesPerSecond => (double)ClockRate / CyclesPerFrame;
    public int MaxPlayers => 1;
    public ColorCorrection ColorCorrection => ColorCorrection.Gba;
    public IAudioSource Audio => throw new NotImplementedException("T2: silent audio");

    public void SetButton(int player, Button button, bool pressed) => throw new NotImplementedException("T2/T3: keypad");

    /// <summary>Runs until the LCD enters VBlank, or one frame's worth of cycles.</summary>
    public void RunFrame() => throw new NotImplementedException("T2: GameBoyAdvance");

    /// <summary>Reads memory without side effects or time (automation, the headless runner).</summary>
    public byte Peek(uint address) => throw new NotImplementedException("T2: GbaBus.Peek");
}
