using System.Collections.Concurrent;
using System.Diagnostics;
using AcidBoy.Client.Link;
using AcidBoy.GB;
using AcidBoy.Tests.GB;

namespace AcidBoy.Tests.Client;

public class PacketStreamTests
{
    private static void WaitFor(Func<bool> condition, int timeoutMs = 5000)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("timed out");
            Thread.Sleep(5);
        }
    }

    [Fact]
    public void Writes_Go_Out_In_Order_In_Packets_No_Bigger_Than_The_Limit()
    {
        var sent = new ConcurrentQueue<byte[]>();
        using var stream = new PacketStream((packet, _) =>
        {
            sent.Enqueue(packet.ToArray());
            return ValueTask.CompletedTask;
        }, maxPacket: 4);

        byte[] data = Enumerable.Range(0, 50).Select(i => (byte)i).ToArray();
        for (int i = 0; i < data.Length; i += 7) stream.Write(data, i, Math.Min(7, data.Length - i));

        WaitFor(() => sent.Sum(p => p.Length) == data.Length);
        Assert.All(sent, p => Assert.InRange(p.Length, 1, 4));
        Assert.Equal(data, sent.SelectMany(p => p).ToArray());
    }

    [Fact]
    public void Concurrent_Writes_Keep_Each_Message_Whole()
    {
        var received = new List<byte>();
        using var stream = new PacketStream((packet, _) =>
        {
            lock (received) received.AddRange(packet.ToArray());
            return ValueTask.CompletedTask;
        }, maxPacket: 3);

        // Two threads write 10-byte messages filled with their own id, like the link's main and read threads.
        Parallel.For(0, 2, id =>
        {
            for (int i = 0; i < 100; i++) stream.Write(Enumerable.Repeat((byte)id, 10).ToArray());
        });
        WaitFor(() => { lock (received) return received.Count == 2000; });
        for (int i = 0; i < received.Count; i += 10)
            Assert.All(received.GetRange(i, 10), b => Assert.Equal(received[i], b));
    }

    [Fact]
    public void Received_Packets_Are_Read_Across_Their_Boundaries()
    {
        using var stream = new PacketStream((_, _) => ValueTask.CompletedTask, maxPacket: 20);
        stream.Receive([1, 2, 3]);
        stream.Receive([4]);
        stream.Receive([5, 6]);

        var buffer = new byte[5];
        stream.ReadExactly(buffer);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, buffer);
        Assert.Equal(1, stream.Read(buffer));
        Assert.Equal(6, buffer[0]);
    }

    [Fact]
    public void A_Read_Waits_For_The_Next_Packet()
    {
        using var stream = new PacketStream((_, _) => ValueTask.CompletedTask, maxPacket: 20);
        var read = Task.Run(() =>
        {
            var buffer = new byte[2];
            stream.ReadExactly(buffer);
            return buffer;
        });
        Thread.Sleep(50);
        Assert.False(read.IsCompleted);
        stream.Receive([7]);
        stream.Receive([8]);
        Assert.Equal(new byte[] { 7, 8 }, read.Result);
    }

    [Fact]
    public void Completing_Ends_Reads_With_Or_Without_An_Error()
    {
        using var clean = new PacketStream((_, _) => ValueTask.CompletedTask, maxPacket: 20);
        clean.Receive([1]);
        clean.Complete();
        var buffer = new byte[4];
        Assert.Equal(1, clean.Read(buffer)); // what arrived before the end is still read
        Assert.Equal(0, clean.Read(buffer));
        Assert.Throws<IOException>(() => clean.Write([1]));

        using var failed = new PacketStream((_, _) => ValueTask.CompletedTask, maxPacket: 20);
        failed.Complete(new InvalidOperationException("Bluetooth turned off"));
        var ex = Assert.Throws<IOException>(() => failed.Read(buffer));
        Assert.Equal("Bluetooth turned off", ex.Message);
    }

    [Fact]
    public void A_Failing_Transport_Ends_The_Stream()
    {
        using var stream = new PacketStream((_, _) => throw new InvalidOperationException("disconnected"), maxPacket: 20);
        stream.Write([1, 2, 3]);
        WaitFor(() => stream.IsCompleted);
        Assert.Throws<IOException>(() => stream.Read(new byte[1]));
    }

    [Fact]
    public void Disposing_Sends_What_Is_Queued_Then_Disconnects()
    {
        var sent = new ConcurrentQueue<byte>();
        bool disconnected = false;
        var stream = new PacketStream(async (packet, ct) =>
        {
            await Task.Delay(20, ct); // a slow radio
            foreach (byte b in packet.ToArray()) sent.Enqueue(b);
        }, maxPacket: 1, () => disconnected = true);

        stream.Write([1, 2, 3]); // e.g. the link's goodbye
        stream.Dispose();
        Assert.Equal(new byte[] { 1, 2, 3 }, sent.ToArray());
        Assert.True(disconnected);
    }

    [Fact]
    public void A_Network_Link_Runs_Over_Small_Slow_Packets()
    {
        // Two PacketStreams wired to each other through 20-byte packets that take a few ms: a BLE link without radios.
        PacketStream? a = null, b = null;
        a = new PacketStream(async (packet, ct) =>
        {
            await Task.Delay(1, ct);
            b!.Receive(packet.Span);
        }, maxPacket: 20, () => b?.Complete());
        b = new PacketStream(async (packet, ct) =>
        {
            await Task.Delay(1, ct);
            a.Receive(packet.Span);
        }, maxPacket: 20, () => a.Complete());

        using var host = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "A LONG GAME TITLE THAT SPANS PACKETS", null, isHost: true, "ble");
        using var join = NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "MASTER", null, isHost: false, "ble");
        host.MaxLead = join.MaxLead = LinkStepping.MaxLead(internet: true, Ppu.DotsPerFrame);
        var clock = Stopwatch.StartNew();
        while (host.PeerTitle is null || join.PeerTitle is null)
        {
            Assert.True(clock.ElapsedMilliseconds < 5000, "no handshake");
            host.Poll();
            join.Poll();
            Thread.Sleep(5);
        }
        Assert.Equal("A LONG GAME TITLE THAT SPANS PACKETS", join.PeerTitle);

        GameBoy slave = LinkTests.Create([0x3E, 0x99, 0xE0, 0x01, 0x3E, 0x80, 0xE0, 0x02, 0x18, 0xFE]);
        GameBoy master = LinkTests.Create([0x3E, 0x42, 0xE0, 0x01, 0x3E, 0x81, 0xE0, 0x02, 0x18, 0xFE]);
        host.Attach(slave);
        join.Attach(master);
        for (int i = 0; i < 60 && master.Serial.Read(0xFF01) != 0x99; i++)
        {
            host.Run(slave, Ppu.DotsPerFrame / 2, 10);
            join.Run(master, Ppu.DotsPerFrame / 2, 10);
        }
        Assert.Equal(0x99, master.Serial.Read(0xFF01));
        Assert.Equal(0x42, slave.Serial.Read(0xFF01));

        bool closed = false;
        host.Closed += _ => closed = true;
        join.Dispose();
        clock.Restart();
        while (!closed)
        {
            Assert.True(clock.ElapsedMilliseconds < 5000, "no goodbye");
            host.Poll();
            Thread.Sleep(5);
        }
        Assert.Null(host.Error); // the goodbye made it through before the stream closed
    }
}
