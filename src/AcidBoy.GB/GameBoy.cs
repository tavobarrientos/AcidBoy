using AcidBoy.Core;
using AcidBoy.GB.Audio;
using AcidBoy.GB.Cartridges;
using AcidBoy.GB.Hardware;
using AcidBoy.GB.Sgb;

namespace AcidBoy.GB;

public sealed class GameBoyOptions
{
    /// <summary>
    /// The console to emulate. When null, <see cref="HardwareModel.ForCartridge"/> picks CGB for
    /// color-aware games, SGB for Super Game Boy enhanced games and DMG otherwise.
    /// </summary>
    public HardwareModel? Model { get; init; }

    /// <summary>On Super Game Boy models, draw the 256x224 SNES border around the screen.</summary>
    public bool SgbBorder { get; init; } = true;

    public int AudioSampleRate { get; init; } = 48000;
}

/// <summary>
/// A complete Game Boy system for any <see cref="HardwareModel"/> (DMG, MGB, CGB, AGB, SGB, SGB2 or a
/// custom model). The emulator starts in the state the boot ROM leaves behind (no boot ROM image is required).
/// </summary>
public sealed class GameBoy : IEmulator, IHasMonochromePalette, IHasBorder, IMemoryInspector, ISaveStates, ILinkPort, ISessionClock, ICatchUpClock
{
    public const int ScreenWidth = Ppu.Width;
    public const int ScreenHeight = Ppu.Height;
    public const int CpuClockRate = 4194304;
    public const double FramesPerSecond = (double)CpuClockRate / Ppu.DotsPerFrame; // ~59.73

    public GameBoy(Cartridge cartridge, GameBoyOptions? options = null)
    {
        options ??= new GameBoyOptions();
        Cartridge = cartridge;
        Model = options.Model ?? HardwareModel.ForCartridge(cartridge.Header);
        Model.Validate();

        cartridge.Reset();
        Interrupts = new Interrupts();
        Timer = new Timer(Interrupts);
        Joypad = new Joypad(Interrupts);
        Serial = new Serial(Interrupts, Model);
        Ppu = new Ppu(Interrupts, Model);
        Apu = new Apu(options.AudioSampleRate, Model.ClockRate);
        Bus = new Bus(cartridge, Ppu, Apu, Timer, Joypad, Serial, Interrupts, Model);
        Cpu = new Cpu(Bus);

        if (Model.Supports(HardwareFeatures.SuperGameBoy))
            Sgb = new SuperGameBoy(Joypad, Ppu, cartridge.Header.SupportsSgb) { BorderEnabled = options.SgbBorder };

        InitializePostBoot();
    }

    /// <summary>The console being emulated; every model-specific behaviour is derived from it.</summary>
    public HardwareModel Model { get; }

    /// <summary>True when the game runs with Game Boy Color features (CGB or AGB models).</summary>
    public bool IsColor => Model.Supports(HardwareFeatures.ColorPalettes);

    public Cartridge Cartridge { get; }
    public Cpu Cpu { get; }
    public Bus Bus { get; }
    public Ppu Ppu { get; }
    public Apu Apu { get; }
    public Timer Timer { get; }
    public Joypad Joypad { get; }
    public Serial Serial { get; }
    public Interrupts Interrupts { get; }

    /// <summary>The Super Game Boy subsystem, or null on other models.</summary>
    public SuperGameBoy? Sgb { get; }

    /// <summary>Width of <see cref="FrameBuffer"/>: 160, or 256 for a Super Game Boy with its border.</summary>
    public int FrameWidth => Sgb?.FrameWidth ?? ScreenWidth;

    /// <summary>Height of <see cref="FrameBuffer"/>: 144, or 224 for a Super Game Boy with its border.</summary>
    public int FrameHeight => Sgb?.FrameHeight ?? ScreenHeight;

    /// <summary>
    /// The last completed frame, <see cref="FrameWidth"/> x <see cref="FrameHeight"/> pixels packed
    /// as 0xAABBGGRR (RGBA bytes). On Super Game Boy models this is the colorized (bordered) picture.
    /// </summary>
    public ReadOnlySpan<uint> FrameBuffer => Sgb is { } sgb ? sgb.FrameBuffer : Ppu.FrameBuffer;

    /// <summary>The Game Boy screen inside <see cref="FrameBuffer"/>: centered in the Super Game Boy border when it is drawn.</summary>
    public ScreenArea ScreenArea => FrameWidth > ScreenWidth
        ? new ScreenArea((FrameWidth - ScreenWidth) / 2, (FrameHeight - ScreenHeight) / 2, ScreenWidth, ScreenHeight)
        : new ScreenArea(0, 0, ScreenWidth, ScreenHeight);

    IGameMedia IEmulator.Media => Cartridge;
    ConsoleFamily IEmulator.Family => ConsoleFamily.GameBoy;
    double IEmulator.FramesPerSecond => FramesPerSecond;
    int IEmulator.MaxPlayers => Joypad.MaxPlayers;
    IAudioSource IEmulator.Audio => Apu;
    ColorCorrection IEmulator.ColorCorrection => IsColor ? ColorCorrection.Gbc : ColorCorrection.None;

    uint[] IHasMonochromePalette.DmgPalette
    {
        get => Ppu.DmgPalette;
        set => Ppu.DmgPalette = value;
    }

    bool IHasBorder.HasBorder => Sgb is not null;

    bool IHasBorder.BorderEnabled
    {
        get => Sgb?.BorderEnabled ?? false;
        set
        {
            if (Sgb is { } sgb) sgb.BorderEnabled = value;
        }
    }

    /// <summary>Reads work RAM or high RAM through <see cref="Bus.Peek"/> (bank 1 for 0xD000-0xDFFF).</summary>
    byte IMemoryInspector.Peek(uint address) => address <= ushort.MaxValue
        ? Bus.Peek((ushort)address)
        : throw new ArgumentOutOfRangeException(nameof(address), "Only work RAM and high RAM can be peeked.");

    public void SetButton(Button button, bool pressed) => Joypad.SetButton(button, pressed);

    /// <summary>Sets a button for controller 0-3 (players 2-4 are only read in SGB multi-player mode).</summary>
    public void SetButton(int player, Button button, bool pressed) => Joypad.SetButton(player, button, pressed);

    /// <summary>
    /// Runs until the PPU completes a frame, or one frame's worth of time when the LCD is off.
    /// Returns early while a link-cable transfer waits for the partner (<see cref="Serial.WaitingForLink"/>).
    /// </summary>
    public void RunFrame()
    {
        Ppu.FrameCompleted = false;
        long end = Bus.ElapsedDots + Ppu.DotsPerFrame;
        while (!Ppu.FrameCompleted && Bus.ElapsedDots < end && !Serial.WaitingForLink)
            Cpu.Step();
    }

    /// <summary>
    /// Runs for (at least) the given number of 4 MHz dots, or until a link-cable transfer has to
    /// wait for the partner.
    /// </summary>
    public void RunDots(long dots)
    {
        long end = Bus.ElapsedDots + dots;
        while (Bus.ElapsedDots < end && !Serial.WaitingForLink)
            Cpu.Step();
    }

    // ------------------------------------------------------------------ link port (through Serial)

    long ILinkPort.CyclesPerSecond => CpuClockRate;
    long ILinkPort.CyclesPerFrame => Ppu.DotsPerFrame;
    long ILinkPort.Cycles => Bus.ElapsedDots;

    /// <summary>
    /// <see cref="RunDots"/>: it stops at the first instruction boundary at or past the limit, so it may run a few
    /// dots over. Returns the dots actually run.
    /// </summary>
    long ILinkPort.RunCycles(long cycles)
    {
        long start = Bus.ElapsedDots;
        RunDots(cycles);
        return Bus.ElapsedDots - start;
    }

    ILinkCable? ILinkPort.Cable
    {
        get => Serial.Link;
        set => Serial.Link = value;
    }

    /// <summary>Kept for the cable; the Game Boy's port has no player numbers (the internal clock makes the master).</summary>
    int ILinkPort.PlayerId { get; set; }

    bool ILinkPort.WaitingForLink => Serial.WaitingForLink;
    bool ILinkPort.Listening => Serial.WaitingForExternalClock;
    bool ILinkPort.TransferRequested => Serial.TransferRequested;
    long ILinkPort.TransferRequests => Serial.TransferRequests;

    /// <summary>
    /// <see cref="Serial.ReceiveFromMaster"/> with the low 8 bits. Unlike a GBA child, a Game Boy that is not armed
    /// still answers with SB (the byte sitting in its shift register), not all ones.
    /// </summary>
    LinkWord ILinkPort.Receive(LinkWord fromParent) => new(Serial.ReceiveFromMaster((byte)fromParent.Data), 8);

    void ILinkPort.SetReply(LinkWord reply) => Serial.SetReply((byte)reply.Data);

    void ILinkPort.Disconnect(ILinkCable cable) => Serial.Disconnect(cable);

    /// <summary>
    /// Does nothing: the Game Boy needs no session clock. The MBC3 clock counts the console's own dots
    /// (<see cref="RealTimeClock.Tick"/>) and is whole in the state, so a console and a copy loaded from its state read
    /// the same time on any host. The host's time is read only to stamp the .sav and to catch up when one is loaded,
    /// which a mirrored link never does to a copy, and the stamp stays the host's so the next session catches up on the
    /// real time that passed.
    /// </summary>
    public void UseSessionClock(SessionClock? clock) { }

    /// <inheritdoc/>
    public void CatchUpClock(TimeSpan elapsed) =>
        (Cartridge as Mbc3Cartridge)?.Clock?.AdvanceSeconds((long)elapsed.TotalSeconds);

    /// <summary>
    /// Writes a header chunk ("GB  ": model, title, global checksum, cartridge type, RAM size), then one chunk per
    /// component. Settings (the DMG palette, the SGB border switch, the sample rate) are not saved; the buttons held are.
    /// Call it between frames.
    /// </summary>
    public void SaveState(StateWriter writer)
    {
        writer.BeginChunk("GB  ", 1);
        writer.Write(Model.ShortName);
        writer.Write(Cartridge.Header.Title);
        writer.Write(Cartridge.Header.GlobalChecksum);
        writer.Write(Cartridge.Header.CartridgeType);
        writer.Write(Cartridge.Header.RamSize);
        writer.EndChunk();

        Cpu.Save(writer);
        Interrupts.Save(writer);
        Timer.Save(writer);
        Joypad.Save(writer);
        Serial.Save(writer);
        Bus.Save(writer);
        Ppu.Save(writer);
        Apu.Save(writer);
        Cartridge.Save(writer);
        Sgb?.Save(writer);
    }

    /// <summary>
    /// Loads a state <see cref="SaveState"/> wrote, in place. The header is checked before anything changes; samples
    /// not read yet are dropped, and the battery save is marked dirty. Call it between frames, with no link cable.
    /// </summary>
    /// <exception cref="StateException">The state is for another game or model, newer, or damaged.</exception>
    public void LoadState(StateReader reader)
    {
        reader.OpenChunk("GB  ", 1);
        string model = reader.ReadString();
        string title = reader.ReadString();
        ushort checksum = reader.ReadUInt16();
        byte type = reader.ReadByte();
        int ramSize = reader.ReadInt32();
        reader.EndChunk();

        CartridgeHeader header = Cartridge.Header;
        if (title != header.Title || checksum != header.GlobalChecksum || type != header.CartridgeType || ramSize != header.RamSize)
            throw new StateException("This state is for another game.");
        if (model != Model.ShortName)
            throw new StateException("This state is for another hardware model.");

        Cpu.Load(reader);
        Interrupts.Load(reader);
        Timer.Load(reader);
        Joypad.Load(reader);
        Serial.Load(reader);
        Bus.Load(reader);
        Ppu.Load(reader);
        Apu.Load(reader);
        Cartridge.Load(reader);
        Sgb?.Load(reader); // last: it renders from the PPU's frame
    }

    private void InitializePostBoot()
    {
        Cpu.InitializePostBoot(Model.GetPostBootRegisters(Cartridge.Header));
        Timer.Counter = Model.PostBootDivider;
        Interrupts.Flags = 0xE1;
        Ppu.InitializePostBoot();
        Apu.InitializePostBoot();
    }
}
