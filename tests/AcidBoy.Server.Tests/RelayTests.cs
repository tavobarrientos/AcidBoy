using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GB.Cartridges;
using AcidBoy.GB.Hardware;
using AcidBoy.GBA;
using AcidBoy.Client.Link;
using AcidBoy.Online;
using Microsoft.AspNetCore.SignalR.Client;

namespace AcidBoy.Server.Tests;

[Collection(ServerCollection.Name)]
public class RelayTests(ServerFixture server)
{
    /// <summary>Two players in one channel; the first challenges, the second accepts.</summary>
    private async Task<(TestPlayer Host, TestPlayer Guest, MatchReadyDto HostReady, MatchReadyDto GuestReady)> MatchAsync()
    {
        var host = await server.SignInAsync("host");
        var guest = await server.SignInAsync("guest");
        await host.ConnectAsync();
        await guest.ConnectAsync();
        await host.Hub!.InvokeAsync(LobbyServer.SetGame, new GameInfo("POKEMON RED", null));
        await host.Hub.InvokeAsync<LobbyDto>(LobbyServer.JoinChannel, "pokemon-gen1");
        await guest.Hub!.InvokeAsync<LobbyDto>(LobbyServer.JoinChannel, "pokemon-gen1");

        var id = await host.Hub.InvokeAsync<Guid>(LobbyServer.Challenge, guest.Id);
        await guest.NextAsync<ChallengeDto>(LobbyClient.ChallengeReceived);
        await guest.Hub.InvokeAsync(LobbyServer.RespondToChallenge, id, true);
        var hostReady = await host.NextAsync<MatchReadyDto>(LobbyClient.MatchReady);
        var guestReady = await guest.NextAsync<MatchReadyDto>(LobbyClient.MatchReady);
        return (host, guest, hostReady, guestReady);
    }

    private NetworkLink Link(MatchReadyDto ready, string title) =>
        NetworkLink.Connect(async ct =>
        {
            var socket = await server.ConnectRelayAsync(ready.MatchId, ready.RelayTicket, ct);
            return WebSocketStream.Create(socket, WebSocketMessageType.Binary, TimeSpan.FromSeconds(2));
        }, title, null, ready.IsHost, "relay");

    private static void WaitFor(Func<bool> condition, NetworkLink a, NetworkLink b)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > 10_000) throw new TimeoutException("link did not reach the expected state");
            a.Poll();
            b.Poll();
            Thread.Sleep(5);
        }
    }

    private static GameBoy Console(byte[] program)
    {
        var rom = new byte[0x8000];
        program.CopyTo(rom, 0x100);
        rom[0x147] = 0x00;
        return new GameBoy(Cartridge.Load(rom), new GameBoyOptions { Model = HardwareModel.Dmg });
    }

    private static async Task<MatchSummaryDto> WaitForEndAsync(TestPlayer player, Guid matchId)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var history = await player.Http.GetFromJsonAsync<List<MatchSummaryDto>>("/me/matches");
            var match = history!.Single(m => m.MatchId == matchId);
            if (match.EndedAt is not null) return match;
            if (clock.ElapsedMilliseconds > 10_000) throw new TimeoutException("the match did not end");
            await Task.Delay(50);
        }
    }

    [DockerFact]
    public async Task Two_Emulators_Link_Through_The_Relay_And_The_Match_Is_Recorded()
    {
        var (host, guest, hostReady, guestReady) = await MatchAsync();
        await using var _ = host;
        await using var __ = guest;
        Assert.True(hostReady.IsHost);
        Assert.False(guestReady.IsHost);
        Assert.Equal(hostReady.MatchId, guestReady.MatchId);
        Assert.Equal(guest.Id, hostReady.Opponent.Id);
        var linked = await host.NextAsync<MemberDto>(LobbyClient.MemberUpdated, m => m.AccountId == host.Id && m.Status == PresenceStatus.InMatch);
        Assert.Equal(PresenceStatus.InMatch, linked.Status);

        var hostLink = Link(hostReady, "POKEMON RED");
        var guestLink = Link(guestReady, "POKEMON BLUE");
        WaitFor(() => hostLink.PeerTitle is not null && guestLink.PeerTitle is not null, hostLink, guestLink);
        Assert.Equal("POKEMON BLUE", hostLink.PeerTitle);

        // LD A,data ; LDH (SB),A ; LD A,control ; LDH (SC),A ; JR -2
        var slave = Console([0x3E, 0x99, 0xE0, 0x01, 0x3E, 0x80, 0xE0, 0x02, 0x18, 0xFE]);
        var master = Console([0x3E, 0x42, 0xE0, 0x01, 0x3E, 0x81, 0xE0, 0x02, 0x18, 0xFE]);
        hostLink.Attach(slave);
        guestLink.Attach(master);
        for (int i = 0; i < 30; i++)
        {
            hostLink.Run(slave, 70224 / 2, 20);
            guestLink.Run(master, 70224 / 2, 20);
        }
        Assert.Equal(0x99, master.Serial.Read(0xFF01));
        Assert.Equal(0x42, slave.Serial.Read(0xFF01));

        bool closed = false;
        hostLink.Closed += _ => closed = true;
        guestLink.Dispose();
        WaitFor(() => closed, hostLink, guestLink);
        Assert.Null(hostLink.Error);
        hostLink.Dispose();

        var match = await WaitForEndAsync(host, hostReady.MatchId);
        Assert.Equal(MatchEndReason.Clean, match.EndReason);
        Assert.Equal("POKEMON RED", match.GameTitle);
        Assert.Equal(guest.Id, match.Opponent.Id);
        await host.NextAsync<MemberDto>(LobbyClient.MemberUpdated, m => m.AccountId == host.Id && m.Status == PresenceStatus.Online);
    }

    /// <summary>
    /// A GBA ROM (header without the logo, as the client tests build them) whose program copies the keys to IWRAM and
    /// counts, so the players' buttons change both consoles' states.
    /// </summary>
    private static byte[] GbaRom()
    {
        var rom = new byte[0x400];
        BinaryPrimitives.WriteUInt32LittleEndian(rom, 0xEA00002E); // b 0x080000C0
        "RELAYTEST"u8.CopyTo(rom.AsSpan(0xA0));
        "ATSE01"u8.CopyTo(rom.AsSpan(0xAC));
        rom[0xB2] = 0x96;
        int sum = 0;
        for (int i = 0xA0; i < 0xBD; i++) sum += rom[i];
        rom[0xBD] = (byte)(-sum - 0x19);
        uint[] program =
        [
            0xE3A00301, // mov r0, #0x04000000
            0xE2800F4C, // add r0, r0, #0x130 (KEYINPUT)
            0xE3A03403, // mov r3, #0x03000000
            0xE1D020B0, // loop: ldrh r2, [r0]
            0xE1C320B0, // strh r2, [r3]
            0xE2844001, // add r4, r4, #1
            0xE5834004, // str r4, [r3, #4]
            0xEAFFFFFA, // b loop
        ];
        for (int i = 0; i < program.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(0xC0 + i * 4), program[i]);
        return rom;
    }

    private static GameBoyAdvance Gba(byte[] rom) => new(GbaCartridge.Load(rom), new EmulatorOptions());

    [DockerFact]
    public async Task Two_GBA_Games_Run_A_Fast_Link_Through_The_Relay()
    {
        var (host, guest, hostReady, guestReady) = await MatchAsync();
        await using var _ = host;
        await using var __ = guest;
        byte[] rom = GbaRom(), hash = SHA1.HashData(rom);
        NetworkLink Mirrored(MatchReadyDto ready)
        {
            var link = NetworkLink.Connect(async ct =>
            {
                var socket = await server.ConnectRelayAsync(ready.MatchId, ready.RelayTicket, ct);
                return WebSocketStream.Create(socket, WebSocketMessageType.Binary, TimeSpan.FromSeconds(2));
            }, "RELAYTEST", hash, ready.IsHost, "relay", ConsoleFamily.GameBoyAdvance);
            link.RequireMirroring = true; // as both apps set it on online links
            link.AllowMirroring = false;  // "Classic only" doesn't apply here
            link.MirrorPartnerFactory = () => Gba(rom);
            return link;
        }

        using var hostLink = Mirrored(hostReady);
        using var guestLink = Mirrored(guestReady);
        GameBoyAdvance parent = Gba(rom), child = Gba(rom);
        hostLink.Attach(parent);
        guestLink.Attach(child);

        // Each side on its own thread, as two apps would, until both ran 150 frames: hashes compared after 60 and 120.
        const int Frames = 150;
        var clock = Stopwatch.StartNew();
        var ran = new int[2];
        var sides = new[] { hostLink, guestLink };
        Parallel.For(0, 2, i =>
        {
            var link = sides[i];
            while ((Volatile.Read(ref ran[0]) < Frames || Volatile.Read(ref ran[1]) < Frames) && clock.ElapsedMilliseconds < 30_000
                   && link.State == LinkState.Connected)
            {
                if (ran[i] == Frames || link.Mode != LinkMode.Mirrored)
                {
                    link.Poll(); // still answers its partner
                    Thread.Sleep(1);
                    continue;
                }
                int buttons = ran[i] % (7 + i) == 0 ? 1 << (int)Button.A + i : 0;
                if (link.RunMirroredFrame(buttons, out bool complete) && complete) Interlocked.Increment(ref ran[i]);
            }
        });

        Assert.True(ran[0] == Frames && ran[1] == Frames,
            $"ran {ran[0]}/{ran[1]}: host {hostLink.State} {hostLink.Error}, guest {guestLink.State} {guestLink.Error}");
        WaitFor(() => true, hostLink, guestLink);
        Assert.Equal((LinkState.Connected, null), (hostLink.State, hostLink.Error));
        Assert.Equal((LinkState.Connected, null), (guestLink.State, guestLink.Error));
        Assert.InRange(hostLink.InputDelay, 1, 12);
        Assert.Equal(StateHash.Of(parent), StateHash.Of((ISaveStates)guestLink.MirrorPartner!));
        Assert.Equal(StateHash.Of(child), StateHash.Of((ISaveStates)hostLink.MirrorPartner!));
    }

    [DockerFact]
    public async Task A_Dropped_Connection_Ends_The_Match_As_A_Disconnect()
    {
        var (host, guest, hostReady, guestReady) = await MatchAsync();
        await using var _ = host;
        await using var __ = guest;

        var hostSocket = await server.ConnectRelayAsync(hostReady.MatchId, hostReady.RelayTicket);
        var guestSocket = await server.ConnectRelayAsync(guestReady.MatchId, guestReady.RelayTicket);
        await hostSocket.SendAsync(new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0 }, WebSocketMessageType.Binary, true, CancellationToken.None);
        var buffer = new byte[16];
        var received = await guestSocket.ReceiveAsync(buffer, CancellationToken.None);
        Assert.Equal(9, received.Count);

        hostSocket.Abort(); // no goodbye
        var match = await WaitForEndAsync(guest, hostReady.MatchId);
        Assert.Equal(MatchEndReason.Disconnect, match.EndReason);
        Assert.True(match.EndedAt >= match.StartedAt);
    }

    [DockerFact]
    public async Task Tickets_Are_Single_Use_And_Bound_To_Their_Match()
    {
        var (host, guest, hostReady, guestReady) = await MatchAsync();
        await using var _ = host;
        await using var __ = guest;

        await Assert.ThrowsAnyAsync<Exception>(() => server.ConnectRelayAsync(Guid.NewGuid(), hostReady.RelayTicket));
        using var socket = await server.ConnectRelayAsync(hostReady.MatchId, hostReady.RelayTicket);
        await Assert.ThrowsAnyAsync<Exception>(() => server.ConnectRelayAsync(hostReady.MatchId, hostReady.RelayTicket));
    }

    [DockerFact]
    public async Task A_Partner_That_Never_Connects_Ends_The_Match()
    {
        var (host, guest, hostReady, _) = await MatchAsync();
        await using var h = host;
        await using var g = guest;

        using var socket = await server.ConnectRelayAsync(hostReady.MatchId, hostReady.RelayTicket);
        var result = await socket.ReceiveAsync(new byte[16], CancellationToken.None); // closed after WaitForPartner (3 s)
        Assert.Equal(WebSocketMessageType.Close, result.MessageType);
        var match = await WaitForEndAsync(host, hostReady.MatchId);
        Assert.Equal(MatchEndReason.NeverConnected, match.EndReason);
    }

    [DockerFact]
    public async Task Results_Are_Verified_When_Both_Players_Agree()
    {
        var (host, guest, hostReady, _) = await MatchAsync();
        await using var h = host;
        await using var g = guest;
        string url = $"/matches/{hostReady.MatchId}/results";
        const string trade = """{"host":{"species":25,"level":5},"guest":{"species":7,"level":8}}""";

        (await host.Http.PostAsJsonAsync(url, new ReportResultRequest(0, ResultKind.Trade, trade))).EnsureSuccessStatusCode();
        (await guest.Http.PostAsJsonAsync(url, new ReportResultRequest(0, ResultKind.Trade, trade))).EnsureSuccessStatusCode();
        (await host.Http.PostAsJsonAsync(url, new ReportResultRequest(1, ResultKind.Battle, """{"winner":"host"}"""))).EnsureSuccessStatusCode();
        (await guest.Http.PostAsJsonAsync(url, new ReportResultRequest(1, ResultKind.Battle, """{"winner":"guest"}"""))).EnsureSuccessStatusCode();
        Assert.False((await host.Http.PostAsJsonAsync(url, new ReportResultRequest(1, ResultKind.Battle, "{}"))).IsSuccessStatusCode); // already reported
        Assert.False((await host.Http.PostAsJsonAsync(url, new ReportResultRequest(2, ResultKind.Battle, "[1]"))).IsSuccessStatusCode); // not an object

        await using var stranger = await server.SignInAsync("stranger");
        Assert.False((await stranger.Http.PostAsJsonAsync(url, new ReportResultRequest(3, ResultKind.Trade, "{}"))).IsSuccessStatusCode);

        var history = await host.Http.GetFromJsonAsync<List<MatchSummaryDto>>("/me/matches");
        var results = history!.Single(m => m.MatchId == hostReady.MatchId).Results;
        Assert.True(results[0].Verified);
        Assert.Equal(ResultKind.Trade, results[0].Kind);
        Assert.False(results[1].Verified);
    }
}
