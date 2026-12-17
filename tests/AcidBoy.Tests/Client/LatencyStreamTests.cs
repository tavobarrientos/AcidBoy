using System.Diagnostics;

namespace AcidBoy.Tests.Client;

public class LatencyStreamTests
{
    [Fact]
    public void Writes_Arrive_Late_And_In_Order_Without_Slowing_The_Writer()
    {
        var (a, b) = LatencyStream.CreatePair(TimeSpan.FromMilliseconds(100));
        var clock = Stopwatch.StartNew();
        for (byte i = 0; i < 50; i++) a.Write([i]);
        Assert.True(clock.ElapsedMilliseconds < 50, $"writing took {clock.ElapsedMilliseconds} ms");

        var received = new byte[50];
        b.ReadExactly(received);
        Assert.InRange(clock.ElapsedMilliseconds, 90, 2_000);
        Assert.Equal(Enumerable.Range(0, 50).Select(i => (byte)i), received);

        b.Write([7]); // the other direction is delayed too
        clock.Restart();
        var back = new byte[1];
        a.ReadExactly(back);
        Assert.Equal(7, back[0]);
        Assert.InRange(clock.ElapsedMilliseconds, 90, 2_000);
    }

    [Fact]
    public void Closing_Ends_The_Partners_Stream_After_The_Delayed_Bytes()
    {
        var (a, b) = LatencyStream.CreatePair(TimeSpan.FromMilliseconds(30));
        a.Write([1, 2, 3]);
        a.Dispose();
        var received = new byte[3];
        b.ReadExactly(received);
        Assert.Equal([1, 2, 3], received);
        Assert.Throws<EndOfStreamException>(() => b.ReadExactly(new byte[1]));
    }
}
