using System.Runtime.InteropServices;
using System.Security.Cryptography;
using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GB.Cartridges;
using AcidBoy.GB.Hardware;
using AcidBoy.GB.Sgb;
using Xunit.Abstractions;

namespace AcidBoy.Tests.GB;

public class SaveStateTests(ITestOutputHelper output)
{
    private const ushort P1 = 0xFF00;

    private sealed class FakeTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    // ------------------------------------------------------------------ test programs

    /// <summary>Sound on (channels 1, 3 and 4 playing), the timer running, VBlank and timer interrupts on, HL = 0x8000.</summary>
    private static readonly byte[] Prologue =
    [
        0x3E, 0x80, 0xE0, 0x26, // NR52: sound on
        0x3E, 0x77, 0xE0, 0x24, // NR50
        0x3E, 0xFF, 0xE0, 0x25, // NR51
        0x3E, 0x80, 0xE0, 0x11, // NR11: duty 50%
        0x3E, 0xF3, 0xE0, 0x12, // NR12: volume 15, decreasing
        0x3E, 0x00, 0xE0, 0x13,
        0x3E, 0x87, 0xE0, 0x14, // trigger channel 1
        0x3E, 0x80, 0xE0, 0x1A, // NR30: wave DAC on
        0x3E, 0x20, 0xE0, 0x1C, // NR32: full volume
        0x3E, 0x87, 0xE0, 0x1E, // trigger channel 3
        0x3E, 0xF7, 0xE0, 0x21, // NR42
        0x3E, 0x55, 0xE0, 0x22, // NR43
        0x3E, 0x80, 0xE0, 0x23, // trigger channel 4
        0x3E, 0x05, 0xE0, 0x07, // TAC: on, 262144 Hz
        0x3E, 0x05, 0xE0, 0xFF, // IE: VBlank, timer
        0x21, 0x00, 0x80,       // LD HL,0x8000
        0xFB,                   // EI
    ];

    /// <summary>A loop body that changes the picture, the sound, VRAM and WRAM all the time.</summary>
    private static readonly byte[] LoopBody =
    [
        0xF0, 0x04,       // LDH A,(DIV)
        0x80,             // ADD A,B
        0x04,             // INC B
        0x22,             // LD (HL+),A
        0xCB, 0xAC,       // RES 5,H: keep HL in 0x8000-0x9FFF
        0xE0, 0x43,       // SCX
        0xE0, 0x13,       // NR13
        0xE0, 0x30,       // wave RAM
        0xEA, 0x00, 0xC0, // LD (0xC000),A
    ];

    /// <summary>The program at 0x150: <paramref name="setup"/>, then a loop of the body and <paramref name="loopExtra"/>; RETI handlers at 0x40 and 0x50.</summary>
    internal static byte[] Rom(byte cartridgeType = 0x00, int romBanks = 2, byte ramSizeCode = 0, byte cgbFlag = 0, bool sgb = false,
        byte[]? setup = null, byte[]? loopExtra = null)
    {
        byte[] loop = [.. LoopBody, .. loopExtra ?? []];
        if (loop.Length + 2 > 128) throw new ArgumentException("Loop too long for JR.");
        byte[] program = [.. Prologue, .. setup ?? [], .. loop, 0x18, (byte)-(loop.Length + 2)];
        byte[] rom = TestRoms.Create(cartridgeType, romBanks, ramSizeCode, cgbFlag, program, sgb, programAt: 0x150);
        rom[0x40] = 0xD9; // RETI
        rom[0x50] = 0xD9;
        return rom;
    }

    private static byte[] DmgRom() => Rom();

    // ------------------------------------------------------------------ helpers

    private static byte[] Save(GameBoy gb)
    {
        var writer = new StateWriter();
        gb.SaveState(writer);
        return writer.ToArray();
    }

    private static void Load(GameBoy gb, byte[] state) => gb.LoadState(new StateReader(state));

    /// <summary>Runs frames, hashing each frame's picture, the samples it made, VRAM and RAM.</summary>
    private static (string[] Hashes, bool Sound) Run(GameBoy gb, int frames)
    {
        var hashes = new string[frames];
        var samples = new float[gb.Apu.SampleRate * 2];
        bool sound = false;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int i = 0; i < frames; i++)
        {
            gb.RunFrame();
            int count = gb.Apu.ReadSamples(samples);
            foreach (float s in samples.AsSpan(0, count)) sound |= s != 0;
            hash.AppendData(MemoryMarshal.AsBytes(gb.FrameBuffer));
            hash.AppendData(MemoryMarshal.AsBytes(samples.AsSpan(0, count)));
            hash.AppendData(gb.Ppu.Vram);
            var (wram, hram) = gb.Bus.SnapshotRam();
            hash.AppendData(wram);
            hash.AppendData(hram);
            hashes[i] = Convert.ToHexString(hash.GetHashAndReset());
        }
        return (hashes, sound);
    }

    /// <summary>
    /// Runs <paramref name="before"/> frames, calls <paramref name="atSave"/>, saves, runs <paramref name="after"/>
    /// frames; then loads the state into the same console and into a new one built from the same ROM, and checks both
    /// run the same frames, sound and memory, and end in the same state.
    /// </summary>
    private static GameBoy AssertRoundTrip(byte[] rom, GameBoyOptions options, int before, int after,
        Action<GameBoy>? atSave = null, FakeTime? time = null)
    {
        var gb = new GameBoy(Cartridge.Load(rom, time), options);
        Run(gb, before);
        atSave?.Invoke(gb);
        gb.Apu.DiscardSamples();
        byte[] state = Save(gb);

        var (expected, sound) = Run(gb, after);
        Assert.True(sound, "the program makes no sound");
        byte[] expectedEnd = Save(gb);

        if (time is not null) time.Now += TimeSpan.FromDays(3); // a state never catches up on wall-clock time

        Load(gb, state);
        Assert.Equal(state, Save(gb));
        Assert.Equal(expected, Run(gb, after).Hashes);
        Assert.Equal(expectedEnd, Save(gb));

        var fresh = new GameBoy(Cartridge.Load(rom, time), options);
        Load(fresh, state);
        Assert.Equal(state, Save(fresh));
        Assert.Equal(expected, Run(fresh, after).Hashes);
        Assert.Equal(expectedEnd, Save(fresh));
        return fresh;
    }

    /// <summary>Sends an SGB command like a game: reset pulse, 128 bits LSB first, stop bit.</summary>
    internal static void Send(Bus bus, params byte[] bytes)
    {
        int packets = (bytes.Length + 15) / 16;
        var data = new byte[packets * 16];
        bytes.CopyTo(data, 0);
        for (int p = 0; p < packets; p++)
        {
            bus.Write(P1, 0x00);
            bus.Write(P1, 0x30);
            for (int bit = 0; bit < 128; bit++)
            {
                int value = (data[p * 16 + bit / 8] >> (bit % 8)) & 1;
                bus.Write(P1, (byte)(value == 1 ? 0x10 : 0x20));
                bus.Write(P1, 0x30);
            }
            bus.Write(P1, 0x20); // stop bit
            bus.Write(P1, 0x30);
        }
    }

    internal static byte Header(SgbCommand command, int packets = 1) => (byte)(((int)command << 3) | packets);

    // ------------------------------------------------------------------ round trips

    [Fact]
    public void The_State_Hash_Is_The_Same_At_Any_Sample_Rate()
    {
        var rom = DmgRom();
        GameBoy Make(int rate) => new(Cartridge.Load(rom), new GameBoyOptions { Model = HardwareModel.Dmg, AudioSampleRate = rate });
        GameBoy desktop = Make(44_100), phone = Make(48_000);
        Assert.True(Run(desktop, 10).Sound);
        Run(phone, 10);
        Assert.Equal(StateHash.Of(desktop), StateHash.Of(phone));
        Assert.NotEqual(Save(desktop), Save(phone)); // a real state keeps each host's mixer
    }

    /// <summary>The DMG palette and the SGB border are each host's settings: two devices with others hash the same.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_State_Hash_Is_The_Same_With_Any_Palette_Or_Border(bool sgb)
    {
        var rom = Rom(sgb: sgb);
        var model = sgb ? HardwareModel.Sgb : HardwareModel.Dmg;
        var desktop = new GameBoy(Cartridge.Load(rom), new GameBoyOptions { Model = model, SgbBorder = true });
        var phone = new GameBoy(Cartridge.Load(rom), new GameBoyOptions { Model = model, SgbBorder = false });
        ((IHasMonochromePalette)phone).DmgPalette = [0xFFFFFFFF, 0xFFAAAAAA, 0xFF555555, 0xFF000000];
        Run(desktop, 10);
        Run(phone, 10);
        Assert.False(desktop.Ppu.FrameBuffer.SequenceEqual(phone.Ppu.FrameBuffer));
        Assert.Equal(StateHash.Of(desktop), StateHash.Of(phone));
    }

    [Fact]
    public void Dmg_State_Replays_Exactly()
    {
        AssertRoundTrip(DmgRom(), new GameBoyOptions { Model = HardwareModel.Dmg }, before: 20, after: 30);
    }

    [Fact]
    public void Cgb_State_In_Double_Speed_Replays_Exactly()
    {
        byte[] rom = Rom(cgbFlag: 0x80,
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
        AssertRoundTrip(rom, new GameBoyOptions { Model = HardwareModel.Cgb }, before: 20, after: 30,
            atSave: gb => Assert.True(gb.Bus.DoubleSpeed));
    }

    [Fact]
    public void Cgb_State_With_An_HBlank_Dma_In_Progress_Replays_Exactly()
    {
        byte[] rom = Rom(cgbFlag: 0x80, setup:
        [
            0x3E, 0xC0, 0xE0, 0x51, 0x3E, 0x00, 0xE0, 0x52, // source 0xC000
            0x3E, 0x80, 0xE0, 0x53, 0x3E, 0x00, 0xE0, 0x54, // destination 0x8000
            0xF0, 0x44, 0xFE, 0x64, 0x20, 0xFA,             // wait for LY = 100
            0x3E, 0xFF, 0xE0, 0x55,                         // HBlank DMA of 128 blocks
        ]);
        AssertRoundTrip(rom, new GameBoyOptions { Model = HardwareModel.Cgb }, before: 1, after: 10,
            atSave: gb => Assert.Equal(0, gb.Bus.Read(0xFF55) & 0x80)); // bit 7 clear: still copying
    }

    [Fact]
    public void Sgb_State_With_Palettes_Border_Mask_And_A_Pending_Transfer_Replays_Exactly()
    {
        var options = new GameBoyOptions { Model = HardwareModel.Sgb, SgbBorder = true };
        var loaded = AssertRoundTrip(Rom(sgb: true), options, before: 5, after: 20, atSave: gb =>
        {
            Send(gb.Bus, Header(SgbCommand.Pal01), 0x1F, 0x00, 0xE0, 0x03, 0x00, 0x7C, 0xFF, 0x7F, 0x1F, 0x00, 0xE0, 0x03, 0x00, 0x7C);
            Send(gb.Bus, Header(SgbCommand.AttrDiv), 0x1B, 0x09);
            Send(gb.Bus, Header(SgbCommand.PctTrn));
            gb.RunFrame(); // the transfer reads the next frame
            Send(gb.Bus, Header(SgbCommand.MltReq), 0x01);
            Send(gb.Bus, Header(SgbCommand.MaskEn), 0x01);
            Send(gb.Bus, Header(SgbCommand.AttrTrn)); // still waiting for its frame when saved

            Assert.True(gb.Sgb!.BorderLoaded);
            Assert.Equal(SgbMask.Freeze, gb.Sgb.Mask);
            Assert.Equal(2, gb.Joypad.PlayerCount);
        });
        Assert.True(loaded.Sgb!.BorderLoaded);
        Assert.Equal(SgbMask.Freeze, loaded.Sgb.Mask);
        Assert.Equal(2, loaded.Joypad.PlayerCount);
    }

    [Fact]
    public void Sgb_Load_Renders_The_Saved_Picture()
    {
        var options = new GameBoyOptions { Model = HardwareModel.Sgb, SgbBorder = true };
        byte[] rom = Rom(sgb: true);
        var gb = new GameBoy(Cartridge.Load(rom), options);
        Run(gb, 3);
        Send(gb.Bus, Header(SgbCommand.Pal01), 0x1F, 0x00, 0xE0, 0x03, 0x00, 0x7C, 0xFF, 0x7F, 0x1F, 0x00, 0xE0, 0x03, 0x00, 0x7C);
        byte[] state = Save(gb);
        uint[] picture = gb.FrameBuffer.ToArray();

        var fresh = new GameBoy(Cartridge.Load(rom), options);
        Load(fresh, state);
        Assert.Equal(picture, fresh.FrameBuffer.ToArray());
    }

    [Fact]
    public void Mbc3_State_Keeps_The_Clock_Without_Catching_Up()
    {
        byte[] rom = Rom(cartridgeType: 0x10, romBanks: 4, ramSizeCode: 0x03,
            setup: [0x3E, 0x0A, 0xEA, 0x00, 0x00], // RAM and clock on
            loopExtra:
            [
                0x3E, 0x00, 0xEA, 0x00, 0x60, 0x3C, 0xEA, 0x00, 0x60, // latch
                0x3E, 0x08, 0xEA, 0x00, 0x40, 0xFA, 0x00, 0xA0,       // read the seconds
                0xEA, 0x00, 0xC1,
                0x3E, 0x00, 0xEA, 0x00, 0x40,                         // RAM bank 0
                0xF0, 0x04, 0xEA, 0x00, 0xA0,                         // DIV into RAM
            ]);
        var time = new FakeTime(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        (int, int, int, int, bool) clock = default;
        AssertRoundTrip(rom, new GameBoyOptions { Model = HardwareModel.Dmg }, before: 70, after: 100, time: time,
            atSave: gb =>
            {
                var rtc = ((Mbc3Cartridge)gb.Cartridge).Clock!;
                Assert.False(rtc.Halted);
                clock = (rtc.Seconds, rtc.Minutes, rtc.Hours, rtc.Days, rtc.DayCarry);
            });

        Assert.NotEqual(default, clock);
        var fresh = new GameBoy(Cartridge.Load(rom, time), new GameBoyOptions { Model = HardwareModel.Dmg });
        var original = new GameBoy(Cartridge.Load(rom, time), new GameBoyOptions { Model = HardwareModel.Dmg });
        Run(original, 70);
        byte[] state = Save(original);
        time.Now += TimeSpan.FromDays(10);
        Load(fresh, state);
        var restored = ((Mbc3Cartridge)fresh.Cartridge).Clock!;
        Assert.Equal(clock, (restored.Seconds, restored.Minutes, restored.Hours, restored.Days, restored.DayCarry));
    }

    [Fact]
    public void Mbc5_State_Restores_Banked_Ram()
    {
        byte[] rom = Rom(cartridgeType: 0x1B, romBanks: 4, ramSizeCode: 0x03,
            setup: [0x3E, 0x0A, 0xEA, 0x00, 0x00], // RAM on
            loopExtra:
            [
                0xEA, 0x00, 0xA0,       // RAM
                0xE6, 0x03,             // AND 3
                0xEA, 0x00, 0x40,       // RAM bank
                0xEA, 0x00, 0x20,       // ROM bank
                0xFA, 0x00, 0x40,       // read the banked ROM
                0xEA, 0x01, 0xA0,
            ]);
        var loaded = AssertRoundTrip(rom, new GameBoyOptions { Model = HardwareModel.Dmg }, before: 20, after: 30,
            atSave: gb => Assert.NotEqual(0, ((Mbc5Cartridge)gb.Cartridge).CurrentRamBank));

        byte[] sav = loaded.Cartridge.ExportSaveData();
        for (int bank = 0; bank < 4; bank++)
            Assert.NotEqual(0xFF, sav[bank * 0x2000]); // every bank was written before the save
    }

    [Fact]
    public void Mbc1_State_Restores_Its_Banks()
    {
        byte[] rom = Rom(cartridgeType: 0x03, romBanks: 4, ramSizeCode: 0x03,
            setup: [0x3E, 0x0A, 0xEA, 0x00, 0x00, 0x3E, 0x01, 0xEA, 0x00, 0x60], // RAM on, advanced banking
            loopExtra:
            [
                0xEA, 0x00, 0xA0,       // RAM
                0xE6, 0x03,             // AND 3
                0xEA, 0x00, 0x40,       // BANK2: RAM bank
                0xEA, 0x00, 0x20,       // BANK1: ROM bank
                0xFA, 0x00, 0x40,       // read the banked ROM
            ]);
        AssertRoundTrip(rom, new GameBoyOptions { Model = HardwareModel.Dmg }, before: 20, after: 30);
    }

    [Fact]
    public void Loading_Marks_The_Battery_Save_Dirty()
    {
        byte[] rom = Rom(cartridgeType: 0x1B, romBanks: 4, ramSizeCode: 0x03);
        var gb = new GameBoy(Cartridge.Load(rom), new GameBoyOptions { Model = HardwareModel.Dmg });
        Run(gb, 2);
        byte[] state = Save(gb);
        IGameMedia media = gb.Cartridge;
        media.SaveDirty = false;

        Load(gb, state);

        Assert.True(media.SaveDirty);
    }

    // ------------------------------------------------------------------ refusals

    [Fact]
    public void A_State_For_Another_Game_Is_Refused_Before_Anything_Changes()
    {
        byte[] rom = DmgRom();
        var gb = new GameBoy(Cartridge.Load(rom), new GameBoyOptions { Model = HardwareModel.Dmg });
        Run(gb, 5);
        byte[] state = Save(gb);

        byte[] other = DmgRom();
        other[0x14E] = 0x12; // global checksum, outside the header checksum
        var target = new GameBoy(Cartridge.Load(other), new GameBoyOptions { Model = HardwareModel.Dmg });
        Run(target, 2);
        byte[] before = Save(target);

        var error = Assert.Throws<StateException>(() => Load(target, state));
        Assert.Equal("This state is for another game.", error.Message);
        Assert.Equal(before, Save(target));
    }

    [Fact]
    public void A_State_For_Another_Model_Is_Refused_Before_Anything_Changes()
    {
        byte[] rom = DmgRom();
        var gb = new GameBoy(Cartridge.Load(rom), new GameBoyOptions { Model = HardwareModel.Dmg });
        Run(gb, 5);
        byte[] state = Save(gb);

        var target = new GameBoy(Cartridge.Load(rom), new GameBoyOptions { Model = HardwareModel.Mgb });
        Run(target, 2);
        byte[] before = Save(target);

        var error = Assert.Throws<StateException>(() => Load(target, state));
        Assert.Equal("This state is for another hardware model.", error.Message);
        Assert.Equal(before, Save(target));
    }

    [Fact]
    public void A_Newer_Chunk_Version_Is_Refused()
    {
        var gb = new GameBoy(Cartridge.Load(DmgRom()), new GameBoyOptions { Model = HardwareModel.Dmg });
        Run(gb, 2);
        byte[] state = Save(gb);
        int at = state.AsSpan().IndexOf("PPU "u8);
        Assert.True(at >= 0);
        state[at + 4] = 2; // version 2

        var error = Assert.Throws<StateException>(() => Load(gb, state));
        Assert.Contains("newer", error.Message);
    }

    /// <summary>Joypad state version 2 carries the buttons held; a version 1 state keeps the ones the host holds.</summary>
    [Theory]
    [InlineData(2, 0x0E)] // A, as saved
    [InlineData(1, 0x0D)] // B, held on this host
    public void The_Buttons_Held_Come_From_A_Version_2_State(int version, int expected)
    {
        var gb = new GameBoy(Cartridge.Load(DmgRom()), new GameBoyOptions { Model = HardwareModel.Dmg });
        Run(gb, 2);
        gb.SetButton(Button.A, true);
        byte[] state = Save(gb);
        int at = state.AsSpan().IndexOf("JOYP"u8);
        state[at + 4] = (byte)version;

        var fresh = new GameBoy(Cartridge.Load(DmgRom()), new GameBoyOptions { Model = HardwareModel.Dmg });
        fresh.SetButton(Button.B, true);
        Load(fresh, state);
        fresh.Joypad.Write(0x10); // the action buttons
        Assert.Equal(expected, fresh.Joypad.Read() & 0x0F);
    }

    /// <summary>
    /// Serial state version 2 carries the partner's byte for a transfer under way (a cable in the same process answers
    /// at once); from a version 1 state the transfer ends as if nothing were plugged in.
    /// </summary>
    [Theory]
    [InlineData(2, 0x5A)]
    [InlineData(1, 0xFF)]
    public void A_Reply_Under_Way_Comes_From_A_Version_2_State(int version, int expected)
    {
        var master = new GameBoy(Cartridge.Load(DmgRom()), new GameBoyOptions { Model = HardwareModel.Dmg });
        var slave = new GameBoy(Cartridge.Load(DmgRom()), new GameBoyOptions { Model = HardwareModel.Dmg });
        _ = new AcidBoy.GB.Link.LocalLink(master, slave);
        slave.Serial.Write(0xFF01, 0x5A);
        slave.Serial.Write(0xFF02, 0x80); // armed, external clock
        master.Serial.Write(0xFF01, 0x33);
        master.Serial.Write(0xFF02, 0x81); // start: the slave answers at once
        byte[] state = Save(master);
        int at = state.AsSpan().IndexOf("SER "u8);
        state[at + 4] = (byte)version;

        var fresh = new GameBoy(Cartridge.Load(DmgRom()), new GameBoyOptions { Model = HardwareModel.Dmg });
        Load(fresh, state);
        fresh.Serial.Tick(8 * 512);
        Assert.False(fresh.Serial.TransferRequested);
        Assert.Equal(expected, fresh.Serial.Read(0xFF01));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(100)]
    [InlineData(-1)]
    public void A_Truncated_State_Is_Refused(int length)
    {
        var gb = new GameBoy(Cartridge.Load(DmgRom()), new GameBoyOptions { Model = HardwareModel.Dmg });
        Run(gb, 2);
        byte[] state = Save(gb);
        byte[] truncated = state[..(length < 0 ? state.Length + length : length)];

        Assert.Throws<StateException>(() => Load(gb, truncated));
    }

    // ------------------------------------------------------------------ size

    [Fact]
    public void State_Sizes()
    {
        foreach (var (name, rom, model) in new[]
        {
            ("DMG", DmgRom(), HardwareModel.Dmg),
            ("CGB", Rom(cgbFlag: 0x80), HardwareModel.Cgb),
            ("SGB", Rom(sgb: true), HardwareModel.Sgb),
        })
        {
            var gb = new GameBoy(Cartridge.Load(rom), new GameBoyOptions { Model = model });
            gb.RunFrame();
            int size = Save(gb).Length;
            output.WriteLine($"{name}: {size} bytes");
            Assert.InRange(size, 1, 512 * 1024);
        }
    }
}
