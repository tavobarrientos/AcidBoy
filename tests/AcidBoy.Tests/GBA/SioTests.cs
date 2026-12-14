using System.Runtime.InteropServices;
using AcidBoy.Core;
using AcidBoy.GBA;

namespace AcidBoy.Tests.GBA;

/// <summary>The serial port (GBATEK "GBA Communication Ports") and the console's link port.</summary>
public class SioTests
{
    private const uint SioData32 = 0x120, SioMulti1 = 0x122, SioMulti2 = 0x124, SioMulti3 = 0x126;
    private const uint SioCnt = 0x128, SioData8 = 0x12A, Rcnt = 0x134;

    /// <summary>Cycles of a two-unit Multiplayer transfer: 36 bits at the baud rate.</summary>
    private static long MultiCycles(int baud) => 36L * GameBoyAdvance.ClockRate / baud;

    /// <summary>
    /// A console idling in <c>b .</c>, with IRQs off: the tests read IF instead. The loop sits past 0x080000C8, so its
    /// fetches stay off the GPIO ports and the idle-loop skip can take it.
    /// </summary>
    private static GameBoyAdvance Console()
    {
        const uint Nop = 0xE1A00000; // mov r0, r0
        var rom = GbaTestRoms.Create([Nop, Nop, Nop, GbaTestRoms.ArmBranchToSelf]);
        var gba = new GameBoyAdvance(GbaCartridge.Load(rom), new EmulatorOptions());
        gba.Interrupts.MasterEnable = false;
        return gba;
    }

    /// <summary>
    /// One end of a cable like the local link's: the word a console clocks reaches the other console at once
    /// (<see cref="ILinkPort.Receive"/>) and its answer goes straight back (<see cref="ILinkPort.SetReply"/>), while
    /// the sender is still inside <see cref="ILinkCable.TransferStarted"/>. With <see cref="Hold"/> the word waits for
    /// <see cref="Deliver"/>, like a slow network.
    /// </summary>
    internal sealed class End(ILinkPort self) : ILinkCable
    {
        public ILinkPort Self { get; } = self;
        public ILinkPort Other { get; set; } = null!;
        public bool Hold { get; set; }
        public List<LinkWord> Sent { get; } = [];
        private LinkWord? _held;

        public void TransferStarted(LinkWord data)
        {
            Sent.Add(data);
            if (Hold) _held = data;
            else Self.SetReply(Other.Receive(data));
        }

        public void Deliver()
        {
            var word = _held ?? throw new InvalidOperationException("Nothing is held.");
            _held = null;
            Self.SetReply(Other.Receive(word));
        }
    }

    /// <summary>Plugs a cable between <paramref name="parent"/> (player 0) and <paramref name="child"/> (player 1).</summary>
    internal static (End Parent, End Child) Plug(ILinkPort parent, ILinkPort child)
    {
        End a = new(parent) { Other = child }, b = new(child) { Other = parent };
        parent.Cable = a;
        parent.PlayerId = 0;
        child.Cable = b;
        child.PlayerId = 1;
        return (a, b);
    }

    private static bool SerialIrq(GameBoyAdvance gba) => (gba.Interrupts.Flags & (ushort)GbaInterrupt.Serial) != 0;

    private static void Write(GameBoyAdvance gba, uint offset, ushort value) => gba.Io.Write16(offset, value);

    private static ushort Read(GameBoyAdvance gba, uint offset) => gba.Io.Read16(offset);

    // ---- Normal mode ----

    [Theory]
    [InlineData(false, 8 * 64)]
    [InlineData(true, 8 * 8)]
    public void Normal_8_Bit_Transfers_Swap_Bytes_After_8_Bits(bool fast, int cycles)
    {
        GameBoyAdvance a = Console(), b = Console();
        Plug(a, b);
        Write(a, SioData8, 0x12);
        Write(b, SioData8, 0x34);
        Write(b, SioCnt, 0x4080); // external clock, IRQ, start: armed
        Assert.True(b.Listening);
        Assert.True(b.TransferRequested);
        Write(a, SioCnt, (ushort)(0x4081 | (fast ? 2 : 0))); // internal clock, IRQ, start

        Assert.False(b.Listening);
        a.RunCycles(cycles - 16);
        Assert.Equal(0x80, Read(a, SioCnt) & 0x80);
        Assert.Equal(0x12, Read(a, SioData8));
        a.RunCycles(32);
        b.RunCycles(8 * 64 + 16); // the child ends at the 256 KHz rate

        Assert.Equal(0x34, Read(a, SioData8));
        Assert.Equal(0x12, Read(b, SioData8));
        Assert.Equal(0, Read(a, SioCnt) & 0x80);
        Assert.Equal(0, Read(b, SioCnt) & 0x80);
        Assert.True(SerialIrq(a));
        Assert.True(SerialIrq(b));
        Assert.False(a.WaitingForLink);
    }

    [Fact]
    public void Normal_32_Bit_Transfers_Swap_Words()
    {
        GameBoyAdvance a = Console(), b = Console();
        var (cable, _) = Plug(a, b);
        Write(b, SioCnt, 0x1000); // 32-bit before the data (GBATEK)
        Write(b, SioData32, 0x5678);
        Write(b, SioMulti1, 0x1234);
        Write(b, SioCnt, 0x1080);
        Write(a, SioCnt, 0x1000);
        Write(a, SioData32, 0xBEEF);
        Write(a, SioMulti1, 0xDEAD);
        Write(a, SioCnt, 0x1081); // no IRQ this time

        a.RunCycles(32 * 64 + 16);
        b.RunCycles(32 * 64 + 16);

        Assert.Equal([new LinkWord(0xDEADBEEF, 32)], cable.Sent);
        Assert.Equal(0x5678, Read(a, SioData32));
        Assert.Equal(0x1234, Read(a, SioMulti1));
        Assert.Equal(0xBEEF, Read(b, SioData32));
        Assert.Equal(0xDEAD, Read(b, SioMulti1));
        Assert.False(SerialIrq(a));
        Assert.False(SerialIrq(b));
    }

    [Fact]
    public void A_Partner_Not_Armed_Answers_All_Ones()
    {
        GameBoyAdvance a = Console(), b = Console();
        Plug(a, b);
        Write(b, SioData8, 0x34);
        Write(b, SioCnt, 0x4000); // external clock, but no start bit
        Write(a, SioData8, 0x12);
        Write(a, SioCnt, 0x4081);

        a.RunCycles(600);
        b.RunCycles(600);

        Assert.Equal(0xFF, Read(a, SioData8));
        Assert.Equal(0x34, Read(b, SioData8));
        Assert.False(SerialIrq(b));
    }

    [Fact]
    public void With_No_Cable_The_Internal_Clock_Shifts_In_Ones_And_The_External_Clock_Waits_Forever()
    {
        GameBoyAdvance a = Console(), b = Console();
        Write(a, SioData8, 0x12);
        Write(a, SioCnt, 0x4081);
        Write(b, SioCnt, 0x4080);

        Assert.Equal(0x0004, Read(a, SioCnt) & 0x0004); // SI high: nothing plugged in
        a.RunCycles(600);
        b.RunCycles(GameBoyAdvance.CyclesPerFrame);

        Assert.Equal(0xFF, Read(a, SioData8));
        Assert.True(SerialIrq(a));
        Assert.Equal(0x80, Read(b, SioCnt) & 0x80);
        Assert.False(SerialIrq(b));
        Assert.False(a.WaitingForLink);
    }

    [Fact]
    public void Clearing_The_Start_Bit_Stops_The_Transfer()
    {
        var a = Console();
        Write(a, SioData8, 0x12);
        Write(a, SioCnt, 0x4081);
        a.RunCycles(100);
        Write(a, SioCnt, 0x4001);
        a.RunCycles(1000);

        Assert.Equal(0x12, Read(a, SioData8));
        Assert.False(SerialIrq(a));
        Assert.False(a.Scheduler.IsScheduled(EventId.Serial));
    }

    // ---- Multiplayer mode ----

    private static void Multiplayer(GameBoyAdvance gba, ushort send, int baud = 3)
    {
        Write(gba, Rcnt, 0);
        Write(gba, SioCnt, (ushort)(0x6000 | baud)); // Multiplayer, IRQ
        Write(gba, SioData8, send);
    }

    [Theory]
    [InlineData(0, 9600)]
    [InlineData(1, 38400)]
    [InlineData(2, 57600)]
    [InlineData(3, 115200)]
    public void Multiplayer_Gives_Every_Unit_Both_Words_After_The_Baud_Rates_Time(int rate, int baud)
    {
        GameBoyAdvance parent = Console(), child = Console();
        var (cable, _) = Plug(parent, child);
        Multiplayer(parent, 0x1111, rate);
        Multiplayer(child, 0x2222, rate);

        // SI: 0 on the parent, 1 on a child; SD: all ready.
        Assert.Equal(0x0008, Read(parent, SioCnt) & 0x000C);
        Assert.Equal(0x000C, Read(child, SioCnt) & 0x000C);
        Assert.True(child.Listening);
        Assert.False(parent.Listening);

        Write(parent, SioCnt, (ushort)(0x6080 | rate));
        Assert.Equal([new LinkWord(0x1111, 16)], cable.Sent);
        foreach (var gba in new[] { parent, child })
        {
            Assert.Equal(0x80, Read(gba, SioCnt) & 0x80); // busy
            Assert.Equal(0xFFFF, Read(gba, SioData32)); // reset at the start
        }

        long cycles = MultiCycles(baud);
        parent.RunCycles(cycles - 16);
        child.RunCycles(cycles - 16);
        Assert.Equal(0x80, Read(parent, SioCnt) & 0x80);
        Assert.Equal(0x80, Read(child, SioCnt) & 0x80);
        parent.RunCycles(32);
        child.RunCycles(32);

        foreach (var gba in new[] { parent, child })
        {
            Assert.Equal(0x1111, Read(gba, SioData32));
            Assert.Equal(0x2222, Read(gba, SioMulti1));
            Assert.Equal(0xFFFF, Read(gba, SioMulti2));
            Assert.Equal(0xFFFF, Read(gba, SioMulti3));
            Assert.Equal(0, Read(gba, SioCnt) & 0x80);
            Assert.True(SerialIrq(gba));
        }
        Assert.Equal(0 << 4, Read(parent, SioCnt) & 0x30);
        Assert.Equal(1 << 4, Read(child, SioCnt) & 0x30);
    }

    [Fact]
    public void Every_Parent_Start_Is_Counted_As_A_Request()
    {
        GameBoyAdvance parent = Console(), child = Console();
        Plug(parent, child);
        Multiplayer(parent, 0x1111);
        Multiplayer(child, 0x2222);
        long before = parent.TransferRequests;

        for (int i = 0; i < 5; i++)
        {
            Write(parent, SioCnt, 0x6083);
            Assert.True(parent.TransferRequested);
            Write(parent, SioCnt, 0x6083); // busy: not another start
            parent.RunCycles(MultiCycles(115200) + 32);
            Assert.False(parent.TransferRequested);
        }

        Assert.Equal(before + 5, parent.TransferRequests);
    }

    [Fact]
    public void A_Start_Bit_Left_From_Normal_Mode_Is_Not_A_Multiplayer_Busy_Bit()
    {
        // As Emerald does at boot: Normal mode with the start bit set (armed, then a running transfer), then Multiplayer.
        GameBoyAdvance parent = Console(), child = Console();
        var (cable, _) = Plug(parent, child);
        cable.Hold = true;
        Write(parent, SioCnt, 0x5080);
        Write(parent, SioCnt, 0x5081);
        cable.Hold = false;
        Multiplayer(parent, 0x1111);
        Multiplayer(child, 0x2222);

        Assert.Equal(0, Read(parent, SioCnt) & 0x80);
        Assert.False(parent.Scheduler.IsScheduled(EventId.Serial)); // the Normal transfer was dropped
        Write(parent, SioCnt, 0x6083);
        parent.RunCycles(MultiCycles(115200) + 32);
        Assert.Equal(0x2222, Read(parent, SioMulti1));
    }

    [Fact]
    public void A_Childs_Start_Bit_Does_Nothing()
    {
        GameBoyAdvance parent = Console(), child = Console();
        var (_, cable) = Plug(parent, child);
        Multiplayer(parent, 0x1111);
        Multiplayer(child, 0x2222);

        Write(child, SioCnt, 0x6083);
        child.RunCycles(MultiCycles(115200) * 2);

        Assert.Empty(cable.Sent);
        Assert.Equal(0, Read(child, SioCnt) & 0x80);
        Assert.False(SerialIrq(child));
    }

    [Fact]
    public void Multiplayer_With_No_Cable_Is_A_Lone_Child()
    {
        var gba = Console();
        Multiplayer(gba, 0x1111);

        Assert.Equal(0x0004, Read(gba, SioCnt) & 0x000C); // SI high, SD low
        Write(gba, SioCnt, 0x6083);
        gba.RunCycles(MultiCycles(115200) * 2);

        Assert.Equal(0, Read(gba, SioCnt) & 0x80);
        Assert.False(SerialIrq(gba));
    }

    [Fact]
    public void A_Partner_Not_In_Multiplayer_Mode_Leaves_0xFFFF()
    {
        GameBoyAdvance parent = Console(), child = Console();
        Plug(parent, child);
        Multiplayer(parent, 0x1111);
        Write(child, SioCnt, 0x0000); // Normal 8-bit

        Write(parent, SioCnt, 0x6083);
        parent.RunCycles(MultiCycles(115200) + 16);

        Assert.Equal(0x1111, Read(parent, SioData32));
        Assert.Equal(0xFFFF, Read(parent, SioMulti1));
        Assert.True(SerialIrq(parent));
        Assert.False(SerialIrq(child));
    }

    // ---- Waiting for the partner ----

    [Fact]
    public void A_Master_Waits_For_A_Late_Reply_Then_Completes()
    {
        GameBoyAdvance parent = Console(), child = Console();
        var (cable, _) = Plug(parent, child);
        cable.Hold = true;
        Multiplayer(parent, 0x1111);
        Multiplayer(child, 0x2222);
        Write(parent, SioCnt, 0x6083);

        long ran = parent.RunCycles(GameBoyAdvance.CyclesPerFrame);
        Assert.True(parent.WaitingForLink);
        Assert.InRange(ran, MultiCycles(115200), MultiCycles(115200) + 32);
        Assert.Equal(0, parent.RunCycles(1000)); // stopped until the reply
        Assert.Equal(0x80, Read(parent, SioCnt) & 0x80);

        cable.Deliver();
        Assert.False(parent.WaitingForLink);
        parent.RunCycles(100);
        child.RunCycles(MultiCycles(115200) + 16);

        Assert.Equal(0x2222, Read(parent, SioMulti1));
        Assert.Equal(0x1111, Read(child, SioData32));
        Assert.True(SerialIrq(parent));
        Assert.True(SerialIrq(child));
    }

    [Fact]
    public void A_Reply_Before_The_Bits_Run_Out_Never_Waits()
    {
        GameBoyAdvance parent = Console(), child = Console();
        var (cable, _) = Plug(parent, child);
        cable.Hold = true;
        Multiplayer(parent, 0x1111);
        Multiplayer(child, 0x2222);
        Write(parent, SioCnt, 0x6083);

        parent.RunCycles(1000);
        cable.Deliver();
        parent.RunCycles(MultiCycles(115200));

        Assert.False(parent.WaitingForLink);
        Assert.Equal(0x2222, Read(parent, SioMulti1));
    }

    [Fact]
    public void Unplugging_A_Waiting_Master_Completes_With_All_Ones()
    {
        GameBoyAdvance parent = Console(), child = Console();
        var (cable, _) = Plug(parent, child);
        cable.Hold = true;
        Write(parent, SioCnt, 0x4081);
        parent.RunCycles(1000);
        Assert.True(parent.WaitingForLink);

        parent.Disconnect(new End(parent)); // another cable: ignored
        Assert.True(parent.WaitingForLink);
        parent.Disconnect(cable);
        Assert.Null(parent.Cable);
        parent.RunCycles(100);

        Assert.False(parent.WaitingForLink);
        Assert.Equal(0xFF, Read(parent, SioData8));
        Assert.True(SerialIrq(parent));
    }

    [Fact]
    public void RunFrame_Stops_While_Waiting_For_The_Partner()
    {
        GameBoyAdvance parent = Console(), child = Console();
        var (cable, _) = Plug(parent, child);
        cable.Hold = true;
        Write(parent, SioCnt, 0x4081);
        parent.RunFrame();
        long stopped = parent.Cycles;
        Assert.True(parent.WaitingForLink);
        parent.RunFrame();
        Assert.Equal(stopped, parent.Cycles);
    }

    // ---- Registers ----

    [Fact]
    public void Requests_Are_Counted_And_Uart_And_Joy_Bus_Keep_Their_Registers()
    {
        var gba = Console();
        Assert.Equal(0, gba.TransferRequests);
        Write(gba, SioCnt, 0x0081);
        Write(gba, SioCnt, 0x0080); // still set: not a new request
        Assert.Equal(1, gba.TransferRequests);
        Write(gba, Rcnt, 0);
        Write(gba, SioCnt, 0x2000); // entering Multiplayer arms the port
        Assert.Equal(2, gba.TransferRequests);

        Write(gba, SioCnt, 0x3FFF); // UART: stored, no transfer
        Assert.Equal(SioMode.Uart, gba.Sio.Mode);
        Assert.Equal(0x3FFF, Read(gba, SioCnt));
        Write(gba, Rcnt, 0xFFFF);
        Assert.Equal(SioMode.JoyBus, gba.Sio.Mode);
        Assert.Equal(0xC1FF, Read(gba, Rcnt)); // bits 9-13 read 0
        Write(gba, 0x150, 0xABCD); // JOY_RECV_L: plain storage
        Assert.Equal(0xABCD, Read(gba, 0x150));
        gba.RunCycles(10_000);
        Assert.False(gba.Scheduler.IsScheduled(EventId.Serial));
        Assert.Equal(2, gba.TransferRequests);
    }

    // ---- RunCycles ----

    [Fact]
    public void RunCycles_Stops_Exactly_At_The_Limit_While_Halted()
    {
        var gba = Console();
        gba.Cpu.Halted = true; // nothing enabled in IE: it sleeps through every event
        long start = gba.Cycles;

        for (int i = 1; i <= 20; i++)
        {
            Assert.Equal(12_345, gba.RunCycles(12_345));
            Assert.Equal(start + i * 12_345L, gba.Cycles);
        }
        Assert.True(gba.Cpu.Halted);
        Assert.False(gba.Scheduler.IsScheduled(EventId.RunLimit));
    }

    [Fact]
    public void RunCycles_Stops_At_The_Limit_In_A_Skipped_Idle_Loop()
    {
        GameBoyAdvance skipped = Console(), stepped = Console();
        stepped.Cpu.IdleLoopSkipping = false;
        long start = skipped.Cycles, total = 0;
        for (int i = 0; i < 40; i++)
        {
            long ran = skipped.RunCycles(7_777);
            Assert.Equal(stepped.RunCycles(7_777), ran);
            Assert.InRange(ran, 7_777 - 32, 7_777 + 32); // the last b . finishes; the next slice takes that back
            Assert.Equal(stepped.Cycles, skipped.Cycles);
            Assert.Equal(stepped.Cpu.R, skipped.Cpu.R);
            total += ran;
        }
        Assert.True(skipped.Cpu.IdleCyclesSkipped > 0);
        Assert.Equal(start + total, skipped.Cycles); // what it returns is what ran
        Assert.InRange(total, 40 * 7_777L, 40 * 7_777L + 32); // and the slices add up to what was asked
    }

    [Fact]
    public void Frames_Run_In_Slices_Show_The_Same_Pictures_As_RunFrame()
    {
        var rom = IdleLoopTests.Rom();
        GameBoyAdvance frames = new(GbaCartridge.Load(rom), new EmulatorOptions());
        GameBoyAdvance slices = new(GbaCartridge.Load(rom), new EmulatorOptions());

        for (int frame = 0; frame < 30; frame++)
        {
            frames.RunFrame();
            for (int i = 0; i < 8; i++) // as LinkStepping.RunLocalFrame does: each slice takes back the last one's overshoot
                slices.RunCycles(GameBoyAdvance.CyclesPerFrame / 8);
            // A new backdrop color for the next frame, written in VBlank on both.
            foreach (var gba in new[] { frames, slices })
            {
                gba.Bus.Palette[0] = (byte)(frame * 37);
                gba.Bus.Palette[1] = (byte)(frame * 11 & 0x7F);
            }
            Assert.True(MemoryMarshal.AsBytes(frames.FrameBuffer).SequenceEqual(MemoryMarshal.AsBytes(slices.FrameBuffer)), $"frame {frame}: {frames.FrameBuffer[0]:X8} {slices.FrameBuffer[0]:X8} {frames.FrameBuffer[^1]:X8} {slices.FrameBuffer[^1]:X8} {frames.Cycles} {slices.Cycles} {frames.Lcd.VCount}");
        }
    }

    [Fact]
    public void Slices_Add_Up_To_The_Cycles_Asked_For()
    {
        GameBoyAdvance gba = new(GbaCartridge.Load(IdleLoopTests.Rom()), new EmulatorOptions());
        long start = gba.Cycles;
        for (int i = 0; i < 8 * 50; i++)
            gba.RunCycles(GameBoyAdvance.CyclesPerFrame / 8 + 1); // an odd length, so instructions straddle the limits

        long over = gba.Cycles - start - 8 * 50 * (GameBoyAdvance.CyclesPerFrame / 8 + 1);
        Assert.InRange(over, 0, 64); // only the last slice's overshoot, not 400 of them
    }
}
