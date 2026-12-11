using System.Security.Cryptography;
using AcidBoy.Core;
using AcidBoy.GBA.Audio;
using AcidBoy.GBA.Bios;
using AcidBoy.GBA.Saves;

namespace AcidBoy.GBA;

/// <summary>
/// A Game Boy Advance: the CPU, bus, BIOS layer and system components, behind the facade. Its components are
/// public for the tests and the headless runner.
/// </summary>
public sealed class GameBoyAdvance : IEmulator, IMemoryInspector, ISaveStates
{
    public const int ScreenWidth = 240, ScreenHeight = 160;
    public const int CyclesPerFrame = 280_896;
    public const int ClockRate = 16_777_216;

    private readonly GbaAudio _audio;
    private readonly Rtc? _rtc;
    private byte[]? _biosHash;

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
        // Before the BIOS boots, so its sound register writes (SOUNDBIAS) reach their owners.
        Psg = new Psg(Scheduler, Io);
        _audio = new GbaAudio(Scheduler, Io, Psg, DirectSound, options.AudioSampleRate, FramesPerSecond);
        cartridge.ResetSaveState();
        Bus.SaveChip = cartridge.SaveChip;
        if (cartridge.HasRtc)
        {
            _rtc = new Rtc(cartridge.Clock!);
            Bus.Gpio = new Gpio(_rtc);
        }
        if (cartridge.SaveChip is Eeprom eeprom) eeprom.DmaCount = () => Dma.LatchedCount(3);
        Keypad = new Keypad(Io, Interrupts);
        Lcd = new Lcd(Scheduler, Io, Interrupts, Dma, Bus.Palette, Bus.Vram, Bus.Oam);
        Interrupts.HaltRequested += _ => Cpu.Halted = true; // Stop waits like Halt until there is a low-power state
        Bios.Boot(Cpu, Bus, Interrupts, Io);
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

    /// <summary>The sound FIFOs A and B and their DMAs.</summary>
    public DirectSound DirectSound { get; }

    /// <summary>The four Game Boy sound channels.</summary>
    public Psg Psg { get; }

    /// <summary>The mixer and the host-rate output.</summary>
    public GbaAudio Sound => _audio;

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

    /// <summary>The game pak's real-time clock, when it has one.</summary>
    internal Rtc? Rtc => _rtc;

    private const ushort HeaderVersion = 1;

    /// <summary>
    /// Writes the whole console, between frames: a header naming the game and the BIOS, then one chunk per
    /// component (CPU, memories, scheduler, IO, interrupts, timers, DMA, LCD and video registers, sound, keypad
    /// control, save chip, GPIO and clock, HLE BIOS). The buttons held are the host's and aren't saved.
    /// </summary>
    public void SaveState(StateWriter writer)
    {
        writer.BeginChunk("GBA ", HeaderVersion);
        writer.Write(Cartridge.GameCode);
        writer.Write(Cartridge.Rom[GbaCartridge.ComplementOffset]);
        writer.Write(Cartridge.Rom.Length);
        writer.Write((byte)Cartridge.SaveType);
        writer.Write(Bios.IsReal);
        writer.Write(BiosHash);
        writer.EndChunk();

        Cpu.SaveState(writer);
        Bus.SaveState(writer);
        Scheduler.SaveState(writer);
        Io.SaveState(writer);
        Interrupts.SaveState(writer);
        Timers.SaveState(writer);
        Dma.SaveState(writer);
        Lcd.SaveState(writer);
        DirectSound.SaveState(writer);
        Psg.SaveState(writer);
        _audio.SaveState(writer);
        Keypad.SaveState(writer);
        switch (Cartridge.SaveChip)
        {
            case Sram sram: sram.SaveState(writer); break;
            case Flash flash: flash.SaveState(writer); break;
            case Eeprom eeprom: eeprom.SaveState(writer); break;
        }
        (Bus.Gpio as Gpio)?.SaveState(writer);
        _rtc?.SaveState(writer);
        Bios.Hle?.SaveState(writer);
    }

    /// <summary>
    /// Loads a state <see cref="SaveState"/> wrote, in place. The header is checked before anything changes: a state
    /// of another game (game code, header checksum, ROM size, save type) or made with another BIOS is refused.
    /// </summary>
    public void LoadState(StateReader reader)
    {
        reader.OpenChunk("GBA ", HeaderVersion);
        string gameCode = reader.ReadString();
        byte complement = reader.ReadByte();
        int romLength = reader.ReadInt32();
        byte saveType = reader.ReadByte();
        bool realBios = reader.ReadBool();
        byte[] biosHash = reader.ReadArray<byte>();
        reader.EndChunk();
        if (gameCode != Cartridge.GameCode || complement != Cartridge.Rom[GbaCartridge.ComplementOffset]
            || romLength != Cartridge.Rom.Length || saveType != (byte)Cartridge.SaveType)
            throw new StateException("This state is for another game.");
        if (realBios != Bios.IsReal || !biosHash.AsSpan().SequenceEqual(BiosHash))
            throw new StateException("This state was made with another BIOS.");

        Cpu.LoadState(reader);
        Bus.LoadState(reader);
        Scheduler.LoadState(reader);
        Io.LoadState(reader);
        Interrupts.LoadState(reader);
        Timers.LoadState(reader);
        Dma.LoadState(reader);
        Lcd.LoadState(reader);
        DirectSound.LoadState(reader);
        Psg.LoadState(reader);
        _audio.LoadState(reader);
        Keypad.LoadState(reader);
        switch (Cartridge.SaveChip)
        {
            case Sram sram: sram.LoadState(reader); break;
            case Flash flash: flash.LoadState(reader); break;
            case Eeprom eeprom: eeprom.LoadState(reader); break;
        }
        (Bus.Gpio as Gpio)?.LoadState(reader);
        _rtc?.LoadState(reader);
        Bios.Hle?.LoadState(reader);
    }

    /// <summary>The SHA-256 of the BIOS image in use (the HLE one or the file), computed once.</summary>
    private byte[] BiosHash => _biosHash ??= SHA256.HashData(Bios.Image);
}
