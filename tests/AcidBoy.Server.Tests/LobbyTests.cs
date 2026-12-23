using System.Net.Http.Json;
using AcidBoy.Online;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace AcidBoy.Server.Tests;

[Collection(ServerCollection.Name)]
public class LobbyTests(ServerFixture server)
{
    [DockerFact]
    public async Task Players_In_A_Channel_See_Each_Other_And_Chat()
    {
        await using var red = await server.SignInAsync("red");
        await using var blue = await server.SignInAsync("blue");
        await red.ConnectAsync();
        await blue.ConnectAsync();

        var channels = await red.Hub!.InvokeAsync<List<ChannelDto>>(LobbyServer.ListChannels);
        Assert.Contains(channels, c => c.Id == "pokemon-gen1");

        await red.Hub.InvokeAsync(LobbyServer.SetGame, new GameInfo("POKEMON RED", new string('a', 40)));
        var redLobby = await red.Hub.InvokeAsync<LobbyDto>(LobbyServer.JoinChannel, "pokemon-gen1");
        Assert.Equal("channel:pokemon-gen1", redLobby.Target);
        Assert.Contains(redLobby.Members, m => m.AccountId == red.Id && m.Game!.Title == "POKEMON RED");
        // The join also comes as events, in order with the lobby's member events.
        Assert.Equal("channel:pokemon-gen1", await red.NextAsync<string>(LobbyClient.EnteringLobby, _ => true));
        var entered = await red.NextAsync<LobbyDto>(LobbyClient.LobbyEntered, _ => true);
        Assert.Equal(redLobby.Target, entered.Target);
        Assert.Equal(redLobby.Members.Select(m => m.AccountId), entered.Members.Select(m => m.AccountId));

        var blueLobby = await blue.Hub!.InvokeAsync<LobbyDto>(LobbyServer.JoinChannel, "pokemon-gen1");
        Assert.Contains(blueLobby.Members, m => m.AccountId == red.Id);
        await red.NextAsync<MemberDto>(LobbyClient.MemberJoined, m => m.AccountId == blue.Id);

        await blue.Hub.InvokeAsync(LobbyServer.SendChat, "  want to trade?\u0007 ");
        var chat = await red.NextAsync<ChatMessageDto>(LobbyClient.Chat, c => c.FromId == blue.Id);
        Assert.Equal("want to trade?", chat.Text);

        await blue.Hub.InvokeAsync(LobbyServer.LeaveLobby);
        Assert.Equal(blue.Id, await red.NextAsync<Guid>(LobbyClient.MemberLeft, id => id == blue.Id));
    }

    [DockerFact]
    public async Task Pokemon_Gen_3_Has_A_Channel_Between_Gen_2_And_Tetris()
    {
        await using var player = await server.SignInAsync("may");
        await player.ConnectAsync();

        string[] seeded = ["general", "pokemon-gen1", "pokemon-gen2", "pokemon-gen3", "tetris"];
        var channels = await player.Hub.InvokeAsync<List<ChannelDto>>(LobbyServer.ListChannels);
        Assert.Equal(seeded, channels.Select(c => c.Id).Where(seeded.Contains));
        var gen3 = Assert.Single(channels, c => c.Id == "pokemon-gen3");
        Assert.Equal("Pokémon Gen 3", gen3.Name);
        Assert.Equal("Emerald (English)", gen3.Description);

        var lobby = await player.Hub.InvokeAsync<LobbyDto>(LobbyServer.JoinChannel, "pokemon-gen3");
        Assert.Equal("channel:pokemon-gen3", lobby.Target);
        channels = await player.Hub.InvokeAsync<List<ChannelDto>>(LobbyServer.ListChannels);
        Assert.Equal(gen3.MemberCount + 1, Assert.Single(channels, c => c.Id == "pokemon-gen3").MemberCount);
    }

    [DockerFact]
    public async Task Chat_Is_Rate_Limited()
    {
        await using var player = await server.SignInAsync("spammer");
        await player.ConnectAsync();
        await player.Hub!.InvokeAsync<LobbyDto>(LobbyServer.JoinChannel, "general");
        for (int i = 0; i < 5; i++) await player.Hub.InvokeAsync(LobbyServer.SendChat, $"hi {i}");
        var error = await Assert.ThrowsAsync<HubException>(() => player.Hub.InvokeAsync(LobbyServer.SendChat, "hi again"));
        Assert.Contains("too fast", error.Message);
    }

    [DockerFact]
    public async Task Private_Rooms_Need_The_Code_And_Password()
    {
        await using var owner = await server.SignInAsync("owner");
        await using var guest = await server.SignInAsync("guest");
        await owner.ConnectAsync();
        await guest.ConnectAsync();

        var room = await owner.Hub!.InvokeAsync<LobbyDto>(LobbyServer.CreateRoom, "secret");
        Assert.NotNull(room.InviteCode);
        Assert.True(room.HasPassword);
        Assert.Equal(owner.Id, room.OwnerId);

        await Assert.ThrowsAsync<HubException>(() => guest.Hub!.InvokeAsync<LobbyDto>(LobbyServer.JoinRoom, room.InviteCode, "wrong"));
        await Assert.ThrowsAsync<HubException>(() => guest.Hub!.InvokeAsync<LobbyDto>(LobbyServer.JoinRoom, "ZZZZZZ", "secret"));
        var joined = await guest.Hub!.InvokeAsync<LobbyDto>(LobbyServer.JoinRoom, room.InviteCode!.ToLowerInvariant(), "secret");
        Assert.Equal(room.Target, joined.Target);
        Assert.Equal(2, joined.Members.Count);
    }

    [DockerFact]
    public async Task Challenges_Can_Be_Declined_And_Only_Reach_Players_In_The_Same_Lobby()
    {
        await using var a = await server.SignInAsync("a");
        await using var b = await server.SignInAsync("b");
        await a.ConnectAsync();
        await b.ConnectAsync();

        await a.Hub!.InvokeAsync<LobbyDto>(LobbyServer.JoinChannel, "general");
        await Assert.ThrowsAsync<HubException>(() => a.Hub.InvokeAsync<Guid>(LobbyServer.Challenge, b.Id)); // b is elsewhere

        await b.Hub!.InvokeAsync<LobbyDto>(LobbyServer.JoinChannel, "general");
        var id = await a.Hub.InvokeAsync<Guid>(LobbyServer.Challenge, b.Id);
        var challenge = await b.NextAsync<ChallengeDto>(LobbyClient.ChallengeReceived);
        Assert.Equal(id, challenge.ChallengeId);
        Assert.Equal(a.Id, challenge.From.Id);

        await b.Hub.InvokeAsync(LobbyServer.RespondToChallenge, id, false);
        var closed = await a.NextRawAsync(LobbyClient.ChallengeClosed);
        Assert.Equal(id, (Guid)closed[0]!);
    }

    [DockerFact]
    public async Task Friends_Can_Request_Accept_And_See_Presence()
    {
        await using var a = await server.SignInAsync("misty");
        await using var b = await server.SignInAsync("brock");
        await a.ConnectAsync();
        await b.ConnectAsync();

        var search = await a.Http.GetFromJsonAsync<List<AccountDto>>($"/accounts?name={Uri.EscapeDataString(b.Account.DisplayName)}");
        Assert.Contains(search!, s => s.Id == b.Id);

        Assert.Equal("\"Requested\"", await (await a.Http.PostAsync($"/me/friends/{b.Id}", null)).Content.ReadAsStringAsync());
        var request = await b.NextAsync<FriendDto>(LobbyClient.FriendUpdated);
        Assert.True(request.Incoming);
        Assert.Equal(FriendshipStatus.Pending, request.Status);

        Assert.Equal("\"Accepted\"", await (await b.Http.PostAsync($"/me/friends/{a.Id}", null)).Content.ReadAsStringAsync());
        var friends = await a.Http.GetFromJsonAsync<List<FriendDto>>("/me/friends");
        var friend = Assert.Single(friends!);
        Assert.Equal(FriendshipStatus.Accepted, friend.Status);
        Assert.Equal(PresenceStatus.Online, friend.Presence);

        await b.Hub!.StopAsync();
        var offline = await a.NextAsync<PresenceDto>(LobbyClient.PresenceChanged, p => p.AccountId == b.Id && p.Status == PresenceStatus.Offline);
        Assert.Equal(b.Id, offline.AccountId);

        // Friends can invite each other to a private room.
        await b.ConnectAsync();
        var room = await a.Hub!.InvokeAsync<LobbyDto>(LobbyServer.CreateRoom, (string?)null);
        await a.Hub.InvokeAsync(LobbyServer.InviteToRoom, b.Id);
        var invite = await b.NextAsync<RoomInviteDto>(LobbyClient.RoomInvite);
        Assert.Equal(room.InviteCode, invite.InviteCode);

        Assert.True((await a.Http.DeleteAsync($"/me/friends/{b.Id}")).IsSuccessStatusCode);
        Assert.Empty((await b.Http.GetFromJsonAsync<List<FriendDto>>("/me/friends"))!);
    }
}
