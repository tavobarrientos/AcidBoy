using AcidBoy.Core;
using AcidBoy.GBA;
using AcidBoy.Tests.GBA;

namespace AcidBoy.Tests.Client;

public class StateHashTests
{
    private static GameBoyAdvance Console() => new(GbaCartridge.Load(GbaTestRoms.Create()), new EmulatorOptions());

    [Fact]
    public void Fnv1a_Of_Known_Bytes()
    {
        Assert.Equal(14695981039346656037UL, StateHash.Of(ReadOnlySpan<byte>.Empty));
        Assert.Equal(0xAF63DC4C8601EC8CUL, StateHash.Of("a"u8));
        Assert.Equal(0x85944171F73967E8UL, StateHash.Of("foobar"u8));
    }

    [Fact]
    public void Two_Consoles_In_The_Same_State_Hash_The_Same_And_Running_Changes_It()
    {
        var a = Console();
        var b = Console();
        a.RunFrame();
        b.RunFrame();
        Assert.Equal(StateHash.Of(a), StateHash.Of(b));

        a.RunFrame();
        Assert.NotEqual(StateHash.Of(a), StateHash.Of(b));
        b.RunFrame();
        Assert.Equal(StateHash.Of(a), StateHash.Of(b));
    }
}
