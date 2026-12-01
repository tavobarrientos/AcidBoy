using System.Security.Cryptography;
using AcidBoy.Online;
using Microsoft.AspNetCore.SignalR;

namespace AcidBoy.Server.Lobby;

/// <summary>
/// Who is online, which lobby (public channel or private room) each player is in, recent chat and
/// open challenges. Everything here is in memory and lost on restart; only accounts, friendships and
/// matches are stored in the database. One lock guards all of it: operations are tiny, and the hub
/// sends messages only after releasing it.
/// </summary>
public sealed class LobbyState(IHubContext<LobbyHub> hub, TimeProvider time, ILogger<LobbyState> log)
{
    private const string InviteAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no 0/O, 1/I
    private const int ChatBurst = 5;
    private static readonly TimeSpan ChatWindow = TimeSpan.FromSeconds(5);

    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, OnlineUser> _users = [];
    private readonly Dictionary<string, LobbyRoom> _lobbies = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, PendingChallenge> _challenges = [];

    public sealed class OnlineUser(AccountDto account)
    {
        public AccountDto Account { get; set; } = account;
        public HashSet<string> Connections { get; } = [];
        public GameInfo? Game { get; set; }
        public string? Lobby { get; set; }
        public Guid? MatchId { get; set; }
        public Queue<DateTimeOffset> RecentChat { get; } = new();
        public PresenceStatus Status => MatchId is null ? PresenceStatus.Online : PresenceStatus.InMatch;
        public MemberDto ToMember() => new(Account.Id, Account.DisplayName, Game, Status);
    }

    private sealed class LobbyRoom(string target, string name)
    {
        public string Target { get; } = target;
        public string Name { get; } = name;
        public string? InviteCode { get; init; }
        public Guid? OwnerId { get; set; }
        public byte[]? PasswordSalt { get; init; }
        public byte[]? PasswordHash { get; init; }
        public HashSet<Guid> Members { get; } = [];
        public Queue<ChatMessageDto> Chat { get; } = new();
        public bool IsRoom => InviteCode is not null;
    }

    private sealed record PendingChallenge(Guid Id, AccountDto From, AccountDto To, string? Lobby, CancellationTokenSource Timeout);

    public static string ChannelTarget(string id) => "channel:" + id;
    public static string RoomTarget(string code) => "room:" + code;

    // ------------------------------------------------------------------ connections

    /// <summary>Registers a hub connection; returns true if the player just came online.</summary>
    public bool Connect(AccountDto account, string connectionId)
    {
        lock (_lock)
        {
            if (!_users.TryGetValue(account.Id, out var user))
                _users[account.Id] = user = new OnlineUser(account);
            user.Account = account;
            user.Connections.Add(connectionId);
            return user.Connections.Count == 1;
        }
    }

    /// <summary>Removes a hub connection; when it was the player's last one they leave their lobby and go offline.</summary>
    public async Task<bool> DisconnectAsync(Guid accountId, string connectionId)
    {
        List<PendingChallenge> dropped = [];
        lock (_lock)
        {
            if (!_users.TryGetValue(accountId, out var user)) return false;
            user.Connections.Remove(connectionId);
            if (user.Connections.Count > 0) return false;
            _users.Remove(accountId);
            foreach (var challenge in _challenges.Values)
                if (challenge.From.Id == accountId || challenge.To.Id == accountId)
                    dropped.Add(challenge);
            foreach (var challenge in dropped) _challenges.Remove(challenge.Id);
        }
        await LeaveLobbyAsync(accountId, alreadyOffline: true);
        foreach (var challenge in dropped)
        {
            challenge.Timeout.Cancel();
            await CloseChallengeAsync(challenge, "The other player went offline");
        }
        return true;
    }

    public OnlineUser? Find(Guid accountId)
    {
        lock (_lock) return _users.GetValueOrDefault(accountId);
    }

    public PresenceDto Presence(Guid accountId)
    {
        lock (_lock)
            return _users.TryGetValue(accountId, out var user)
                ? new PresenceDto(accountId, user.Status, user.Game)
                : new PresenceDto(accountId, PresenceStatus.Offline, null);
    }

    public async Task SetGameAsync(Guid accountId, GameInfo? game)
    {
        if (game is not null)
            game = new GameInfo(Clean(game.Title, 64), game.Sha1 is { Length: 40 } sha && sha.All(Uri.IsHexDigit) ? sha.ToLowerInvariant() : null);
        MemberDto member;
        string? lobby;
        lock (_lock)
        {
            if (!_users.TryGetValue(accountId, out var user)) return;
            user.Game = game;
            member = user.ToMember();
            lobby = user.Lobby;
        }
        if (lobby is not null) await hub.Clients.Group(lobby).SendAsync(LobbyClient.MemberUpdated, member);
    }

    // ------------------------------------------------------------------ lobbies

    public int MemberCount(string target)
    {
        lock (_lock) return _lobbies.TryGetValue(target, out var lobby) ? lobby.Members.Count : 0;
    }

    public Task<LobbyDto> JoinChannelAsync(Guid accountId, string channelId, string channelName) =>
        JoinAsync(accountId, ChannelTarget(channelId), () => new LobbyRoom(ChannelTarget(channelId), channelName), password: null);

    public async Task<LobbyDto> CreateRoomAsync(Guid accountId, string? password)
    {
        string code;
        string ownerName;
        lock (_lock)
        {
            do code = RandomNumberGenerator.GetString(InviteAlphabet, LobbyLimits.InviteCodeLength);
            while (_lobbies.ContainsKey(RoomTarget(code)));
            ownerName = _users.TryGetValue(accountId, out var owner) ? owner.Account.DisplayName : "Player";
        }
        byte[]? salt = null, hash = null;
        if (!string.IsNullOrEmpty(password))
        {
            salt = RandomNumberGenerator.GetBytes(16);
            hash = HashPassword(password, salt);
        }
        return await JoinAsync(accountId, RoomTarget(code), () => new LobbyRoom(RoomTarget(code), $"{ownerName}'s room")
        {
            InviteCode = code,
            OwnerId = accountId,
            PasswordSalt = salt,
            PasswordHash = hash,
        }, password);
    }

    public Task<LobbyDto> JoinRoomAsync(Guid accountId, string inviteCode, string? password)
    {
        string code = inviteCode.Trim().ToUpperInvariant();
        return JoinAsync(accountId, RoomTarget(code), create: null, password);
    }

    private async Task<LobbyDto> JoinAsync(Guid accountId, string target, Func<LobbyRoom>? create, string? password)
    {
        await LeaveLobbyAsync(accountId);
        LobbyDto dto;
        MemberDto member;
        string[] connections;
        lock (_lock)
        {
            if (!_users.TryGetValue(accountId, out var user)) throw new HubException("You are not connected.");
            if (!_lobbies.TryGetValue(target, out var lobby))
            {
                if (create is null) throw new HubException("No room has that invite code.");
                _lobbies[target] = lobby = create();
            }
            if (lobby.IsRoom)
            {
                if (lobby.Members.Count >= LobbyLimits.MaxRoomMembers) throw new HubException("That room is full.");
                if (lobby.PasswordHash is not null
                    && (password is null || !CryptographicOperations.FixedTimeEquals(HashPassword(password, lobby.PasswordSalt!), lobby.PasswordHash)))
                    throw new HubException("Wrong room password.");
            }
            lobby.Members.Add(accountId);
            user.Lobby = target;
            member = user.ToMember();
            connections = [.. user.Connections];
            dto = ToDto(lobby);
        }
        foreach (string connection in connections)
            await hub.Groups.AddToGroupAsync(connection, target);
        await hub.Clients.GroupExcept(target, connections).SendAsync(LobbyClient.MemberJoined, member);
        return dto;
    }

    public async Task LeaveLobbyAsync(Guid accountId, bool alreadyOffline = false)
    {
        string? target;
        string[] connections = [];
        lock (_lock)
        {
            var user = _users.GetValueOrDefault(accountId);
            target = user?.Lobby;
            if (user is not null)
            {
                user.Lobby = null;
                connections = [.. user.Connections];
            }
            if (alreadyOffline)
                target = _lobbies.Values.FirstOrDefault(l => l.Members.Contains(accountId))?.Target;
            if (target is null || !_lobbies.TryGetValue(target, out var lobby)) return;
            lobby.Members.Remove(accountId);
            if (lobby.Members.Count == 0) _lobbies.Remove(target); // empty rooms disappear; channels are recreated on demand
            else if (lobby.OwnerId == accountId) lobby.OwnerId = lobby.Members.First();
        }
        foreach (string connection in connections)
            await hub.Groups.RemoveFromGroupAsync(connection, target);
        await hub.Clients.Group(target).SendAsync(LobbyClient.MemberLeft, accountId);
    }

    public async Task ChatAsync(Guid accountId, string text)
    {
        text = Clean(text, LobbyLimits.MaxChatLength);
        if (text.Length == 0) return;
        ChatMessageDto message;
        lock (_lock)
        {
            if (!_users.TryGetValue(accountId, out var user) || user.Lobby is not { } target || !_lobbies.TryGetValue(target, out var lobby))
                throw new HubException("Join a channel or room first.");
            var now = time.GetUtcNow();
            while (user.RecentChat.TryPeek(out var at) && now - at > ChatWindow) user.RecentChat.Dequeue();
            if (user.RecentChat.Count >= ChatBurst) throw new HubException("You are sending messages too fast.");
            user.RecentChat.Enqueue(now);

            message = new ChatMessageDto(target, accountId, user.Account.DisplayName, text, now);
            lobby.Chat.Enqueue(message);
            while (lobby.Chat.Count > LobbyLimits.RecentChatCount) lobby.Chat.Dequeue();
        }
        await hub.Clients.Group(message.Target).SendAsync(LobbyClient.Chat, message);
    }

    /// <summary>The invite code of the private room the player is in, or null.</summary>
    public (string Code, string Name)? CurrentRoom(Guid accountId)
    {
        lock (_lock)
            return _users.TryGetValue(accountId, out var user) && user.Lobby is { } target
                   && _lobbies.TryGetValue(target, out var lobby) && lobby.InviteCode is { } code
                ? (code, lobby.Name) : null;
    }

    private LobbyDto ToDto(LobbyRoom lobby) => new(lobby.Target, lobby.Name, lobby.InviteCode, lobby.OwnerId, lobby.PasswordHash is not null,
        lobby.Members.Select(id => _users.TryGetValue(id, out var u) ? u.ToMember() : null).OfType<MemberDto>().ToList(),
        [.. lobby.Chat]);

    private static byte[] HashPassword(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, 20_000, HashAlgorithmName.SHA256, 32);

    private static string Clean(string text, int max)
    {
        var clean = new string(text.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length > max ? clean[..max] : clean;
    }

    // ------------------------------------------------------------------ challenges

    /// <summary>Creates a challenge; <paramref name="areFriends"/> lets friends challenge each other from anywhere.</summary>
    public async Task<Guid> ChallengeAsync(Guid fromId, Guid toId, bool areFriends)
    {
        if (fromId == toId) throw new HubException("You cannot challenge yourself.");
        PendingChallenge challenge;
        lock (_lock)
        {
            if (!_users.TryGetValue(fromId, out var from)) throw new HubException("You are not connected.");
            if (!_users.TryGetValue(toId, out var to)) throw new HubException("That player is offline.");
            if (!areFriends && (from.Lobby is null || from.Lobby != to.Lobby)) throw new HubException("That player is not in your channel or room.");
            if (from.MatchId is not null) throw new HubException("You are already linked with someone.");
            if (to.MatchId is not null) throw new HubException("That player is already linked with someone.");
            if (_challenges.Values.Any(c => (c.From.Id == fromId && c.To.Id == toId) || (c.From.Id == toId && c.To.Id == fromId)))
                throw new HubException("There is already a challenge between you two.");

            challenge = new PendingChallenge(Guid.NewGuid(), from.Account, to.Account, from.Lobby, new CancellationTokenSource());
            _challenges[challenge.Id] = challenge;
        }
        await hub.Clients.User(toId.ToString()).SendAsync(LobbyClient.ChallengeReceived,
            new ChallengeDto(challenge.Id, challenge.From, challenge.To, Find(fromId)?.Game));
        _ = ExpireAsync(challenge);
        return challenge.Id;
    }

    private async Task ExpireAsync(PendingChallenge challenge)
    {
        try
        {
            await Task.Delay(LobbyLimits.ChallengeTimeout, time, challenge.Timeout.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (Take(challenge.Id, _ => true) is not null)
            await CloseChallengeAsync(challenge, "The challenge expired");
    }

    public async Task CancelChallengeAsync(Guid accountId, Guid challengeId)
    {
        if (Take(challengeId, c => c.From.Id == accountId) is { } challenge)
            await CloseChallengeAsync(challenge, $"{challenge.From.DisplayName} canceled the challenge");
    }

    /// <summary>
    /// Answers a challenge. On accept, <paramref name="createMatch"/> stores the match and returns the
    /// tickets; both players are then marked as linked and told where to connect.
    /// </summary>
    public async Task RespondAsync(Guid accountId, Guid challengeId, bool accept,
        Func<AccountDto, GameInfo?, AccountDto, GameInfo?, string?, Task<(Guid MatchId, string HostTicket, string GuestTicket)>> createMatch)
    {
        var challenge = Take(challengeId, c => c.To.Id == accountId) ?? throw new HubException("That challenge is no longer open.");
        if (!accept)
        {
            await CloseChallengeAsync(challenge, $"{challenge.To.DisplayName} declined");
            return;
        }

        GameInfo? hostGame, guestGame;
        lock (_lock)
        {
            if (!_users.TryGetValue(challenge.From.Id, out var host) || !_users.TryGetValue(challenge.To.Id, out var guest))
                throw new HubException("The other player went offline.");
            if (host.MatchId is not null || guest.MatchId is not null)
                throw new HubException("One of you is already linked with someone.");
            host.MatchId = guest.MatchId = Guid.Empty; // reserved while the match is created
            hostGame = host.Game;
            guestGame = guest.Game;
        }

        (Guid MatchId, string HostTicket, string GuestTicket) match;
        try
        {
            match = await createMatch(challenge.From, hostGame, challenge.To, guestGame, challenge.Lobby);
        }
        catch
        {
            lock (_lock)
            {
                if (_users.TryGetValue(challenge.From.Id, out var h) && h.MatchId == Guid.Empty) h.MatchId = null;
                if (_users.TryGetValue(challenge.To.Id, out var g) && g.MatchId == Guid.Empty) g.MatchId = null;
            }
            throw;
        }

        lock (_lock)
        {
            if (_users.TryGetValue(challenge.From.Id, out var h)) h.MatchId = match.MatchId;
            if (_users.TryGetValue(challenge.To.Id, out var g)) g.MatchId = match.MatchId;
        }
        log.LogInformation("Match {Match}: {Host} hosts {Guest}", match.MatchId, challenge.From.DisplayName, challenge.To.DisplayName);
        await hub.Clients.User(challenge.From.Id.ToString()).SendAsync(LobbyClient.MatchReady,
            new MatchReadyDto(match.MatchId, match.HostTicket, IsHost: true, challenge.To));
        await hub.Clients.User(challenge.To.Id.ToString()).SendAsync(LobbyClient.MatchReady,
            new MatchReadyDto(match.MatchId, match.GuestTicket, IsHost: false, challenge.From));
        await BroadcastMemberAsync(challenge.From.Id);
        await BroadcastMemberAsync(challenge.To.Id);
    }

    /// <summary>Called by the relay when a match ends: both players are available again.</summary>
    public async Task MatchEndedAsync(Guid matchId)
    {
        List<Guid> players = [];
        lock (_lock)
        {
            foreach (var user in _users.Values)
                if (user.MatchId == matchId)
                {
                    user.MatchId = null;
                    players.Add(user.Account.Id);
                }
        }
        foreach (var id in players) await BroadcastMemberAsync(id);
    }

    public IReadOnlyList<Guid> PlayersIn(Guid matchId)
    {
        lock (_lock) return _users.Values.Where(u => u.MatchId == matchId).Select(u => u.Account.Id).ToList();
    }

    private async Task BroadcastMemberAsync(Guid accountId)
    {
        MemberDto member;
        string? lobby;
        lock (_lock)
        {
            if (!_users.TryGetValue(accountId, out var user)) return;
            member = user.ToMember();
            lobby = user.Lobby;
        }
        if (lobby is not null) await hub.Clients.Group(lobby).SendAsync(LobbyClient.MemberUpdated, member);
        PresenceChanged?.Invoke(accountId);
    }

    /// <summary>Raised when a player's presence (online/linked) may have changed, for friend notifications.</summary>
    public event Action<Guid>? PresenceChanged;

    private PendingChallenge? Take(Guid challengeId, Func<PendingChallenge, bool> allowed)
    {
        lock (_lock)
        {
            if (!_challenges.TryGetValue(challengeId, out var challenge) || !allowed(challenge)) return null;
            _challenges.Remove(challengeId);
            challenge.Timeout.Cancel();
            return challenge;
        }
    }

    private async Task CloseChallengeAsync(PendingChallenge challenge, string reason)
    {
        await hub.Clients.Users([challenge.From.Id.ToString(), challenge.To.Id.ToString()])
            .SendAsync(LobbyClient.ChallengeClosed, challenge.Id, reason);
    }
}
