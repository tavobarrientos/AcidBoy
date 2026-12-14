using System.Buffers.Binary;
using AcidBoy.Core;
using AcidBoy.GBA;

namespace AcidBoy.Tests.GBA;

/// <summary>The CPU's idle-loop skip must give exactly what stepping every iteration gives.</summary>
public class IdleLoopTests
{
    private const int HandlerOffset = 0x180;

    /// <summary>
    /// Sets WAITCNT to 0x4014 (WS0 3 and 1 waitstates, the game pak prefetch buffer on), or leaves it at 0, before
    /// <paramref name="main"/>. Uses r0 and r1, which the programs set again.
    /// </summary>
    internal static uint[] WithWaitCnt(bool prefetch, uint[] main) => prefetch
        ?
        [
            0xE3A00301, // mov r0, #0x04000000
            0xE2800C02, // add r0, r0, #0x200
            0xE3A01901, // mov r1, #0x4000
            0xE2811014, // add r1, r1, #0x14
            0xE1C010B4, // strh r1, [r0, #4]     ; WAITCNT = 0x4014
            .. main,
        ]
        : main;

    /// <summary>
    /// Main: an IRQ handler for VBlank and a running timer 0, then a loop that polls an IWRAM flag the handler sets,
    /// clears it and counts. The handler acknowledges IF, counts interrupts at 0x03000000 and sets the flag at 0x03000004.
    /// </summary>
    internal static byte[] Rom(bool prefetch = false)
    {
        uint[] main =
        [
            0xE3A00302, // mov r0, #0x08000000
            0xE2800F60, // add r0, r0, #0x180
            0xE3A01403, // mov r1, #0x03000000
            0xE2811C7F, // add r1, r1, #0x7F00
            0xE28110FC, // add r1, r1, #0xFC
            0xE5810000, // str r0, [r1]          ; 0x03007FFC = handler
            0xE3A02301, // mov r2, #0x04000000
            0xE3A03008, // mov r3, #8
            0xE1C230B4, // strh r3, [r2, #4]     ; DISPSTAT: VBlank IRQ
            0xE2824C01, // add r4, r2, #0x100
            0xE3A03902, // mov r3, #0x8000
            0xE1C430B0, // strh r3, [r4]         ; TM0CNT_L: reload 0x8000
            0xE3A030C0, // mov r3, #0xC0
            0xE1C430B2, // strh r3, [r4, #2]     ; TM0CNT_H: enable, IRQ
            0xE3A03009, // mov r3, #9
            0xE2824C02, // add r4, r2, #0x200
            0xE1C430B0, // strh r3, [r4]         ; IE = VBlank | timer 0
            0xE3A03001, // mov r3, #1
            0xE1C430B8, // strh r3, [r4, #8]     ; IME = 1
            0xE3A05403, // mov r5, #0x03000000
            0xE3A07000, // mov r7, #0
            // wait:
            0xE5956004, // ldr r6, [r5, #4]
            0xE3560000, // cmp r6, #0
            0x0AFFFFFC, // beq wait
            0xE3A06000, // mov r6, #0
            0xE5856004, // str r6, [r5, #4]
            0xE2877001, // add r7, r7, #1
            0xE5857008, // str r7, [r5, #8]
            0xEAFFFFF7, // b wait
        ];
        uint[] handler =
        [
            0xE2802C02, // add r2, r0, #0x200
            0xE1D210B2, // ldrh r1, [r2, #2]
            0xE1C210B2, // strh r1, [r2, #2]     ; acknowledge IF
            0xE3A03403, // mov r3, #0x03000000
            0xE5932000, // ldr r2, [r3]
            0xE2822001, // add r2, r2, #1
            0xE5832000, // str r2, [r3]          ; count
            0xE5832004, // str r2, [r3, #4]      ; flag
            0xE12FFF1E, // bx lr
        ];
        var rom = GbaTestRoms.Create(WithWaitCnt(prefetch, main), size: 0x400);
        for (int i = 0; i < handler.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(HandlerOffset + i * 4), handler[i]);
        return rom;
    }

    private static GameBoyAdvance Console(byte[] rom, bool skip)
    {
        var gba = new GameBoyAdvance(GbaCartridge.Load(rom), new EmulatorOptions());
        gba.Cpu.IdleLoopSkipping = skip;
        return gba;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Skipping_Idle_Loop_Iterations_Gives_The_Same_State_As_Stepping_Them(bool prefetch)
    {
        var rom = Rom(prefetch);
        GameBoyAdvance skipped = Console(rom, true), stepped = Console(rom, false);

        for (int frame = 0; frame < 120; frame++)
        {
            skipped.RunFrame();
            stepped.RunFrame();
            Assert.Equal(stepped.Scheduler.Now, skipped.Scheduler.Now);
            Assert.Equal(stepped.Cpu.R, skipped.Cpu.R);
            Assert.Equal(stepped.Cpu.Cpsr, skipped.Cpu.Cpsr);
            Assert.Equal(stepped.Bus.Iwram, skipped.Bus.Iwram);
            Assert.Equal(stepped.Bus.Ewram, skipped.Bus.Ewram);
            Assert.Equal(stepped.Bus.Prefetch, skipped.Bus.Prefetch);
        }
        Assert.Equal(prefetch, skipped.Bus.WaitCnt == 0x4014);

        // Both interrupts ran (about 8.6 timer overflows and one VBlank per frame), and the loop was skipped.
        Assert.True(BinaryPrimitives.ReadUInt32LittleEndian(skipped.Bus.Iwram) > 120 * 9);
        Assert.True(skipped.Cpu.IdleCyclesSkipped > 0);
        Assert.Equal(0, stepped.Cpu.IdleCyclesSkipped);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_Irq_Arriving_During_A_Skipped_Loop_Is_Taken_At_The_Same_Cycle(bool prefetch)
    {
        // Main: timer 1 counts every cycle (a clock to read), timer 0 overflows every 0x1235 cycles with an IRQ, then
        // "b ." forever. The handler appends timer 1's count to a log in IWRAM: the exact cycle each IRQ was taken.
        uint[] main =
        [
            0xE3A00302, // mov r0, #0x08000000
            0xE2800F60, // add r0, r0, #0x180
            0xE3A01403, // mov r1, #0x03000000
            0xE2811C7F, // add r1, r1, #0x7F00
            0xE28110FC, // add r1, r1, #0xFC
            0xE5810000, // str r0, [r1]          ; 0x03007FFC = handler
            0xE3A02301, // mov r2, #0x04000000
            0xE2824C01, // add r4, r2, #0x100
            0xE3A03080, // mov r3, #0x80
            0xE1C430B6, // strh r3, [r4, #6]     ; TM1CNT_H: enable, F/1
            0xE3A03CED, // mov r3, #0xED00
            0xE28330CB, // add r3, r3, #0xCB     ; reload 0xEDCB: 0x1235 cycles
            0xE1C430B0, // strh r3, [r4]         ; TM0CNT_L
            0xE3A030C0, // mov r3, #0xC0
            0xE1C430B2, // strh r3, [r4, #2]     ; TM0CNT_H: enable, IRQ
            0xE3A03008, // mov r3, #8
            0xE2824C02, // add r4, r2, #0x200
            0xE1C430B0, // strh r3, [r4]         ; IE = timer 0
            0xE3A03001, // mov r3, #1
            0xE1C430B8, // strh r3, [r4, #8]     ; IME = 1
            0xEAFFFFFE, // b .
        ];
        uint[] handler =
        [
            0xE2802C02, // add r2, r0, #0x200
            0xE1D210B2, // ldrh r1, [r2, #2]
            0xE1C210B2, // strh r1, [r2, #2]     ; acknowledge IF
            0xE1D011B4, // ldrh r1, [r0, #0x14]  ; TM1CNT_L
            0xE3A03403, // mov r3, #0x03000000
            0xE5932000, // ldr r2, [r3]          ; log length
            0xE2822001, // add r2, r2, #1
            0xE20220FF, // and r2, r2, #0xFF     ; wrap the log at 256 entries
            0xE5832000, // str r2, [r3]
            0xE0833082, // add r3, r3, r2, lsl #1
            0xE1C310B2, // strh r1, [r3, #2]     ; log[length] = timer 1
            0xE12FFF1E, // bx lr
        ];
        var rom = GbaTestRoms.Create(WithWaitCnt(prefetch, main), size: 0x400);
        for (int i = 0; i < handler.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(HandlerOffset + i * 4), handler[i]);
        GameBoyAdvance skipped = Console(rom, true), stepped = Console(rom, false);

        for (int frame = 0; frame < 20; frame++)
        {
            skipped.RunFrame();
            stepped.RunFrame();
            Assert.Equal(stepped.Scheduler.Now, skipped.Scheduler.Now);
            Assert.Equal(stepped.Bus.Iwram, skipped.Bus.Iwram);
            Assert.Equal(stepped.Cpu.R, skipped.Cpu.R);
            Assert.Equal(stepped.Bus.Prefetch, skipped.Bus.Prefetch);
        }
        Assert.True(skipped.Cpu.IdleCyclesSkipped > 0);
        Assert.NotEqual(0u, BinaryPrimitives.ReadUInt32LittleEndian(skipped.Bus.Iwram)); // the IRQs ran
    }

    /// <summary>
    /// Main: a serial IRQ handler, then over and over: start an 8-bit Normal transfer with the internal clock at
    /// 256 KHz (SIOCNT = 0x4081) and poll an IWRAM flag the handler sets. With no cable each transfer ends 512 cycles
    /// later with 0xFF shifted in. The handler is <see cref="Rom"/>'s: it acknowledges IF, counts at 0x03000000 and
    /// sets the flag at 0x03000004; main counts transfers at 0x03000008.
    /// </summary>
    internal static byte[] SerialRom(bool prefetch = false)
    {
        uint[] main =
        [
            0xE3A00302, // mov r0, #0x08000000
            0xE2800F60, // add r0, r0, #0x180
            0xE3A01403, // mov r1, #0x03000000
            0xE2811C7F, // add r1, r1, #0x7F00
            0xE28110FC, // add r1, r1, #0xFC
            0xE5810000, // str r0, [r1]          ; 0x03007FFC = handler
            0xE3A02301, // mov r2, #0x04000000
            0xE2824C02, // add r4, r2, #0x200
            0xE3A03080, // mov r3, #0x80
            0xE1C430B0, // strh r3, [r4]         ; IE = serial
            0xE3A03001, // mov r3, #1
            0xE1C430B8, // strh r3, [r4, #8]     ; IME = 1
            0xE3A05403, // mov r5, #0x03000000
            0xE3A07000, // mov r7, #0
            0xE2828C01, // add r8, r2, #0x100
            0xE3A09901, // mov r9, #0x4000
            0xE2899081, // add r9, r9, #0x81
            // start:
            0xE1C892B8, // strh r9, [r8, #0x28]  ; SIOCNT = 0x4081: start
            // wait:
            0xE5956004, // ldr r6, [r5, #4]
            0xE3560000, // cmp r6, #0
            0x0AFFFFFC, // beq wait
            0xE3A06000, // mov r6, #0
            0xE5856004, // str r6, [r5, #4]
            0xE2877001, // add r7, r7, #1
            0xE5857008, // str r7, [r5, #8]
            0xEAFFFFF6, // b start
        ];
        uint[] handler =
        [
            0xE2802C02, // add r2, r0, #0x200
            0xE1D210B2, // ldrh r1, [r2, #2]
            0xE1C210B2, // strh r1, [r2, #2]     ; acknowledge IF
            0xE3A03403, // mov r3, #0x03000000
            0xE5932000, // ldr r2, [r3]
            0xE2822001, // add r2, r2, #1
            0xE5832000, // str r2, [r3]          ; count
            0xE5832004, // str r2, [r3, #4]      ; flag
            0xE12FFF1E, // bx lr
        ];
        var rom = GbaTestRoms.Create(WithWaitCnt(prefetch, main), size: 0x400);
        for (int i = 0; i < handler.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(HandlerOffset + i * 4), handler[i]);
        return rom;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_Loop_Waiting_For_The_Serial_Irq_Is_Skipped_Exactly(bool prefetch)
    {
        var rom = SerialRom(prefetch);
        GameBoyAdvance skipped = Console(rom, true), stepped = Console(rom, false);

        for (int frame = 0; frame < 30; frame++)
        {
            skipped.RunFrame();
            stepped.RunFrame();
            Assert.Equal(stepped.Scheduler.Now, skipped.Scheduler.Now);
            Assert.Equal(stepped.Bus.Iwram, skipped.Bus.Iwram);
            Assert.Equal(stepped.Cpu.R, skipped.Cpu.R);
            Assert.Equal(stepped.Bus.Prefetch, skipped.Bus.Prefetch);
        }
        Assert.True(skipped.Cpu.IdleCyclesSkipped > 0);
        // About 280896 / 600 transfers a frame, each ending in the IRQ.
        Assert.True(BinaryPrimitives.ReadUInt32LittleEndian(skipped.Bus.Iwram.AsSpan(8)) > 30 * 300);
        Assert.Equal(0xFF, skipped.Io.Read16(0x12A) & 0xFF);
    }

    [Fact]
    public void Linked_Consoles_Run_In_Slices_Skip_Exactly()
    {
        // Both consoles clock their own transfers, so each answers the other's with all ones (not armed), through a
        // cable that replies at once, inside TransferStarted; slices of an eighth of a frame, as the link runs them.
        var rom = SerialRom();
        GameBoyAdvance[] skipped = [Console(rom, true), Console(rom, true)];
        GameBoyAdvance[] stepped = [Console(rom, false), Console(rom, false)];
        SioTests.Plug(skipped[0], skipped[1]);
        SioTests.Plug(stepped[0], stepped[1]);

        for (int slice = 0; slice < 80; slice++)
        {
            for (int i = 0; i < 2; i++)
            {
                long ran = skipped[i].RunCycles(GameBoyAdvance.CyclesPerFrame / 8);
                Assert.Equal(stepped[i].RunCycles(GameBoyAdvance.CyclesPerFrame / 8), ran);
                Assert.Equal(stepped[i].Scheduler.Now, skipped[i].Scheduler.Now);
                Assert.Equal(stepped[i].Bus.Iwram, skipped[i].Bus.Iwram);
                Assert.Equal(stepped[i].Cpu.R, skipped[i].Cpu.R);
            }
        }
        Assert.True(skipped[0].Cpu.IdleCyclesSkipped > 0);
        Assert.True(skipped[0].TransferRequests > 1000);
    }

    [Fact]
    public void A_Loop_That_Stores_Is_Not_Skipped()
    {
        var rom = GbaTestRoms.Create(
        [
            0xE3A05403, // mov r5, #0x03000000
            0xE5856000, // str r6, [r5]          ; the same value every time, but a store all the same
            0xEAFFFFFD, // b (the str)
        ]);
        var gba = Console(rom, true);

        for (int frame = 0; frame < 5; frame++) gba.RunFrame();

        Assert.Equal(0, gba.Cpu.IdleCyclesSkipped);
    }

    [Fact]
    public void A_Loop_Reading_A_Timer_That_Counts_Without_Events_Is_Not_Skipped()
    {
        // Timer 0 runs with no IRQ: its counter changes every cycle, with no event until it overflows.
        var rom = GbaTestRoms.Create(
        [
            0xE3A00301, // mov r0, #0x04000000
            0xE3A03080, // mov r3, #0x80
            0xE1C031B2, // strh r3, [r0, #0x12]  ; TM0CNT_H: enable
            0xE1D011B0, // ldrh r1, [r0, #0x10]  ; TM0CNT_L
            0xE2011000, // and r1, r1, #0        ; the loop ignores the value: still not skipped
            0xEAFFFFFC, // b (the ldrh)
        ]);
        var gba = Console(rom, true);

        for (int frame = 0; frame < 5; frame++) gba.RunFrame();

        Assert.Equal(0, gba.Cpu.IdleCyclesSkipped);
    }

    [Fact]
    public void A_Loop_That_Reads_Io_Is_Not_Skipped()
    {
        // ldrh r1, [r0, #6] (VCOUNT) in a loop: an IO read can change with time, so every iteration runs.
        var rom = GbaTestRoms.Create(
        [
            0xE3A00301, // mov r0, #0x04000000
            0xE1D010B6, // ldrh r1, [r0, #6]
            0xEAFFFFFD, // b (the ldrh)
        ]);
        var gba = Console(rom, true);

        for (int frame = 0; frame < 5; frame++) gba.RunFrame();

        Assert.Equal(0, gba.Cpu.IdleCyclesSkipped);
    }

    [Fact]
    public void A_Thumb_Loop_Served_By_The_Prefetch_Buffer_Is_Skipped_Exactly()
    {
        // Main (ARM) sets WAITCNT, timer 0 with an IRQ, the handler, then jumps to Thumb code that polls an IWRAM
        // counter the handler increments, with a multiply (internal cycles) in the loop: the buffer fills during the
        // load and the multiply, and serves the fetches after them.
        uint[] main =
        [
            0xE3A00302, // mov r0, #0x08000000
            0xE2800F60, // add r0, r0, #0x180
            0xE3A01403, // mov r1, #0x03000000
            0xE2811C7F, // add r1, r1, #0x7F00
            0xE28110FC, // add r1, r1, #0xFC
            0xE5810000, // str r0, [r1]          ; 0x03007FFC = handler
            0xE3A02301, // mov r2, #0x04000000
            0xE2824C01, // add r4, r2, #0x100
            0xE3A03CED, // mov r3, #0xED00
            0xE28330CB, // add r3, r3, #0xCB     ; reload 0xEDCB: 0x1235 cycles
            0xE1C430B0, // strh r3, [r4]         ; TM0CNT_L
            0xE3A030C0, // mov r3, #0xC0
            0xE1C430B2, // strh r3, [r4, #2]     ; TM0CNT_H: enable, IRQ
            0xE3A03008, // mov r3, #8
            0xE2824C02, // add r4, r2, #0x200
            0xE1C430B0, // strh r3, [r4]         ; IE = timer 0
            0xE3A03001, // mov r3, #1
            0xE1C430B8, // strh r3, [r4, #8]     ; IME = 1
            0xE3A05403, // mov r5, #0x03000000
            0xE3A06001, // mov r6, #1            ; r0 * 1: the loop changes no register
            0xE28F7001, // add r7, pc, #1        ; the next word + 1: Thumb
            0xE12FFF17, // bx r7
            0x4370682B, // wait: ldr r3, [r5] ; mul r0, r6 (two Thumb opcodes)
            0xE7FBD0FC, // beq wait ; b wait
        ];
        uint[] handler =
        [
            0xE2802C02, // add r2, r0, #0x200
            0xE1D210B2, // ldrh r1, [r2, #2]
            0xE1C210B2, // strh r1, [r2, #2]     ; acknowledge IF
            0xE3A03403, // mov r3, #0x03000000
            0xE5932000, // ldr r2, [r3]
            0xE2822001, // add r2, r2, #1
            0xE5832000, // str r2, [r3]          ; count
            0xE12FFF1E, // bx lr
        ];
        var rom = GbaTestRoms.Create(WithWaitCnt(true, main), size: 0x400);
        for (int i = 0; i < handler.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(HandlerOffset + i * 4), handler[i]);
        GameBoyAdvance skipped = Console(rom, true), stepped = Console(rom, false);

        for (int frame = 0; frame < 20; frame++)
        {
            skipped.RunFrame();
            stepped.RunFrame();
            Assert.Equal(stepped.Scheduler.Now, skipped.Scheduler.Now);
            Assert.Equal(stepped.Bus.Iwram, skipped.Bus.Iwram);
            Assert.Equal(stepped.Cpu.R, skipped.Cpu.R);
            Assert.Equal(stepped.Bus.Prefetch, skipped.Bus.Prefetch);
        }
        Assert.True(skipped.Cpu.Thumb);
        Assert.True(skipped.Cpu.IdleCyclesSkipped > 0);
        Assert.True(BinaryPrimitives.ReadUInt32LittleEndian(skipped.Bus.Iwram) > 20 * 50); // the IRQs ran
    }
}
