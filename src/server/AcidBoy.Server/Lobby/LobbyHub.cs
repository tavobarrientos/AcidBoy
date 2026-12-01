using AcidBoy.Online;
using AcidBoy.Server.Auth;
using AcidBoy.Server.Data;
using AcidBoy.Server.Matches;
using AcidBoy.Server.Relay;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;

namespace AcidBoy.Server.Lobby;

/// <summary>Real-time lobby: presence, channels, private rooms, chat and challenges. See <see cref="LobbyServer"/>.</summary>
[Authorize]
public sealed class LobbyHub(LobbyState lobby, AcidBoyDb db, FriendService friends, MatchService matches,
    RelayTickets tickets, LinkRelay relay, PresenceNotifier presence) : Hub
{
    private Guid Me => Context.User!.AccountId();

    public override async Task OnConnectedAsync()
    {
        var account = await db.Accounts.FindAsync([Me]) ?? throw new HubException("Unknown account.");
        if (account.IsBanned(DateTimeOffset.UtcNow))
        {
            Context.Abort(); // normally refused earlier, when the access token is validated
            return;
        }
        if (lobby.Connect(account.ToDto(), Context, account.MutedUntil, account.MuteReason))
            await presence.NotifyAsync(account.Id);
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (await lobby.DisconnectAsync(Me, Context.ConnectionId))
            await presence.NotifyAsync(Me);
    }

    [HubMethodName(LobbyServer.SetGame)]
    public Task SetGame(GameInfo? game) => lobby.SetGameAsync(Me, game);

    [HubMethodName(LobbyServer.ListChannels)]
    public async Task<IReadOnlyList<ChannelDto>> ListChannels()
    {
        var channels = await db.Channels.AsNoTracking().OrderBy(c => c.SortOrder).ToListAsync();
        return channels.Select(c => new ChannelDto(c.Id, c.Name, c.Description, lobby.MemberCount(LobbyState.ChannelTarget(c.Id)))).ToList();
    }

    [HubMethodName(LobbyServer.JoinChannel)]
    public async Task<LobbyDto> JoinChannel(string channelId)
    {
        var channel = await db.Channels.FindAsync(channelId) ?? throw new HubException("No such channel.");
        return await lobby.JoinChannelAsync(Me, channel.Id, channel.Name);
    }

    [HubMethodName(LobbyServer.CreateRoom)]
    public Task<LobbyDto> CreateRoom(string? password) => lobby.CreateRoomAsync(Me, password);

    [HubMethodName(LobbyServer.JoinRoom)]
    public Task<LobbyDto> JoinRoom(string inviteCode, string? password) => lobby.JoinRoomAsync(Me, inviteCode, password);

    [HubMethodName(LobbyServer.LeaveLobby)]
    public Task LeaveLobby() => lobby.LeaveLobbyAsync(Me);

    [HubMethodName(LobbyServer.SendChat)]
    public Task SendChat(string text) => lobby.ChatAsync(Me, text);

    [HubMethodName(LobbyServer.Challenge)]
    public async Task<Guid> Challenge(Guid accountId) =>
        await lobby.ChallengeAsync(Me, accountId, await friends.AreFriendsAsync(Me, accountId));

    [HubMethodName(LobbyServer.CancelChallenge)]
    public Task CancelChallenge(Guid challengeId) => lobby.CancelChallengeAsync(Me, challengeId);

    [HubMethodName(LobbyServer.RespondToChallenge)]
    public Task RespondToChallenge(Guid challengeId, bool accept) =>
        lobby.RespondAsync(Me, challengeId, accept, async (host, hostGame, guest, guestGame, lobbyTarget) =>
        {
            var match = await matches.CreateAsync(host.Id, hostGame, guest.Id, guestGame, lobbyTarget);
            relay.Expect(match.Id);
            return (match.Id, tickets.Issue(match.Id, host.Id), tickets.Issue(match.Id, guest.Id));
        });

    [HubMethodName(LobbyServer.InviteToRoom)]
    public async Task InviteToRoom(Guid friendId)
    {
        var room = lobby.CurrentRoom(Me) ?? throw new HubException("You are not in a private room.");
        if (!await friends.AreFriendsAsync(Me, friendId)) throw new HubException("You can only invite friends.");
        if (lobby.Find(friendId) is null) throw new HubException("That friend is offline.");
        var me = lobby.Find(Me)!.Account;
        await Clients.User(friendId.ToString()).SendAsync(LobbyClient.RoomInvite, new RoomInviteDto(room.Code, room.Name, me));
    }
}

/// <summary>SignalR addresses users by the access token's subject (the account id).</summary>
public sealed class SubjectUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection) => connection.User?.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
}
