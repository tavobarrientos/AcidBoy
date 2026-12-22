using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GB.Cartridges;
using AcidBoy.GB.Sgb;

namespace AcidBoy.Tests.GB;

/// <summary>
/// What a mirrored link relies on: a console and a new one loaded from its state (the same ROM and options, built the
/// way <c>EmulatorSession.CreateCopy</c> builds it, with no .sav and another host clock), given the same buttons, run
/// identically: the same picture, the same sound and the same <see cref="StateHash"/> after every frame, whether they
/// run by frames or in a link's slices, and whether the state was taken at a frame's end or between slices.
/// <see cref="SaveStateTests"/> covers each component's state; these compare whole consoles.
/// </summary>
public class RestoreEquivalenceTests
{
    private const int Slices = 8;
    private const long Slice = Ppu.DotsPerFrame / Slices;

    private sealed class FakeTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static readonly GameBoyCore Core = new();

    /// <summary>A console built through the core, as the apps build one, on a host clock of its own.</summary>
    private static GameBoy Console(byte[] rom, string model, TimeProvider? time = null, int sampleRate = 48000, byte[]? sav = null)
    {
        var media = Core.Load(rom, time ?? new FakeTime(new DateTimeOffset(2026, 3, 5, 14, 7, 9, TimeSpan.Zero)));
        if (sav is not null) media.ImportSaveData(sav);
        return (GameBoy)Core.Create(media, new EmulatorOptions { Model = model, AudioSampleRate = sampleRate });
    }

    /// <summary>The buttons held in frame <paramref name="frame"/>: a new combination every few frames.</summary>
    private static int Buttons(int frame) => (int)((uint)(frame / 3 + 1) * 2654435761u >> 22) & 0xFF;

    private static void Press(GameBoy gb, int frame)
    {
        int buttons = Buttons(frame);
        for (int b = 0; b < AcidBoy.Core.Buttons.GameBoyCount; b++) gb.SetButton(0, (Button)b, (buttons & 1 << b) != 0);
    }

    private static void Step(GameBoy gb, int frame, bool sliced, Action<GameBoy, int>? script)
    {
        Press(gb, frame);
        if (sliced)
            for (int i = 0; i < Slices; i++) ((ILinkPort)gb).RunCycles(Slice);
        else
            gb.RunFrame();
        script?.Invoke(gb, frame);
    }

    private static byte[] Save(GameBoy gb)
    {
        var writer = new StateWriter();
        gb.SaveState(writer);
        return writer.ToArray();
    }

    /// <summary>
    /// Runs a console <paramref name="warm"/> frames (and, sliced, three more slices, so the state falls inside a
    /// frame), takes its state, loads it into a new console, then runs both <paramref name="frames"/> frames with the
    /// same buttons, comparing everything after each one. Returns the original.
    /// </summary>
    private static GameBoy AssertTwinsStayIdentical(Func<GameBoy> create, bool sliced, int warm = 12, int frames = 40,
        Action<GameBoy, int>? script = null, Action<GameBoy>? atSave = null, Func<GameBoy>? createCopy = null)
    {
        var original = create();
        for (int f = 0; f < warm; f++) Step(original, f, sliced, script);
        if (sliced)
        {
            Press(original, warm);
            for (int i = 0; i < 3; i++) ((ILinkPort)original).RunCycles(Slice);
        }
        atSave?.Invoke(original);
        original.Apu.DiscardSamples(); // a state never carries the sound the host hasn't read
        byte[] state = Save(original);

        var copy = (createCopy ?? create)();
        copy.LoadState(new StateReader(state));
        Assert.Equal(state, Save(copy));
        Assert.Equal(StateHash.Of(original), StateHash.Of(copy));

        var samples = new float[16384];
        var copySamples = new float[samples.Length];
        bool sound = false;
        for (int f = warm; f < warm + frames; f++)
        {
            Step(original, f, sliced, script);
            Step(copy, f, sliced, script);
            Assert.True(original.FrameBuffer.SequenceEqual(copy.FrameBuffer), $"frame {f}: the pictures differ");
            Assert.True(StateHash.Of(original) == StateHash.Of(copy), $"frame {f}: the states differ");
            Assert.True(original.Bus.Peek(0xC000) == copy.Bus.Peek(0xC000), $"frame {f}: the memory differs");
            int count = original.Apu.ReadSamples(samples);
            Assert.Equal(count, copy.Apu.ReadSamples(copySamples));
            Assert.True(samples.AsSpan(0, count).SequenceEqual(copySamples.AsSpan(0, count)), $"frame {f}: the sound differs");
            foreach (float s in samples.AsSpan(0, count)) sound |= s != 0;
        }
        Assert.True(sound, "the program makes no sound");
        Assert.Equal(Save(original), Save(copy));
        return original;
    }

    public static TheoryData<bool> Modes => new() { false, true };

    [Theory]
    [MemberData(nameof(Modes))]
    public void Dmg_With_Timer_And_Sound_Running(bool sliced) =>
        AssertTwinsStayIdentical(() => Console(SaveStateTests.Rom(), "DMG"), sliced);

    [Theory]
    [MemberData(nameof(Modes))]
    public void Cgb_In_Double_Speed(bool sliced)
    {
        byte[] rom = SaveStateTests.Rom(cgbFlag: 0x80,
            setup:
            [
                0x3E, 0x01, 0xE0, 0x4D, 0x10, 0x00, // KEY1 armed, STOP: double speed
                0x3E, 0x80, 0xE0, 0x68,             // BCPS: auto-increment
            ],
            loopExtra:
            [
                0xE0, 0x69,       // BCPD
                0xE0, 0x70,       // SVBK
                0xEA, 0x00, 0xD0, // LD (0xD000),A
                0xE0, 0x4F,       // VBK
            ]);
        AssertTwinsStayIdentical(() => Console(rom, "CGB"), sliced, atSave: gb => Assert.True(gb.Bus.DoubleSpeed));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Sgb_With_Packets_A_Border_And_A_Pending_Transfer(bool sliced)
    {
        static void Script(GameBoy gb, int frame)
        {
            switch (frame)
            {
                case 2:
                    SaveStateTests.Send(gb.Bus, SaveStateTests.Header(SgbCommand.Pal01),
                        0x1F, 0x00, 0xE0, 0x03, 0x00, 0x7C, 0xFF, 0x7F, 0x1F, 0x00, 0xE0, 0x03, 0x00, 0x7C);
                    SaveStateTests.Send(gb.Bus, SaveStateTests.Header(SgbCommand.AttrDiv), 0x1B, 0x09);
                    SaveStateTests.Send(gb.Bus, SaveStateTests.Header(SgbCommand.PctTrn));
                    break;
                case 4:
                    SaveStateTests.Send(gb.Bus, SaveStateTests.Header(SgbCommand.MltReq), 0x01);
                    break;
                case 11:
                    SaveStateTests.Send(gb.Bus, SaveStateTests.Header(SgbCommand.AttrTrn)); // pending when saved
                    break;
            }
        }
        var original = AssertTwinsStayIdentical(() => Console(SaveStateTests.Rom(sgb: true), "SGB"), sliced, script: Script);
        Assert.True(original.Sgb!.BorderLoaded);
        Assert.Equal(2, original.Joypad.PlayerCount);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Mbc1_Switching_Banks(bool sliced)
    {
        byte[] rom = SaveStateTests.Rom(cartridgeType: 0x03, romBanks: 4, ramSizeCode: 0x03,
            setup: [0x3E, 0x0A, 0xEA, 0x00, 0x00, 0x3E, 0x01, 0xEA, 0x00, 0x60], // RAM on, advanced banking
            loopExtra:
            [
                0xEA, 0x00, 0xA0, // RAM
                0xE6, 0x03,       // AND 3
                0xEA, 0x00, 0x40, // BANK2: RAM bank
                0xEA, 0x00, 0x20, // BANK1: ROM bank
                0xFA, 0x00, 0x40, // read the banked ROM
            ]);
        AssertTwinsStayIdentical(() => Console(rom, "DMG"), sliced);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Mbc5_Switching_Banks(bool sliced)
    {
        byte[] rom = SaveStateTests.Rom(cartridgeType: 0x1B, romBanks: 4, ramSizeCode: 0x03,
            setup: [0x3E, 0x0A, 0xEA, 0x00, 0x00], // RAM on
            loopExtra:
            [
                0xEA, 0x00, 0xA0, // RAM
                0xE6, 0x03,       // AND 3
                0xEA, 0x00, 0x40, // RAM bank
                0xEA, 0x00, 0x20, // ROM bank
                0xFA, 0x00, 0x40, // read the banked ROM
                0xEA, 0x01, 0xA0,
            ]);
        AssertTwinsStayIdentical(() => Console(rom, "DMG"), sliced);
    }

    /// <summary>
    /// The game reads the clock all the time. The original loaded a .sav (which caught up on its host's time) and
    /// runs on a host a day ahead of the copy's, which has no .sav: only the emulated time may count.
    /// </summary>
    [Theory]
    [MemberData(nameof(Modes))]
    public void Mbc3_Reading_Its_Clock_On_Hosts_A_Day_Apart(bool sliced)
    {
        byte[] rom = SaveStateTests.Rom(cartridgeType: 0x10, romBanks: 4, ramSizeCode: 0x03,
            setup: [0x3E, 0x0A, 0xEA, 0x00, 0x00], // RAM and clock on
            loopExtra:
            [
                0x3E, 0x00, 0xEA, 0x00, 0x60, 0x3C, 0xEA, 0x00, 0x60, // latch
                0x3E, 0x08, 0xEA, 0x00, 0x40, 0xFA, 0x00, 0xA0,       // read the seconds
                0xEA, 0x00, 0xC0,
                0x3E, 0x00, 0xEA, 0x00, 0x40,                         // RAM bank 0
                0xF0, 0x04, 0xEA, 0x00, 0xA0,                         // DIV into RAM
            ]);
        var sav = new byte[0x8000 + RealTimeClock.SaveFooterLength];
        sav[0x8000] = 58; // 58 seconds, 59 minutes, 23 hours, day 0x1FF: every counter carries soon
        sav[0x8004] = 59;
        sav[0x8008] = 23;
        sav[0x800C] = 0xFF;
        sav[0x8010] = 0x01;
        BitConverter.TryWriteBytes(sav.AsSpan(0x8000 + 40), new DateTimeOffset(2026, 3, 5, 14, 7, 9, TimeSpan.Zero).ToUnixTimeSeconds());
        var original = AssertTwinsStayIdentical(
            () => Console(rom, "DMG", new FakeTime(new DateTimeOffset(2026, 3, 6, 14, 7, 9, TimeSpan.Zero)), sav: sav), sliced,
            warm: 40, frames: 140,
            createCopy: () => Console(rom, "DMG"));
        Assert.True(((Mbc3Cartridge)original.Cartridge).Clock!.DayCarry);
    }

    /// <summary>Reads both halves of P1 all the time with the joypad interrupt on, while the buttons keep changing.</summary>
    [Theory]
    [MemberData(nameof(Modes))]
    public void Reading_The_Buttons(bool sliced)
    {
        byte[] rom = SaveStateTests.Rom(
            setup: [0x3E, 0x15, 0xE0, 0xFF], // IE: VBlank, timer, joypad
            loopExtra:
            [
                0x3E, 0x20, 0xE0, 0x00, 0xF0, 0x00, 0xEA, 0x02, 0xC0, // the directions
                0x3E, 0x10, 0xE0, 0x00, 0xF0, 0x00, 0xEA, 0x03, 0xC0, // the buttons
                0xE0, 0x42,                                           // SCY
            ]);
        rom[0x60] = 0xD9; // RETI
        AssertTwinsStayIdentical(() => Console(rom, "DMG"), sliced);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Halted_Between_Interrupts(bool sliced) =>
        AssertTwinsStayIdentical(() => Console(SaveStateTests.Rom(loopExtra: [0x76]), "DMG"), sliced, // HALT
            atSave: gb => Assert.True(!sliced || gb.Cpu.Halted));

    /// <summary>Starts a transfer with the internal clock whenever the last one ended; no cable, so each shifts in 0xFF.</summary>
    [Theory]
    [MemberData(nameof(Modes))]
    public void Sending_Bytes_With_No_Cable(bool sliced)
    {
        byte[] rom = SaveStateTests.Rom(cgbFlag: 0x80, loopExtra:
        [
            0xF0, 0x02, 0xCB, 0x7F, 0x20, 0x07, // SC busy: skip
            0x78, 0xE0, 0x01,                   // SB = B
            0x3E, 0x83, 0xE0, 0x02,             // start, internal clock, fast
        ]);
        var original = AssertTwinsStayIdentical(() => Console(rom, "CGB"), sliced);
        Assert.True(original.Serial.TransferRequests > 40);
    }

    /// <summary>A state saved on one host loads on another with another sample rate and runs the same.</summary>
    [Theory]
    [InlineData("DMG", false, false)]
    [InlineData("CGB", true, false)]
    [InlineData("SGB", false, true)]
    public void A_State_From_Another_Sample_Rate_Runs_The_Same(string model, bool cgb, bool sgb)
    {
        byte[] rom = SaveStateTests.Rom(cgbFlag: cgb ? (byte)0x80 : (byte)0, sgb: sgb);
        var original = Console(rom, model, sampleRate: 44_100);
        for (int f = 0; f < 10; f++) Step(original, f, sliced: true, null);
        ((ILinkPort)original).RunCycles(Slice * 5);
        var copy = Console(rom, model, sampleRate: 48_000);
        copy.LoadState(new StateReader(Save(original)));
        for (int f = 10; f < 40; f++)
        {
            Step(original, f, sliced: true, null);
            Step(copy, f, sliced: true, null);
            Assert.True(StateHash.Of(original) == StateHash.Of(copy), $"frame {f}: the states differ");
            Assert.True(original.FrameBuffer.SequenceEqual(copy.FrameBuffer), $"frame {f}: the pictures differ");
        }
    }

    [Fact]
    public void States_Taken_At_Every_Slice_Of_A_Frame_Resume_Identically()
    {
        byte[] rom = SaveStateTests.Rom(cgbFlag: 0x80, loopExtra: [0xF0, 0x02, 0xCB, 0x7F, 0x20, 0x07, 0x78, 0xE0, 0x01, 0x3E, 0x83, 0xE0, 0x02]);
        var original = Console(rom, "CGB");
        for (int f = 0; f < 6; f++) Step(original, f, sliced: true, null);
        Press(original, 6);
        for (int i = 0; i < Slices * 4; i++)
        {
            var copy = Console(rom, "CGB");
            copy.LoadState(new StateReader(Save(original)));
            Press(copy, 6);
            ((ILinkPort)original).RunCycles(Slice);
            ((ILinkPort)copy).RunCycles(Slice);
            Assert.Equal(StateHash.Of(original), StateHash.Of(copy));
        }
    }
}
