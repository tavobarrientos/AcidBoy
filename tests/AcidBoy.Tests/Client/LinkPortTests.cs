using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using AcidBoy.Client.Link;
using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GB.Link;
using AcidBoy.Tests.GB;

namespace AcidBoy.Tests.Client;

/// <summary>
/// The link stack on a console other than the Game Boy: a fake port with 16- and 32-bit words and a clock unlike
/// either console's, so a leftover Game Boy constant shows up.
/// </summary>
public class LinkPortTests
{
    /// <summary>
    /// A console whose parent starts one transfer at <see cref="StartAt"/> that takes <see cref="Duration"/> cycles,
    /// and whose child listens from power-on. Like a GBA in Multiplayer mode, it stops exactly at the cycle asked.
    /// </summary>
    internal class FakePort(LinkWord send, long startAt = -1) : ILinkPort
    {
        public const long PerSecond = 1_000_003, PerFrame = 16_661;
        public const long Duration = 3_000;

        public long StartAt { get; } = startAt;
        public LinkWord? Received { get; private set; }
        public int Completed { get; private set; }
        private bool _transferring;
        private long _endsAt;
        private LinkWord? _reply;

        public long CyclesPerSecond => PerSecond;
        public long CyclesPerFrame => PerFrame;
        public long Cycles { get; private set; }
        public ILinkCable? Cable { get; set; }
        public int PlayerId { get; set; } = -1;
        public bool WaitingForLink { get; private set; }
        public bool Listening => StartAt < 0 && Completed == 0;
        public bool TransferRequested => _transferring || Listening;
        public long TransferRequests { get; private set; } = 1; // the child is armed from the start

        public long RunCycles(long cycles)
        {
            long start = Cycles, end = Cycles + cycles;
            while (Cycles < end && !WaitingForLink)
            {
                if (Cycles == StartAt)
                {
                    _transferring = true;
                    _endsAt = Cycles + Duration;
                    TransferRequests++;
                    Cable?.TransferStarted(send);
                }
                Cycles++;
                if (_transferring && Cycles == _endsAt)
                {
                    if (_reply is { } reply) Complete(reply);
                    else if (Cable is not null) WaitingForLink = true;
                    else Complete(LinkWord.Idle(send.Bits));
                }
            }
            return Cycles - start;
        }

        public LinkWord Receive(LinkWord fromParent)
        {
            if (!Listening) return LinkWord.Idle(fromParent.Bits);
            Received = fromParent;
            Completed++;
            return send;
        }

        public void SetReply(LinkWord reply)
        {
            if (!_transferring) return;
            _reply = reply;
            if (WaitingForLink) Complete(reply);
        }

        public void Disconnect(ILinkCable cable)
        {
            if (!ReferenceEquals(Cable, cable)) return;
            Cable = null;
            if (WaitingForLink) Complete(LinkWord.Idle(send.Bits));
        }

        private void Complete(LinkWord word)
        {
            _transferring = false;
            WaitingForLink = false;
            _reply = null;
            Received = word;
            Completed++;
        }
    }

    /// <summary>A <see cref="FakePort"/> that says it is a Game Boy Advance, as the network link learns families from emulators.</summary>
    private sealed class FakeAdvance() : FakePort(LinkWord.Idle(16)), IEmulator
    {
        public IGameMedia Media => throw new NotSupportedException();
        public ConsoleFamily Family => ConsoleFamily.GameBoyAdvance;
        public int FrameWidth => 240;
        public int FrameHeight => 160;
        public ReadOnlySpan<uint> FrameBuffer => [];
        public ScreenArea ScreenArea => new(0, 0, 240, 160);
        public double FramesPerSecond => 60;
        public int MaxPlayers => 1;
        public void SetButton(int player, Button button, bool pressed) { }
        public void RunFrame() => RunCycles(CyclesPerFrame);
        public IAudioSource Audio => throw new NotSupportedException();
        public ColorCorrection ColorCorrection => ColorCorrection.None;
    }

    private static void WaitFor(Func<bool> condition, params NetworkLink[] links)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > 5000) throw new TimeoutException("link did not reach the expected state");
            foreach (var link in links) link.Poll();
            Thread.Sleep(5);
        }
    }

    private static (NetworkLink Host, NetworkLink Join) StreamLinks(ConsoleFamily? hostFamily, ConsoleFamily? joinFamily)
    {
        var (a, b) = DuplexStream.CreatePair();
        return (NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "HOST", null, isHost: true, "test", hostFamily),
                NetworkLink.Connect(_ => Task.FromResult<Stream>(b), "JOIN", null, isHost: false, "test", joinFamily));
    }

    [Theory]
    [InlineData(0xBEEFu, 0x1234u, 16)]
    [InlineData(0xFFFFFFFFu, 0x89ABCDEFu, 32)]
    public void A_Local_Cable_Swaps_Words_And_Numbers_The_Players(uint parentWord, uint childWord, byte bits)
    {
        var parent = new FakePort(new LinkWord(parentWord, bits), startAt: 1_000);
        var child = new FakePort(new LinkWord(childWord, bits));
        var link = new LocalLink(parent, child);
        Assert.Equal((0, 1), (parent.PlayerId, child.PlayerId));
        Assert.Same(parent, link.Parent);

        LinkStepping.RunLocalFrame(child, parent);

        Assert.Equal(FakePort.PerFrame / 8 * 8, parent.Cycles); // slices of this console's frame, stopped exactly
        Assert.Equal(new LinkWord(childWord, bits), parent.Received);
        Assert.Equal(new LinkWord(parentWord, bits), child.Received);

        link.Disconnect();
        Assert.Null(parent.Cable);
        Assert.Null(child.Cable);
    }

    [Theory]
    [InlineData(0xBEEFu, 0xFFFFu, 16)]
    [InlineData(0xFFFFFFFFu, 0x01234567u, 32)]
    public void A_Network_Link_Swaps_Words_In_The_Consoles_Own_Cycles(uint parentWord, uint childWord, byte bits)
    {
        var (host, join) = StreamLinks(ConsoleFamily.GameBoyAdvance, ConsoleFamily.GameBoyAdvance);
        using var owned1 = host;
        using var owned2 = join;
        var parent = new FakePort(new LinkWord(parentWord, bits), startAt: 5_000);
        var child = new FakePort(new LinkWord(childWord, bits));
        host.Attach(parent);
        join.Attach(child);
        // The lead follows the console once it is attached, even if the first Lead went out before.
        WaitFor(() => host.PeerTitle is not null && join.PeerTitle is not null && join.PeerMaxLead == FakePort.PerFrame / 2, host, join);

        Assert.Equal((0, 1), (parent.PlayerId, child.PlayerId)); // the host is the parent
        Assert.Equal(ConsoleFamily.GameBoyAdvance, host.PeerFamily);
        Assert.Equal(FakePort.PerFrame / 8, host.SliceCycles);
        Assert.Equal(FakePort.PerFrame / 2, host.MaxLead);
        Assert.Equal(FakePort.PerFrame / 2, join.PeerMaxLead);
        Assert.Equal(FakePort.PerSecond, host.IdleCycles);

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (parent.Received is null || child.Received is null)
        {
            Assert.True(DateTime.UtcNow < deadline, "the words never arrived");
            LinkStepping.RunNetworkFrame(host, parent, 5, out _);
            LinkStepping.RunNetworkFrame(join, child, 5, out _);
        }

        Assert.Equal(new LinkWord(childWord, bits), parent.Received);
        Assert.Equal(new LinkWord(parentWord, bits), child.Received);
        Assert.Equal(1, parent.Completed);
    }

    [Fact]
    public void A_Side_With_No_Console_Answers_All_Ones()
    {
        var (host, join) = StreamLinks(ConsoleFamily.GameBoyAdvance, ConsoleFamily.GameBoyAdvance);
        using var owned1 = host;
        using var owned2 = join;
        var parent = new FakePort(new LinkWord(0x0BAD, 16), startAt: 10);
        host.Attach(parent);
        WaitFor(() => host.PeerTitle is not null && join.PeerTitle is not null, host, join);

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (parent.Received is null)
        {
            Assert.True(DateTime.UtcNow < deadline, "no answer");
            host.Run(parent, FakePort.PerFrame, 5);
            join.Poll();
        }
        Assert.Equal(LinkWord.Idle(16), parent.Received);
    }

    [Fact]
    public void Games_Of_Two_Families_Are_Refused_At_The_Handshake()
    {
        var (gameBoy, advance) = StreamLinks(ConsoleFamily.GameBoy, ConsoleFamily.GameBoyAdvance);
        using var owned1 = gameBoy;
        using var owned2 = advance;
        WaitFor(() => gameBoy.State == LinkState.Closed && advance.State == LinkState.Closed, gameBoy, advance);
        Assert.Contains("playing a Game Boy Advance game", gameBoy.Error);
        Assert.Contains("playing a Game Boy game", advance.Error);
        Assert.Contains("same console", advance.Error);
    }

    [Fact]
    public void A_Console_Of_The_Other_Family_Is_Not_Plugged_In()
    {
        var (host, join) = StreamLinks(null, ConsoleFamily.GameBoyAdvance);
        using var owned1 = host;
        using var owned2 = join;
        WaitFor(() => host.PeerFamily is not null, host, join);
        Assert.Equal(LinkState.Connected, host.State); // no game yet: it links with either family

        GameBoy gb = LinkTests.Create([0x18, 0xFE]);
        host.Attach(gb);
        Assert.Equal(LinkState.Closed, host.State);
        Assert.Contains("Game Boy Advance", host.Error);
        Assert.Null(gb.Serial.Link);
    }

    [Fact]
    public void Attaching_A_Game_Announces_Its_Family_Again_So_Two_Families_Never_Link()
    {
        // Both sides connect with no game, so the first Hellos say nothing about the family.
        var (host, join) = StreamLinks(null, null);
        using var owned1 = host;
        using var owned2 = join;
        WaitFor(() => host.PeerTitle is not null && join.PeerTitle is not null, host, join);
        Assert.Null(host.PeerFamily);

        join.Attach(new FakeAdvance()); // a Hello goes out again, with the family
        WaitFor(() => host.PeerFamily == ConsoleFamily.GameBoyAdvance, host, join);
        Assert.Equal(LinkState.Connected, join.State);
        Assert.Equal("JOIN", host.PeerTitle);

        host.Attach(LinkTests.Create([0x18, 0xFE])); // a Game Boy game: both sides refuse it
        WaitFor(() => host.State == LinkState.Closed && join.State == LinkState.Closed, host, join);
        Assert.Contains("playing a Game Boy Advance game", host.Error);
        Assert.Contains("playing a Game Boy game", join.Error);
    }

    [Fact]
    public void A_Protocol_5_Peer_Is_Refused()
    {
        var (a, b) = DuplexStream.CreatePair();
        using var link = NetworkLink.Connect(_ => Task.FromResult<Stream>(a), "NEW", null, isHost: true, "test");
        // A version 5 Hello: [1][u16 5][u8 title length][title][20-byte hash], no family byte.
        byte[] title = Encoding.UTF8.GetBytes("OLD");
        var hello = new byte[4 + title.Length + NetworkLink.RomHashSize];
        hello[0] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(hello.AsSpan(1), 5);
        hello[3] = (byte)title.Length;
        title.CopyTo(hello, 4);
        b.Write(hello);

        WaitFor(() => link.State == LinkState.Closed, link);
        Assert.Contains($"link protocol 5, need {NetworkLink.ProtocolVersion}", link.Error);
        Assert.Null(link.PeerTitle);
    }
}
