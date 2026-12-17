using AcidBoy.Core;
using AcidBoy.GBA;
using static AcidBoy.Tests.GBA.ArmAsm;

namespace AcidBoy.Tests.GBA;

/// <summary>
/// What a mirrored link relies on: a console and a new one loaded from its state (the same ROM and options), given
/// the same buttons, run identically: the same picture, the same sound and the same <see cref="StateHash"/> after
/// every frame, whether they run by frames or in a link's slices, and whether the state was taken at a frame's end
/// or between slices. <see cref="SaveStateTests"/> covers each component's state; these compare whole consoles.
/// </summary>
public class RestoreEquivalenceTests
{
    private const int Slices = 8;
    private const long Slice = GameBoyAdvance.CyclesPerFrame / Slices;

    /// <summary>A clock in UTC, so <see cref="TimeProvider.GetLocalNow"/> doesn't depend on the machine's time zone.</summary>
    private sealed class FakeTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static GameBoyAdvance Console(byte[] rom, TimeProvider? time = null) =>
        new(GbaCartridge.Load(rom, time ?? new FakeTime(new DateTimeOffset(2026, 3, 5, 14, 7, 9, TimeSpan.Zero))), new EmulatorOptions());

    /// <summary>The buttons held in frame <paramref name="frame"/>: a new combination every few frames.</summary>
    private static int Buttons(int frame) => (int)((uint)(frame / 3 + 1) * 2654435761u >> 22) & 0x3FF;

    private static void Press(GameBoyAdvance gba, int frame)
    {
        int buttons = Buttons(frame);
        for (int b = 0; b < Core.Buttons.Count; b++) gba.SetButton(0, (Button)b, (buttons & 1 << b) != 0);
    }

    private static void Step(GameBoyAdvance gba, int frame, bool sliced, Action<GameBoyAdvance, int>? script)
    {
        Press(gba, frame);
        if (sliced)
            for (int i = 0; i < Slices; i++) gba.RunCycles(Slice);
        else
            gba.RunFrame();
        script?.Invoke(gba, frame);
    }

    private static byte[] Save(GameBoyAdvance gba)
    {
        var writer = new StateWriter();
        gba.SaveState(writer);
        return writer.ToArray();
    }

    /// <summary>
    /// Runs a console <paramref name="warm"/> frames (and, sliced, three more slices, so the state falls inside a
    /// frame), takes its state after <paramref name="beforeSave"/>, loads it into a new console after
    /// <paramref name="beforeLoad"/>, then runs both <paramref name="frames"/> frames with the same buttons, comparing
    /// everything after each one. Returns the original.
    /// </summary>
    private static GameBoyAdvance AssertTwinsStayIdentical(Func<GameBoyAdvance> create, bool sliced, int warm = 12, int frames = 40,
        Action<GameBoyAdvance, int>? script = null, Action<GameBoyAdvance>? beforeSave = null,
        Action<GameBoyAdvance>? beforeLoad = null, Action<GameBoyAdvance>? atSave = null)
    {
        var original = create();
        for (int f = 0; f < warm; f++) Step(original, f, sliced, script);
        if (sliced)
        {
            Press(original, warm);
            for (int i = 0; i < 3; i++) original.RunCycles(Slice);
        }
        atSave?.Invoke(original);
        var samples = new float[16384];
        while (original.Audio.ReadSamples(samples) > 0) { } // a state never carries the sound the host hasn't read
        beforeSave?.Invoke(original);
        byte[] state = Save(original);

        var copy = create();
        beforeLoad?.Invoke(copy);
        copy.LoadState(new StateReader(state));
        Assert.Equal(state, Save(copy));
        Assert.Equal(StateHash.Of(original), StateHash.Of(copy));

        var copySamples = new float[samples.Length];
        for (int f = warm; f < warm + frames; f++)
        {
            Step(original, f, sliced, script);
            Step(copy, f, sliced, script);
            Assert.True(original.FrameBuffer.SequenceEqual(copy.FrameBuffer), $"frame {f}: the pictures differ");
            Assert.True(StateHash.Of(original) == StateHash.Of(copy), $"frame {f}: the states differ");
            int count = original.Audio.ReadSamples(samples);
            Assert.Equal(count, copy.Audio.ReadSamples(copySamples));
            Assert.True(samples.AsSpan(0, count).SequenceEqual(copySamples.AsSpan(0, count)), $"frame {f}: the sound differs");
        }
        Assert.Equal(Save(original), Save(copy));
        return original;
    }

    /// <summary>
    /// Mode 3; reads KEYINPUT over and over and paints it across the screen: the buttons change the picture as soon
    /// as they change.
    /// </summary>
    private static byte[] KeysRom()
    {
        static uint At(int index) => GbaTestRoms.CodeAddress + (uint)index * 4;
        return GbaTestRoms.Create(
        [
            /* 0 */ Mov(2, 0x04000000),
            /* 1 */ Mov(3, 0x400),
            /* 2 */ Add(3, 3, Imm(3)),
            /* 3 */ HalfTransfer(HalfKind.Strh, 3, 2), // DISPCNT: mode 3, BG2
            /* 4 */ Add(4, 2, Imm(0x100)),
            /* 5 */ Mov(8, 0x06000000),
            /* 6 */ Mov(9, 0),
            /* 7 */ HalfTransfer(HalfKind.Ldrh, 1, 4, 0x30), // loop: KEYINPUT
            /* 8 */ Data(Op.Add, 11, 8, Reg(9)),
            /* 9 */ HalfTransfer(HalfKind.Strh, 1, 11),
            /* 10 */ Add(9, 9, Imm(2)),
            /* 11 */ Cmp(9, Imm(0x12C00)),
            /* 12 */ Mov(9, 0, Cond.Eq),
            /* 13 */ B(At(13), At(7)),
        ], title: "KEYS");
    }

    public static TheoryData<bool> Modes => new() { false, true };

    [Theory]
    [MemberData(nameof(Modes))]
    public void Sleeping_In_VBlankIntrWait(bool sliced) =>
        AssertTwinsStayIdentical(() => Console(SaveStateTests.BusyRom()), sliced,
            atSave: gba => Assert.True(sliced || gba.Bios.Hle!.Waiting));

    [Theory]
    [MemberData(nameof(Modes))]
    public void Reading_The_Buttons(bool sliced) =>
        AssertTwinsStayIdentical(() => Console(KeysRom()), sliced);

    [Theory]
    [MemberData(nameof(Modes))]
    public void Inside_A_Skipped_Idle_Loop(bool sliced)
    {
        var original = AssertTwinsStayIdentical(() => Console(IdleLoopTests.Rom()), sliced);
        Assert.True(original.Cpu.IdleCyclesSkipped > 0);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void With_The_Prefetch_Buffer_On(bool sliced) =>
        AssertTwinsStayIdentical(() => Console(IdleLoopTests.Rom(prefetch: true)), sliced,
            atSave: gba => Assert.True(gba.Bus.Prefetch.Active));

    [Theory]
    [MemberData(nameof(Modes))]
    public void In_The_Middle_Of_Serial_Transfers(bool sliced) =>
        AssertTwinsStayIdentical(() => Console(IdleLoopTests.SerialRom(prefetch: true)), sliced,
            atSave: gba => Assert.True(gba.Scheduler.IsScheduled(EventId.Serial)));

    [Theory]
    [MemberData(nameof(Modes))]
    public void With_Timers_Dma_And_Sound_Running(bool sliced)
    {
        static void Script(GameBoyAdvance gba, int frame)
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
                gba.Io.Write16(0xB0, 0x0000); // DMA0: 8 words per HBlank from EWRAM to VRAM, repeating
                gba.Io.Write16(0xB2, 0x0200);
                gba.Io.Write16(0xB4, 0x0000);
                gba.Io.Write16(0xB6, 0x0600);
                gba.Io.Write16(0xB8, 8);
                gba.Io.Write16(0xBA, 0xA660);
            }
            if (frame % 3 == 1)
            {
                gba.Io.Write16(0x064, (ushort)(0x8400 + frame * 13 % 0x300)); // NR13/NR14: a new note
                gba.Io.Write16(0x07C, (ushort)(0x8000 | (frame & 0x7F))); // NR43/NR44: new noise
            }
        }

        var original = AssertTwinsStayIdentical(() => Console(SaveStateTests.BusyRom()), sliced, script: Script,
            atSave: gba => Assert.True(gba.DirectSound.Count(0) > 0));
        Assert.True(original.Scheduler.IsScheduled(EventId.Timer0));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void With_The_Clock_On_A_Session_Clock(bool sliced)
    {
        var rom = SaveStateTests.BusyRom(id: "SIIRTC_V001");
        // Each console runs on a host of its own, a day apart: only the session clock may count.
        var hosts = new Queue<FakeTime>([
            new FakeTime(new DateTimeOffset(2026, 3, 5, 14, 7, 9, TimeSpan.Zero)),
            new FakeTime(new DateTimeOffset(2026, 3, 6, 9, 0, 0, TimeSpan.Zero))]);
        var start = new DateTimeOffset(2026, 3, 5, 8, 7, 9, TimeSpan.FromHours(-6));
        long startCycles = 0;
        // The game reads the clock every frame and keeps what it read.
        static void Script(GameBoyAdvance gba, int frame) =>
            BitConverter.TryWriteBytes(gba.Bus.Ewram.AsSpan(0x100), gba.Rtc!.Now.Ticks);

        AssertTwinsStayIdentical(() => Console(rom, hosts.Dequeue()), sliced, script: Script,
            beforeSave: gba =>
            {
                startCycles = gba.Cycles;
                gba.UseSessionClock(new SessionClock(start, startCycles, () => gba.Cycles, GameBoyAdvance.ClockRate));
            },
            beforeLoad: gba => gba.UseSessionClock(new SessionClock(start, startCycles, () => gba.Cycles, GameBoyAdvance.ClockRate)));
    }

    [Fact]
    public void States_Taken_At_Every_Slice_Of_A_Frame_Resume_Identically()
    {
        var rom = IdleLoopTests.SerialRom(prefetch: true);
        var original = Console(rom);
        for (int f = 0; f < 6; f++) Step(original, f, sliced: true, null);
        Press(original, 6);
        for (int i = 0; i < Slices * 4; i++)
        {
            var copy = Console(rom);
            copy.LoadState(new StateReader(Save(original)));
            Press(copy, 6);
            original.RunCycles(Slice);
            copy.RunCycles(Slice);
            Assert.Equal(StateHash.Of(original), StateHash.Of(copy));
        }
    }
}
