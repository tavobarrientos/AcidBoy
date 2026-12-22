using System.Buffers.Binary;
using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GB.Cartridges;
using AcidBoy.GB.Hardware;

namespace AcidBoy.Tests.GB;

/// <summary>
/// The Game Boy's <see cref="ISessionClock"/>: the MBC3 clock already counts emulated dots, so a session clock changes
/// nothing, and two consoles on hosts a day apart read the same time from the same state.
/// </summary>
public class SessionClockTests
{
    private sealed class FakeTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    /// <summary>Reads the clock's seconds into WRAM (0xC100) all the time.</summary>
    private static readonly byte[] ClockRom = SaveStateTests.Rom(cartridgeType: 0x10, romBanks: 4, ramSizeCode: 0x03,
        setup: [0x3E, 0x0A, 0xEA, 0x00, 0x00], // RAM and clock on
        loopExtra:
        [
            0x3E, 0x00, 0xEA, 0x00, 0x60, 0x3C, 0xEA, 0x00, 0x60, // latch
            0x3E, 0x08, 0xEA, 0x00, 0x40, 0xFA, 0x00, 0xA0,       // read the seconds
            0xEA, 0x00, 0xC1,
        ]);

    private static GameBoy Console(TimeProvider time) =>
        new(Cartridge.Load(ClockRom, time), new GameBoyOptions { Model = HardwareModel.Dmg });

    private static byte[] Save(GameBoy gb)
    {
        var writer = new StateWriter();
        gb.SaveState(writer);
        return writer.ToArray();
    }

    private static SessionClock Clock(GameBoy gb, DateTimeOffset start, long startCycles) =>
        new(start, startCycles, () => gb.Bus.ElapsedDots, GameBoy.CpuClockRate);

    [Fact]
    public void Switching_To_A_Session_Clock_And_Back_Changes_Nothing()
    {
        var host = new FakeTime(new DateTimeOffset(2026, 3, 5, 14, 7, 9, TimeSpan.Zero));
        var gb = Console(host);
        for (int f = 0; f < 70; f++) gb.RunFrame();
        byte[] before = Save(gb);

        gb.UseSessionClock(Clock(gb, new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.FromHours(9)), gb.Bus.ElapsedDots));
        Assert.Equal(before, Save(gb));
        for (int f = 0; f < 70; f++) gb.RunFrame();
        gb.UseSessionClock(null);
        var rtc = ((Mbc3Cartridge)gb.Cartridge).Clock!;
        Assert.Equal(2, rtc.Seconds); // 140 frames: the clock counted the emulated time, no jump either way

        // The .sav keeps the host's time, so the next session catches up on the real time that passed.
        byte[] sav = gb.Cartridge.ExportSaveData();
        Assert.Equal(host.Now.ToUnixTimeSeconds(), BinaryPrimitives.ReadInt64LittleEndian(sav.AsSpan(sav.Length - 8)));
    }

    [Fact]
    public void Two_Hosts_A_Day_Apart_Read_The_Same_Time_From_The_Same_State()
    {
        var original = Console(new FakeTime(new DateTimeOffset(2026, 3, 5, 14, 7, 9, TimeSpan.Zero)));
        for (int f = 0; f < 30; f++) original.RunFrame();
        var start = new DateTimeOffset(2026, 3, 5, 8, 7, 9, TimeSpan.FromHours(-6));
        long startCycles = original.Bus.ElapsedDots;
        original.UseSessionClock(Clock(original, start, startCycles)); // the clock first, then the state, as a mirrored link does
        byte[] state = Save(original);

        var copy = Console(new FakeTime(new DateTimeOffset(2026, 3, 6, 9, 0, 0, TimeSpan.Zero)));
        copy.UseSessionClock(Clock(copy, start, startCycles));
        copy.LoadState(new StateReader(state));
        for (int f = 0; f < 200; f++)
        {
            original.RunFrame();
            copy.RunFrame();
            Assert.True(original.Bus.Peek(0xC100) == copy.Bus.Peek(0xC100), $"frame {f}: the clocks differ");
            Assert.True(StateHash.Of(original) == StateHash.Of(copy), $"frame {f}: the states differ");
        }
        Assert.NotEqual(0, original.Bus.Peek(0xC100));
    }
}
