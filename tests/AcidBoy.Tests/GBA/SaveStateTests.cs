using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using AcidBoy.Core;
using AcidBoy.GBA;
using AcidBoy.GBA.Bios;
using AcidBoy.GBA.Saves;
using static AcidBoy.Tests.GBA.ArmAsm;

namespace AcidBoy.Tests.GBA;

/// <summary>
/// Save states: a console saved between frames and loaded, into itself or into a new console of the same game, goes
/// on exactly as the one that never stopped: the same pictures, the same sound and, at the end, the same state.
/// </summary>
public class SaveStateTests
{
    private const Access N = Access.NonSequential;
    private const uint Main = GbaTestRoms.CodeAddress, Handler = GbaTestRoms.RomBase + 0x200;

    /// <summary>A clock in UTC, so <see cref="TimeProvider.GetLocalNow"/> doesn't depend on the machine's time zone.</summary>
    private sealed class FakeTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static readonly FakeTime Time = new(new DateTimeOffset(2026, 3, 5, 14, 7, 9, TimeSpan.Zero));

    // ---- Programs ----

    /// <summary>Installs the game's IRQ handler at <see cref="Handler"/> (0x03007FFC), then mode 3 with BG2.</summary>
    private static readonly uint[] Prologue =
    [
        Mov(0, 0x08000000),
        Add(0, 0, Imm(0x200)),
        Mov(1, 0x03000000),
        Add(1, 1, Imm(0x7F00)),
        Add(1, 1, Imm(0xFC)),
        Str(0, 1),
        Mov(2, 0x04000000),
        Mov(3, 0x400),
        Add(3, 3, Imm(3)),
        HalfTransfer(HalfKind.Strh, 3, 2), // DISPCNT: mode 3, BG2
    ];

    /// <summary>Called by the BIOS with r0 = 0x04000000: acknowledges IF and ORs it into the BIOS's IRQ flags.</summary>
    private static readonly uint[] FlagHandler =
    [
        Add(2, 0, Imm(0x200)),
        HalfTransfer(HalfKind.Ldrh, 1, 2, 2),
        HalfTransfer(HalfKind.Strh, 1, 2, 2),
        HalfTransfer(HalfKind.Ldrh, 3, 0, -8),
        Data(Op.Orr, 3, 3, Reg(1)),
        HalfTransfer(HalfKind.Strh, 3, 0, -8),
        Bx(Lr),
    ];

    /// <summary>Main code after the prologue, the handler at 0x200 and optional Thumb code at 0x300, plus an ID string at 0x800.</summary>
    private static byte[] Rom(uint[] main, uint[] handler, ushort[]? thumb = null, string? id = null, string title = "SAVESTATE")
    {
        uint[] code = [.. Prologue, .. main];
        var rom = GbaTestRoms.Create(code, title: title, size: 0x1000);
        for (int i = 0; i < handler.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(0x200 + i * 4), handler[i]);
        for (int i = 0; i < (thumb?.Length ?? 0); i++)
            BinaryPrimitives.WriteUInt16LittleEndian(rom.AsSpan(0x300 + i * 2), thumb![i]);
        if (id is not null) System.Text.Encoding.ASCII.GetBytes(id).CopyTo(rom.AsSpan(0x800));
        return rom;
    }

    private static uint At(int index) => Main + (uint)(Prologue.Length + index) * 4;

    /// <summary>
    /// Waits for VBlank with VBlankIntrWait, then paints 1024 pixels of a changing color, forever: a picture that
    /// changes every frame and a CPU that sleeps in the HLE BIOS between frames.
    /// </summary>
    internal static byte[] BusyRom(string? id = null, string title = "SAVESTATE") => Rom(
    [
        /* 0 */ Mov(3, 8),
        /* 1 */ HalfTransfer(HalfKind.Strh, 3, 2, 4), // DISPSTAT: VBlank IRQ
        /* 2 */ Add(4, 2, Imm(0x200)),
        /* 3 */ Mov(3, 1),
        /* 4 */ HalfTransfer(HalfKind.Strh, 3, 4), // IE = VBlank
        /* 5 */ Mov(8, 0x06000000),
        /* 6 */ Mov(9, 0),
        /* 7 */ Mov(7, 0),
        /* 8 */ Swi(0x050000), // loop: VBlankIntrWait
        /* 9 */ Mov(10, 0x400),
        /* 10 */ Add(7, 7, Imm(37)), // inner:
        /* 11 */ Data(Op.Add, 11, 8, Reg(9)),
        /* 12 */ HalfTransfer(HalfKind.Strh, 7, 11),
        /* 13 */ Add(9, 9, Imm(2)),
        /* 14 */ Cmp(9, Imm(0x12C00)),
        /* 15 */ Mov(9, 0, Cond.Eq),
        /* 16 */ Sub(10, 10, Imm(1), s: true),
        /* 17 */ B(At(17), At(10), cond: Cond.Ne),
        /* 18 */ B(At(18), At(8)),
    ], FlagHandler, id: id, title: title);

    private static GameBoyAdvance Console(byte[] rom, string? biosPath = null) =>
        new(GbaCartridge.Load(rom, Time), new EmulatorOptions { GbaBiosPath = biosPath });

    // ---- Harness ----

    private static byte[] Save(GameBoyAdvance gba)
    {
        var writer = new StateWriter();
        gba.SaveState(writer);
        return writer.ToArray();
    }

    private static void Load(GameBoyAdvance gba, byte[] state) => gba.LoadState(new StateReader(state));

    private sealed record Output(List<string> Frames, bool Sound);

    /// <summary>Runs frames <paramref name="from"/> to <paramref name="to"/>, hashing each picture and its sound.</summary>
    private static Output Run(GameBoyAdvance gba, int from, int to, Action<GameBoyAdvance, int>? afterFrame)
    {
        var frames = new List<string>();
        var samples = new float[16384];
        bool sound = false;
        for (int f = from; f < to; f++)
        {
            gba.RunFrame();
            afterFrame?.Invoke(gba, f); // before reading the sound: the script's bus accesses take time too
            int count = gba.Audio.ReadSamples(samples);
            sound |= samples.AsSpan(0, count).ContainsAnyExcept(0f);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(MemoryMarshal.AsBytes(gba.FrameBuffer));
            hash.AppendData(MemoryMarshal.AsBytes(samples.AsSpan(0, count)));
            frames.Add(Convert.ToHexString(hash.GetHashAndReset()));
        }
        return new Output(frames, sound);
    }

    /// <summary>
    /// Runs <paramref name="saveAt"/> + <paramref name="frames"/> frames straight; then saves after frame
    /// <paramref name="saveAt"/> - 1 (and its <paramref name="afterFrame"/> step), checks <paramref name="atSave"/>,
    /// and resumes from the state in a new console and in the same console (after it ran on a little): every frame
    /// and the final states must match the straight run.
    /// </summary>
    private static Output AssertResumesExactly(Func<GameBoyAdvance> create, int saveAt, int frames,
        Action<GameBoyAdvance, int>? afterFrame = null, Action<GameBoyAdvance>? atSave = null)
    {
        var straight = create();
        Run(straight, 0, saveAt, afterFrame);
        var expected = Run(straight, saveAt, saveAt + frames, afterFrame);

        var first = create();
        Run(first, 0, saveAt, afterFrame);
        atSave?.Invoke(first);
        byte[] state = Save(first);

        var fresh = create();
        Load(fresh, state);
        Assert.Equal(state, Save(fresh));
        Assert.Equal(expected.Frames, Run(fresh, saveAt, saveAt + frames, afterFrame).Frames);

        Run(first, saveAt, saveAt + 7, afterFrame);
        Load(first, state);
        Assert.Equal(expected.Frames, Run(first, saveAt, saveAt + frames, afterFrame).Frames);

        byte[] end = Save(straight);
        Assert.Equal(end, Save(fresh));
        Assert.Equal(end, Save(first));
        return expected;
    }

    // ---- Determinism ----

    [Fact]
    public void A_Console_Sleeping_In_VBlankIntrWait_Resumes_Exactly()
    {
        var rom = BusyRom();
        var output = AssertResumesExactly(() => Console(rom), saveAt: 5, frames: 12, atSave: gba =>
            Assert.True(gba.Bios.Hle!.Waiting));
        Assert.Equal(12, output.Frames.Distinct().Count()); // the picture changes every frame
    }

    [Fact]
    public void A_Console_Halted_In_IntrWait_Across_Frames_Resumes_Exactly()
    {
        // Waits for timer 0 (IRQ every 65536 x 64 cycles, about 15 frames), paints a pixel after each wait.
        var rom = Rom(
        [
            /* 0 */ Add(4, 2, Imm(0x100)),
            /* 1 */ Mov(3, 0),
            /* 2 */ HalfTransfer(HalfKind.Strh, 3, 4), // TM0CNT_L: reload 0
            /* 3 */ Mov(3, 0xC1),
            /* 4 */ HalfTransfer(HalfKind.Strh, 3, 4, 2), // TM0CNT_H: enable, IRQ, F/64
            /* 5 */ Add(4, 2, Imm(0x200)),
            /* 6 */ Mov(3, 8),
            /* 7 */ HalfTransfer(HalfKind.Strh, 3, 4), // IE = timer 0
            /* 8 */ Mov(8, 0x06000000),
            /* 9 */ Mov(7, 0x1F),
            /* 10 */ Mov(0, 1), // loop:
            /* 11 */ Mov(1, 8),
            /* 12 */ Swi(0x040000), // IntrWait(1, timer 0)
            /* 13 */ Add(7, 7, Imm(0x3E0)),
            /* 14 */ HalfTransfer(HalfKind.Strh, 7, 8),
            /* 15 */ Add(8, 8, Imm(2)),
            /* 16 */ B(At(16), At(10)),
        ], FlagHandler);

        AssertResumesExactly(() => Console(rom), saveAt: 20, frames: 30, atSave: gba =>
        {
            Assert.True(gba.Cpu.Halted);
            Assert.True(gba.Bios.Hle!.Waiting);
            Assert.True(gba.Scheduler.IsScheduled(EventId.Timer0));
        });
    }

    [Theory]
    [InlineData(165)] // frames end inside the handler, in IRQ mode
    [InlineData(152)] // frames end in the Thumb loop
    public void A_Console_Running_Thumb_Code_And_An_Irq_Handler_Resumes_Exactly(int lastLine)
    {
        // A VCount IRQ at line 150 whose handler counts, paints and waits for the line given.
        var rom = Rom(
        [
            Mov(3, 0x9600),
            Add(3, 3, Imm(0x20)),
            HalfTransfer(HalfKind.Strh, 3, 2, 4), // DISPSTAT: VCount IRQ, LYC = 150
            Add(4, 2, Imm(0x200)),
            Mov(3, 4),
            HalfTransfer(HalfKind.Strh, 3, 4), // IE = VCount
            Mov(3, 1),
            HalfTransfer(HalfKind.Strh, 3, 4, 8), // IME
            Mov(0, 0x08000000),
            Add(0, 0, Imm(0x300)),
            Add(0, 0, Imm(1)),
            Bx(0),
        ],
        [
            Add(2, 0, Imm(0x200)),
            HalfTransfer(HalfKind.Ldrh, 1, 2, 2),
            HalfTransfer(HalfKind.Strh, 1, 2, 2), // acknowledge IF
            Mov(3, 0x03000000),
            Ldr(1, 3),
            Add(1, 1, Imm(1)),
            Str(1, 3),
            Mov(12, 0x06000000),
            Data(Op.Add, 12, 12, Reg(1, Shift.Lsl, 2)),
            HalfTransfer(HalfKind.Strh, 1, 12),
            HalfTransfer(HalfKind.Ldrh, 1, 0, 6), // wait: VCOUNT
            Cmp(1, Imm((uint)lastLine)),
            B(Handler + 12 * 4, Handler + 10 * 4, cond: Cond.Ne),
            Bx(Lr),
        ],
        thumb:
        [
            T.Add(1, 1),
            T.AddReg(2, 2, 1),
            T.ShiftImm(Shift.Lsl, 3, 2, 2),
            T.B(0x08000306, 0x08000300),
        ]);

        var output = AssertResumesExactly(() => Console(rom), saveAt: 4, frames: 10, atSave: gba =>
        {
            Assert.NotEqual(0u, gba.Cpu.GetSpsr(CpuMode.Irq) & Arm7Tdmi.FlagT);
            if (lastLine > Lcd.VBlankFirstLine)
            {
                Assert.Equal(CpuMode.Irq, gba.Cpu.Mode);
                Assert.NotEqual(gba.Cpu.R[13], gba.Cpu.GetBankedRegister(CpuMode.System, 13));
            }
            else
            {
                Assert.True(gba.Cpu.Thumb);
                Assert.Equal(CpuMode.System, gba.Cpu.Mode);
            }
        });
        Assert.Equal(10, output.Frames.Distinct().Count());
    }

    [Fact]
    public void A_State_Saved_While_Idle_Loops_Are_Skipped_Resumes_As_Stepping_Every_Iteration()
    {
        var rom = IdleLoopTests.Rom();
        GameBoyAdvance Make(bool skip)
        {
            var gba = Console(rom);
            gba.Cpu.IdleLoopSkipping = skip;
            return gba;
        }

        var stepped = Make(false);
        Run(stepped, 0, 30, null);

        var skipped = Make(true);
        Run(skipped, 0, 10, null);
        Assert.True(skipped.Cpu.IdleCyclesSkipped > 0);
        byte[] state = Save(skipped);

        foreach (bool skip in new[] { true, false })
        {
            var resumed = Make(skip);
            Load(resumed, state);
            Run(resumed, 10, 30, null);
            Assert.Equal(Save(stepped), Save(resumed));
        }
        AssertResumesExactly(() => Make(true), saveAt: 10, frames: 20);
    }

    [Fact]
    public void A_Console_Fetching_Through_The_Prefetch_Buffer_Resumes_Exactly()
    {
        var rom = IdleLoopTests.Rom(prefetch: true);
        AssertResumesExactly(() => Console(rom), saveAt: 10, frames: 20,
            atSave: gba => Assert.True(gba.Bus.Prefetch.Active));
    }

    [Fact]
    public void A_Console_In_The_Middle_Of_Serial_Transfers_Resumes_Exactly()
    {
        // A transfer ends every ~600 cycles, so the state is saved with one under way (its end in the scheduler).
        var expected = AssertResumesExactly(() => Console(IdleLoopTests.SerialRom()), 4, 8,
            atSave: gba => Assert.True(gba.Scheduler.IsScheduled(EventId.Serial)));
        Assert.Equal(8, expected.Frames.Count);
    }

    /// <summary>The state's top-level chunk <paramref name="tag"/>: where it starts and its whole length.</summary>
    private static (int At, int Length) FindChunk(byte[] state, string tag)
    {
        int at = 0;
        while (at + 10 <= state.Length)
        {
            int length = 10 + (int)BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(at + 6));
            if (state.AsSpan(at, 4).SequenceEqual(System.Text.Encoding.ASCII.GetBytes(tag))) return (at, length);
            at += length;
        }
        throw new InvalidOperationException($"No '{tag}' chunk.");
    }

    private static byte[] Replace(byte[] state, (int At, int Length) chunk, byte[] with) =>
        [.. state.AsSpan(0, chunk.At), .. with, .. state.AsSpan(chunk.At + chunk.Length)];

    [Fact]
    public void A_Version_1_Scheduler_Chunk_Loads_With_The_New_Events_Unscheduled()
    {
        var rom = IdleLoopTests.Rom();
        var gba = Console(rom);
        Run(gba, 0, 3, null);
        byte[] state = Save(gba);

        // Version 1: the clock, the events run, then the 10 slots up to PsgFrame.
        var schd = FindChunk(state, "SCHD");
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(state.AsSpan(schd.At + 4)));
        int slots = (int)EventId.Serial;
        var v1 = new byte[10 + 8 + 8 + 4 + slots * 8];
        "SCHD"u8.CopyTo(v1);
        BinaryPrimitives.WriteUInt16LittleEndian(v1.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(v1.AsSpan(6), (uint)(v1.Length - 10));
        state.AsSpan(schd.At + 10, 16).CopyTo(v1.AsSpan(10));
        BinaryPrimitives.WriteInt32LittleEndian(v1.AsSpan(26), slots);
        state.AsSpan(schd.At + 30, slots * 8).CopyTo(v1.AsSpan(30));

        var loaded = Console(rom);
        loaded.Io.Write16(0x128, 0x4081); // a transfer the state must cancel
        Load(loaded, Replace(state, schd, v1));

        Assert.False(loaded.Scheduler.IsScheduled(EventId.Serial));
        Assert.False(loaded.Scheduler.IsScheduled(EventId.RunLimit));
        Assert.Equal(state, Save(loaded));
        Assert.Equal(Run(gba, 3, 8, null).Frames, Run(loaded, 3, 8, null).Frames);
    }

    [Fact]
    public void A_State_Without_The_Serial_Chunk_Takes_The_Registers_The_Game_Wrote_As_Plain_Io()
    {
        var rom = IdleLoopTests.Rom();
        var gba = Console(rom);
        Run(gba, 0, 3, null);
        byte[] state = Save(gba);

        // Before phase 9 the serial registers were plain IO: put values there and drop the SIO chunk.
        var io = FindChunk(state, "IO  ");
        void Plain(uint offset, ushort value) =>
            BinaryPrimitives.WriteUInt16LittleEndian(state.AsSpan(io.At + 14 + (int)offset), value);
        Plain(0x120, 0x1111);
        Plain(0x126, 0x4444);
        Plain(0x128, 0x60A3); // Multiplayer, 115200 bps, IRQ, and a busy bit that will never end
        Plain(0x12A, 0x5555);
        Plain(0x134, 0x0000);
        state = Replace(state, FindChunk(state, "SIO "), []);

        var loaded = Console(rom);
        Load(loaded, state);

        Assert.Equal(SioMode.Multiplayer, loaded.Sio.Mode);
        Assert.Equal(0x1111, loaded.Io.Read16(0x120));
        Assert.Equal(0x4444, loaded.Io.Read16(0x126));
        Assert.Equal(0x5555, loaded.Io.Read16(0x12A));
        Assert.Equal(0x6007, loaded.Io.Read16(0x128)); // busy dropped; SI high with no cable
        Assert.Equal(0, loaded.TransferRequests);
        Run(loaded, 3, 5, null);
    }

    [Fact]
    public void A_Version_1_Serial_Chunk_Loads_Without_A_Reply()
    {
        var rom = IdleLoopTests.SerialRom();
        var gba = Console(rom);
        Run(gba, 0, 3, null);
        Assert.True(gba.Scheduler.IsScheduled(EventId.Serial));
        byte[] state = Save(gba);

        // A v1 "SIO " chunk is the v2 one without the reply (a bool and a word) at its end.
        var sio = FindChunk(state, "SIO ");
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(state.AsSpan(sio.At + 4)));
        byte[] v1 = state.AsSpan(sio.At, sio.Length - 5).ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(v1.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(v1.AsSpan(6), (uint)(v1.Length - 10));

        var loaded = Console(rom);
        Load(loaded, Replace(state, sio, v1));

        Assert.Equal(state, Save(loaded)); // no cable: the transfer under way had no reply to keep
        Assert.Equal(Run(gba, 3, 6, null).Frames, Run(loaded, 3, 6, null).Frames);
    }

    [Fact]
    public void A_Version_1_Bus_Chunk_Loads_With_The_Prefetch_Buffer_Empty()
    {
        var rom = IdleLoopTests.Rom(prefetch: true);
        var gba = Console(rom);
        Run(gba, 0, 3, null);
        Assert.True(gba.Bus.Prefetch.Active);
        byte[] state = Save(gba);

        // A v1 "BUS " chunk is the v2 one without the buffer's fields at its end, which a v1 reader skips the same way.
        int bus = state.AsSpan().IndexOf("BUS "u8);
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(state.AsSpan(bus + 4)));
        BinaryPrimitives.WriteUInt16LittleEndian(state.AsSpan(bus + 4), 1);

        var loaded = Console(rom);
        Load(loaded, state);

        Assert.False(loaded.Bus.Prefetch.Active);
        Assert.Equal(gba.Bus.WaitCnt, loaded.Bus.WaitCnt);
        Assert.Equal(gba.Bus.Iwram, loaded.Bus.Iwram);
        Run(loaded, 3, 6, null);
        Assert.True(loaded.Bus.Prefetch.Active); // the next ROM code fetch starts it again
    }

    [Fact]
    public void Repeating_Hblank_Dma_And_A_Pending_Dma_Start_Resume_Exactly()
    {
        var rom = BusyRom();
        void Script(GameBoyAdvance gba, int frame)
        {
            if (frame == 1)
            {
                for (int i = 0; i < gba.Bus.Ewram.Length; i++) gba.Bus.Ewram[i] = (byte)(i * 7 + (i >> 9));
                // DMA0: 8 words per HBlank from EWRAM (incrementing) to the top of VRAM (reloaded), repeating.
                gba.Io.Write16(0xB0, 0x0000);
                gba.Io.Write16(0xB2, 0x0200);
                gba.Io.Write16(0xB4, 0x0000);
                gba.Io.Write16(0xB6, 0x0600);
                gba.Io.Write16(0xB8, 8);
                gba.Io.Write16(0xBA, 0xA660);
            }
            if (frame == 5)
            {
                // DMA3, immediate: written with no time passing, so its start is still pending at the save.
                gba.Io.Write16(0xD4, 0x1000);
                gba.Io.Write16(0xD6, 0x0200);
                gba.Io.Write16(0xD8, 0x8000);
                gba.Io.Write16(0xDA, 0x0600);
                gba.Io.Write16(0xDC, 0x100);
                gba.Io.Write16(0xDE, 0x8400);
            }
        }

        var output = AssertResumesExactly(() => Console(rom), saveAt: 6, frames: 10, Script, gba =>
        {
            Assert.True(gba.Scheduler.IsScheduled(EventId.Dma));
            Assert.NotEqual(0, gba.Dma.Control(0) & 0x8000);
        });
        Assert.Equal(10, output.Frames.Distinct().Count());
    }

    [Fact]
    public void Direct_Sound_Fed_By_A_Timer_And_Dma1_And_The_Psg_Resume_Exactly()
    {
        var rom = BusyRom();
        void Script(GameBoyAdvance gba, int frame)
        {
            if (frame == 1)
            {
                for (int i = 0; i < 0x4000; i++) gba.Bus.Ewram[i] = (byte)(sbyte)(60 * Math.Sin(i / 9.0) + 30 * Math.Sin(i / 31.0));
                gba.Io.Write16(0x084, 0x0080); // SOUNDCNT_X: power
                gba.Io.Write16(0x082, 0x0B06); // SOUNDCNT_H: PSG 100%, A 100% on both sides from timer 0, reset A
                gba.Io.Write16(0x080, 0x9977); // SOUNDCNT_L: channels 1 and 4 on both sides, full volume
                gba.Io.Write16(0x062, 0xF080); // NR11/NR12: 50% duty, volume 15
                gba.Io.Write16(0x078, 0xA000); // NR41/NR42: volume 10
                gba.Io.Write16(0xBC, 0x0000); // DMA1: EWRAM to FIFO A, sound timing, repeat, words
                gba.Io.Write16(0xBE, 0x0200);
                gba.Io.Write16(0xC0, 0x00A0);
                gba.Io.Write16(0xC2, 0x0400);
                gba.Io.Write16(0xC6, 0xB600);
                gba.Io.Write16(0x100, 0xFC00); // timer 0: 1024 cycles, 16 kHz
                gba.Io.Write16(0x102, 0x0080);
            }
            if (frame % 3 == 1)
            {
                gba.Io.Write16(0x064, (ushort)(0x8400 + frame * 13 % 0x300)); // NR13/NR14: a new note
                gba.Io.Write16(0x07C, (ushort)(0x8000 | (frame & 0x7F))); // NR43/NR44: new noise
            }
        }

        var output = AssertResumesExactly(() => Console(rom), saveAt: 8, frames: 10, Script, gba =>
        {
            Assert.True(gba.DirectSound.Count(0) > 0);
            Assert.Equal(9, gba.Psg.Status & 9);
        });
        Assert.True(output.Sound);
        Assert.Equal(10, output.Frames.Distinct().Count());
    }

    [Fact]
    public void An_Eeprom_Write_Half_Shifted_In_Resumes_Exactly()
    {
        var rom = BusyRom(id: "EEPROM_V124");
        // A write request: "10", a 14-bit address, 64 data bits, "0". The save cuts it after 9 bits.
        int[] bits = [1, 0, .. Bits(0x0123, 14), .. Bits(0x0123456789ABCDEF, 64), 0];
        void Script(GameBoyAdvance gba, int frame)
        {
            if (frame == 4) foreach (int bit in bits[..9]) gba.Bus.Write16(0x0D000000, (ushort)bit, N);
            if (frame == 5) foreach (int bit in bits[9..]) gba.Bus.Write16(0x0D000000, (ushort)bit, N);
        }

        AssertResumesExactly(() => Console(rom), saveAt: 5, frames: 4, Script, gba =>
            Assert.True(((Eeprom)gba.Cartridge.SaveChip!).InRequest));
    }

    [Fact]
    public void An_Eeprom_Read_Half_Shifted_Out_Resumes_Exactly()
    {
        var rom = BusyRom(id: "EEPROM_V124");
        int[] write = [1, 0, .. Bits(0x0042, 14), .. Bits(0xF00DCAFE12345678, 64), 0];
        int[] read = [1, 1, .. Bits(0x0042, 14), 0];
        void Script(GameBoyAdvance gba, int frame)
        {
            if (frame == 2) foreach (int bit in write) gba.Bus.Write16(0x0D000000, (ushort)bit, N);
            if (frame == 3)
            {
                foreach (int bit in read) gba.Bus.Write16(0x0D000000, (ushort)bit, N);
                for (int i = 0; i < 30; i++) gba.Bus.Ewram[0x30000 + i] = (byte)gba.Bus.Read16(0x0D000000, N);
            }
            if (frame == 4)
                for (int i = 30; i < 68; i++) gba.Bus.Ewram[0x30000 + i] = (byte)gba.Bus.Read16(0x0D000000, N);
        }

        AssertResumesExactly(() => Console(rom), saveAt: 4, frames: 4, Script, gba =>
            Assert.True(((Eeprom)gba.Cartridge.SaveChip!).Reading));
    }

    [Fact]
    public void A_Flash_Command_Half_Written_In_Id_Mode_Resumes_Exactly()
    {
        var rom = BusyRom(id: "FLASH1M_V103");
        void Command(GameBoyAdvance gba, byte command)
        {
            gba.Bus.Write8(0x0E005555, 0xAA, N);
            gba.Bus.Write8(0x0E002AAA, 0x55, N);
            gba.Bus.Write8(0x0E005555, command, N);
        }
        void Script(GameBoyAdvance gba, int frame)
        {
            if (frame == 3)
            {
                Command(gba, 0x90); // ID mode
                gba.Bus.Write8(0x0E005555, 0xAA, N);
                gba.Bus.Write8(0x0E002AAA, 0x55, N); // the next command's byte comes after the save
            }
            if (frame == 4)
            {
                gba.Bus.Write8(0x0E005555, 0xB0, N); // bank switch
                gba.Bus.Write8(0x0E000000, 1, N);
                Command(gba, 0xF0);
                Command(gba, 0xA0);
                gba.Bus.Write8(0x0E001234, 0x5A, N);
                gba.Bus.Ewram[0x30000] = gba.Bus.Read8(0x0E001234, N);
            }
        }

        AssertResumesExactly(() => Console(rom), saveAt: 4, frames: 4, Script, gba =>
            Assert.True(((Flash)gba.Cartridge.SaveChip!).IdMode));
    }

    [Fact]
    public void A_Clock_Read_Half_Shifted_Out_Resumes_Exactly()
    {
        var rom = BusyRom(id: "SIIRTC_V001");
        const uint Data = 0x080000C4, Direction = 0x080000C6, Control = 0x080000C8;
        const int Sck = 1, Sio = 2, Cs = 4;
        void Pins(GameBoyAdvance gba, int value) => gba.Bus.Write16(Data, (ushort)value, N);
        void Begin(GameBoyAdvance gba, byte command)
        {
            gba.Bus.Write16(Control, 1, N);
            Pins(gba, Sck);
            Pins(gba, Sck | Cs);
            gba.Bus.Write16(Direction, 7, N);
            for (int i = 7; i >= 0; i--)
            {
                int bit = (command >> i & 1) << 1;
                Pins(gba, bit | Cs);
                Pins(gba, bit | Cs | Sck);
            }
        }
        void ReadBits(GameBoyAdvance gba, int from, int to)
        {
            for (int i = from; i < to; i++)
            {
                Pins(gba, Cs);
                Pins(gba, Cs | Sck);
                gba.Bus.Ewram[0x30000 + i] = (byte)((gba.Bus.Read16(Data, N) & Sio) >> 1);
            }
        }
        void Script(GameBoyAdvance gba, int frame)
        {
            if (frame == 1)
            {
                // Set the time 2030-12-31 23:59:58: the clock keeps an offset from the host's time.
                Begin(gba, 0x64);
                foreach (byte value in new byte[] { 0x30, 0x12, 0x31, 0x02, 0x23, 0x59, 0x58 })
                    for (int i = 0; i < 8; i++)
                    {
                        int bit = (value >> i & 1) << 1;
                        Pins(gba, bit | Cs);
                        Pins(gba, bit | Cs | Sck);
                    }
                Pins(gba, Sck);
            }
            if (frame == 3)
            {
                Begin(gba, 0x65); // read the date and time: 56 bits
                gba.Bus.Write16(Direction, 5, N);
                ReadBits(gba, 0, 21);
            }
            if (frame == 4)
            {
                ReadBits(gba, 21, 56);
                Pins(gba, Sck);
            }
        }

        AssertResumesExactly(() => Console(rom), saveAt: 4, frames: 4, Script, gba =>
        {
            Assert.True(gba.Rtc!.InTransfer);
            Assert.NotEqual(Time.GetLocalNow().DateTime, gba.Rtc.Now);
        });
    }

    [Fact]
    public void Loading_Marks_The_Save_Dirty_And_Brings_Its_Data_Back()
    {
        var gba = Console(BusyRom(id: "SRAM_V113"));
        gba.Bus.Write8(0x0E000010, 0x77, N);
        byte[] state = Save(gba);
        gba.Bus.Write8(0x0E000010, 0x11, N);
        gba.Cartridge.SaveDirty = false;

        Load(gba, state);

        Assert.True(gba.Cartridge.SaveDirty);
        Assert.Equal(0x77, gba.Peek(0x0E000010));
    }

    [Fact]
    public void Loading_Drops_The_Sound_The_Host_Has_Not_Read()
    {
        var gba = Console(BusyRom());
        byte[] state = Save(gba);
        gba.RunFrame();
        Assert.True(gba.Audio.AvailableFrames > 0);

        Load(gba, state);

        Assert.Equal(0, gba.Audio.AvailableFrames);
    }

    [Fact]
    public void A_Console_Loaded_From_A_State_Holds_The_Same_Buttons_And_Raises_No_Extra_Keypad_Irq()
    {
        var rom = BusyRom();
        var gba = Console(rom);
        gba.Io.Write16(Keypad.KeyControlOffset, 0x4001); // keypad IRQ on A
        gba.SetButton(0, Button.A, true);
        gba.Io.Write16(0x202, 0xFFFF); // acknowledge it
        byte[] state = Save(gba);

        var copy = Console(rom);
        Load(copy, state);
        Assert.Equal(gba.Keypad.KeyInput, copy.Keypad.KeyInput);
        gba.SetButton(0, Button.A, true); // the next frame's buttons, on both: still held
        copy.SetButton(0, Button.A, true);
        Assert.Equal(0, copy.Interrupts.Flags & (ushort)GbaInterrupt.Keypad);
        Assert.Equal(StateHash.Of(gba), StateHash.Of(copy));
    }

    [Fact]
    public void A_Version_1_Keypad_Chunk_Keeps_The_Buttons_The_Host_Holds()
    {
        var rom = BusyRom();
        var gba = Console(rom);
        gba.Io.Write16(Keypad.KeyControlOffset, 0x4003);
        byte[] state = Save(gba);
        var keys = FindChunk(state, "KEYS");
        byte[] v1 = [.. "KEYS"u8, 1, 0, 2, 0, 0, 0, 0x03, 0x40];

        var loaded = Console(rom);
        loaded.SetButton(0, Button.B, true);
        Load(loaded, Replace(state, keys, v1));

        Assert.Equal(0x4003, loaded.Keypad.Control);
        Assert.Equal(0x03FF & ~2, loaded.Keypad.KeyInput);
    }

    // ---- Refusals ----

    [Fact]
    public void A_State_Of_Another_Game_Is_Refused_And_Changes_Nothing()
    {
        var other = Console(BusyRom(title: "OTHERGAME"));
        Run(other, 0, 3, null);
        var gba = Console(BusyRom());
        Run(gba, 0, 2, null);
        byte[] before = Save(gba);

        var error = Assert.Throws<StateException>(() => Load(gba, Save(other)));

        Assert.Equal("This state is for another game.", error.Message);
        Assert.Equal(before, Save(gba));
    }

    [Fact]
    public void A_State_Made_With_Another_Bios_Is_Refused()
    {
        string first = Path.Combine(Path.GetTempPath(), $"acidboy-bios-{Guid.NewGuid():N}.bin");
        string second = Path.Combine(Path.GetTempPath(), $"acidboy-bios-{Guid.NewGuid():N}.bin");
        try
        {
            byte[] image = GbaBios.BuildHleImage();
            File.WriteAllBytes(first, image);
            image[0x3000] = 1;
            File.WriteAllBytes(second, image);
            var rom = BusyRom();
            var hle = Console(rom);
            var real = Console(rom, first);
            var otherReal = Console(rom, second);

            Assert.Equal("This state was made with another BIOS.", Assert.Throws<StateException>(() => Load(real, Save(hle))).Message);
            Assert.Equal("This state was made with another BIOS.", Assert.Throws<StateException>(() => Load(hle, Save(real))).Message);
            Assert.Equal("This state was made with another BIOS.", Assert.Throws<StateException>(() => Load(otherReal, Save(real))).Message);
            Load(Console(rom, first), Save(real));
        }
        finally
        {
            File.Delete(first);
            File.Delete(second);
        }
    }

    [Fact]
    public void A_State_From_A_Newer_Version_Is_Refused_Before_Anything_Changes()
    {
        var gba = Console(BusyRom());
        Run(gba, 0, 2, null);
        byte[] state = Save(gba);
        Run(gba, 2, 4, null);
        byte[] before = Save(gba);

        byte[] newerHeader = (byte[])state.Clone();
        Assert.Equal("GBA "u8.ToArray(), newerHeader[..4]);
        newerHeader[4]++;
        Assert.Throws<StateException>(() => Load(gba, newerHeader));
        Assert.Equal(before, Save(gba));

        byte[] newerCpu = (byte[])state.Clone();
        int cpu = newerCpu.AsSpan().IndexOf("CPU "u8);
        newerCpu[cpu + 4]++;
        Assert.Contains("newer", Assert.Throws<StateException>(() => Load(gba, newerCpu)).Message);
    }

    [Fact]
    public void A_Truncated_State_Is_Refused()
    {
        var gba = Console(BusyRom());
        Run(gba, 0, 2, null);
        byte[] state = Save(gba);

        foreach (int length in new[] { 5, 40, state.Length / 2, state.Length - 1 })
            Assert.Throws<StateException>(() => Load(Console(BusyRom()), state[..length]));
    }

    private static int[] Bits(ulong value, int count)
    {
        var bits = new int[count];
        for (int i = 0; i < count; i++) bits[i] = (int)(value >> (count - 1 - i)) & 1;
        return bits;
    }
}
