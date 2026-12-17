using AcidBoy.Core;
using AcidBoy.GBA;

namespace AcidBoy.Tests.GBA;

/// <summary>
/// <see cref="StateHash"/> of a GBA: the same game hashes the same whatever the host's sample rate, while a real
/// state still keeps the resampler and the filter so sound goes on without a click.
/// </summary>
public class StateHashTests
{
    /// <summary>A console playing a PSG square and noise at <paramref name="sampleRate"/>, idling in <c>b .</c>.</summary>
    private static GameBoyAdvance Playing(int sampleRate)
    {
        var gba = new GameBoyAdvance(GbaCartridge.Load(GbaTestRoms.Create()), new EmulatorOptions { AudioSampleRate = sampleRate });
        gba.Io.Write16(0x084, 0x0080); // SOUNDCNT_X: power
        gba.Io.Write16(0x082, 0x0002); // SOUNDCNT_H: PSG 100%
        gba.Io.Write16(0x080, 0x9977); // SOUNDCNT_L: channels 1 and 4 on both sides, full volume
        gba.Io.Write16(0x062, 0xF080); // NR11/NR12: 50% duty, volume 15
        gba.Io.Write16(0x064, 0x8500); // NR13/NR14: trigger
        gba.Io.Write16(0x078, 0xA000); // NR41/NR42: volume 10
        gba.Io.Write16(0x07C, 0x8021); // NR43/NR44: trigger
        return gba;
    }

    private static byte[] Save(GameBoyAdvance gba)
    {
        var writer = new StateWriter();
        gba.SaveState(writer);
        return writer.ToArray();
    }

    [Fact]
    public void The_Same_Game_Hashes_The_Same_At_Any_Sample_Rate_Read_Or_Not()
    {
        GameBoyAdvance desktop = Playing(44_100), phone = Playing(48_000);
        var samples = new float[8192];
        bool sound = false;
        for (int f = 0; f < 20; f++)
        {
            desktop.RunFrame();
            phone.RunFrame(); // a hidden copy: nobody reads its sound
            int count = desktop.Audio.ReadSamples(samples);
            sound |= samples.AsSpan(0, count).ContainsAnyExcept(0f);
            Assert.Equal(StateHash.Of(desktop), StateHash.Of(phone));
        }
        Assert.True(sound);
        Assert.NotEqual(Save(desktop), Save(phone)); // a real state keeps each host's resampler and filter
    }

    [Fact]
    public void A_State_Written_For_A_Hash_Leaves_Out_Only_The_Host_Output()
    {
        var gba = Playing(44_100);
        for (int f = 0; f < 3; f++) gba.RunFrame();
        var hashed = new StateWriter { ForHash = true };
        gba.SaveState(hashed);
        // The resampler's phase (a double) and the two filter capacitors (floats).
        Assert.Equal(Save(gba).Length - 16, hashed.Written.Length);
        Assert.Equal(StateHash.Of(hashed.Written), StateHash.Of(gba));
    }
}
