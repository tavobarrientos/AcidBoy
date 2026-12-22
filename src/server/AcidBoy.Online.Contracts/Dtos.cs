namespace AcidBoy.Online;

/// <summary>How a relayed link session ended.</summary>
public enum MatchEndReason
{
    /// <summary>A player left normally (the link said goodbye).</summary>
    Clean,
    /// <summary>A connection dropped without saying goodbye.</summary>
    Disconnect,
    /// <summary>Nothing was sent for too long.</summary>
    Timeout,
    /// <summary>The other player never connected to the relay.</summary>
    NeverConnected,
    /// <summary>The server stopped or failed.</summary>
    Error,
    /// <summary>A moderator ended it (e.g. a player was banned).</summary>
    Moderated,
}

public enum PresenceStatus { Offline, Online, InMatch }

public enum FriendshipStatus { Pending, Accepted }

/// <summary>What a game-specific result describes; the payload's JSON shape depends on it.</summary>
/// <summary>
/// What a game-specific result describes; the payload's JSON shape depends on it.
/// <list type="bullet">
/// <item><see cref="Trade"/>: <c>{"host":{species,level,otId,name?},"guest":{…}}</c> (what each side gave).</item>
/// <item><see cref="Battle"/>: one PvP game or round, <see cref="PvpPayload"/>.</item>
/// <item><see cref="Set"/>: the end of a best-of series (e.g. Tetris's first to 5), <see cref="PvpPayload"/>.</item>
/// </list>
/// </summary>
public enum ResultKind { Trade, Battle, Set }

/// <summary>How a match turned out for one player.</summary>
public enum MatchOutcome { Undecided, Won, Lost, Draw }

/// <summary>
/// Battle and Set payloads, from the host/guest point of view so both emulators report identical
/// JSON: <c>{"game":"tetris","round":3,"winner":"host|guest|draw","score":{"host":2,"guest":1},"details":{…}}</c>.
/// </summary>
public static class PvpPayload
{
    public const string Host = "host";
    public const string Guest = "guest";
    public const string Draw = "draw";
}

/// <summary>Games whose results AcidBoy can detect, by the stable key trackers report.</summary>
public static class GameKeys
{
    public const string Tetris = "tetris";
    public const string PokemonGen1 = "pokemon-gen1";
    public const string PokemonGen2 = "pokemon-gen2";
    public const string PokemonGen3 = "pokemon-gen3";
    public const string DrMario = "dr-mario";

    public static readonly IReadOnlyDictionary<string, string> Names = new Dictionary<string, string>
    {
        [Tetris] = "Tetris",
        [PokemonGen1] = "Pokémon Gen 1",
        [PokemonGen2] = "Pokémon Gen 2",
        [PokemonGen3] = "Pokémon Gen 3",
        [DrMario] = "Dr. Mario",
    };

    public static string NameOf(string? key) => key is not null && Names.TryGetValue(key, out var name) ? name : key ?? "";
}

/// <summary>OAuth providers the server may offer. Which ones are enabled is returned by <c>GET /auth/providers</c>.</summary>
public static class AuthProviders
{
    public const string GitHub = "github";
    public const string Discord = "discord";
    public const string Google = "google";
    /// <summary>Name-only login without a password, for development servers only.</summary>
    public const string Dev = "dev";
    /// <summary>Username and password accounts kept by the server (<c>/auth/password/*</c>).</summary>
    public const string Password = "password";
}

/// <summary><c>POST /auth/password/login</c> and <c>/auth/password/register</c>.</summary>
public sealed record PasswordSignInRequest(string UserName, string Password);

/// <summary><c>POST /auth/password/change</c>, signed in.</summary>
public sealed record PasswordChangeRequest(string CurrentPassword, string NewPassword);

public sealed record AccountDto(Guid Id, string DisplayName, string? AvatarUrl);

/// <summary>
/// Version of what the emulator and the server say to each other (REST, lobby hub, relay). A client
/// only connects to a server with the same version. Bump it when a change breaks either side.
/// </summary>
public static class OnlineProtocol
{
    public const int Version = 1;

    /// <summary>Anonymous <see cref="ServerInfoDto"/>: the first thing a client asks a server.</summary>
    public const string InfoPath = "/info";

    /// <summary>
    /// Where browser sign-in sends the mobile app its code: the app's own URL scheme. Desktops use a loopback
    /// <c>http://127.0.0.1:&lt;port&gt;/</c> address instead.
    /// </summary>
    public const string AppRedirectUri = "acidboy://auth/callback";
}

/// <summary>
/// <c>GET /info</c>: who this server is, so a client can tell that an address really is an AcidBoy
/// server, and a compatible one, before signing in.
/// </summary>
/// <param name="Name">Shown in the emulator's server list.</param>
/// <param name="Motd">Optional message of the day.</param>
/// <param name="ServerVersion">The server build, for display and bug reports.</param>
/// <param name="ProtocolVersion"><see cref="OnlineProtocol.Version"/> of the server.</param>
/// <param name="PasswordSignIn">Username and password accounts are enabled.</param>
/// <param name="PasswordRegistration">Anyone may create a password account (otherwise staff create them).</param>
public sealed record ServerInfoDto(string Name, string? Motd, string ServerVersion, int ProtocolVersion,
    bool PasswordSignIn, bool PasswordRegistration);

/// <summary>Exchanges the one-time code from the OAuth loopback redirect (PKCE).</summary>
public sealed record TokenRequest(string Code, string CodeVerifier);

public sealed record RefreshRequest(string RefreshToken);

public sealed record DevLoginRequest(string Name);

public sealed record TokenResponse(string AccessToken, DateTimeOffset AccessTokenExpires, string RefreshToken, AccountDto Account);

public sealed record ProviderDto(string Id, string Name);

/// <summary>The body of a refused request, with a message meant for the player (e.g. why an account is banned).</summary>
public sealed record ErrorResponse(string Error);

/// <summary>The game a player has loaded. <paramref name="Sha1"/> is lowercase hex, or null without a game.</summary>
public sealed record GameInfo(string Title, string? Sha1);

public sealed record ChannelDto(string Id, string Name, string Description, int MemberCount);

public sealed record MemberDto(Guid AccountId, string DisplayName, GameInfo? Game, PresenceStatus Status);

/// <summary>
/// A chat line. <paramref name="Target"/> is "channel:&lt;id&gt;" or "room:&lt;code&gt;".
/// </summary>
public sealed record ChatMessageDto(string Target, Guid FromId, string FromName, string Text, DateTimeOffset At);

/// <summary>The lobby a player is in: a public channel or a private room.</summary>
public sealed record LobbyDto(string Target, string Name, string? InviteCode, Guid? OwnerId, bool HasPassword,
    IReadOnlyList<MemberDto> Members, IReadOnlyList<ChatMessageDto> RecentChat);

public sealed record ChallengeDto(Guid ChallengeId, AccountDto From, AccountDto To, GameInfo? FromGame);

public sealed record RoomInviteDto(string InviteCode, string RoomName, AccountDto From);

/// <summary>
/// Sent to both players when a challenge is accepted: connect to <c>/relay/{MatchId}?ticket={RelayTicket}</c>.
/// </summary>
public sealed record MatchReadyDto(Guid MatchId, string RelayTicket, bool IsHost, AccountDto Opponent);

public sealed record MatchResultDto(int Sequence, ResultKind Kind, string Payload, bool Verified);

/// <summary>A game-specific event observed by one player's emulator; <paramref name="Sequence"/> counts from 0 per match.</summary>
public sealed record ReportResultRequest(int Sequence, ResultKind Kind, string Payload);

/// <summary>A past match from one player's side; <paramref name="WasHost"/> tells which side of the results ("host"/"guest") they were.</summary>
public sealed record MatchSummaryDto(Guid MatchId, AccountDto Opponent, bool WasHost, string GameTitle, string OpponentGameTitle,
    DateTimeOffset StartedAt, DateTimeOffset? EndedAt, MatchEndReason? EndReason, IReadOnlyList<MatchResultDto> Results,
    string? GameKey = null, MatchOutcome Outcome = MatchOutcome.Undecided, int Wins = 0, int Losses = 0, int Draws = 0);

/// <summary>Everything about one match, for its two players (<c>GET /me/matches/{id}</c>).</summary>
public sealed record MatchDetailDto(MatchSummaryDto Summary, AccountDto Host, AccountDto Guest, string? HostRomSha1, string? GuestRomSha1,
    DateTimeOffset? ConnectedAt, AccountDto? EndedBy, long BytesRelayed);

/// <summary>One player's record in one game (<c>GET /me/records</c>).</summary>
public sealed record PlayerRecordDto(string GameKey, string GameName, int Wins, int Losses, int Draws, int RoundsWon, int RoundsLost,
    DateTimeOffset LastPlayedAt);

public sealed record LeaderboardEntryDto(int Rank, AccountDto Player, int Wins, int Losses, int Draws, double WinRate, int RoundsWon);

/// <summary>Top players in one game (<c>GET /leaderboards/{gameKey}</c>), ranked by match wins.</summary>
public sealed record LeaderboardDto(string GameKey, string GameName, IReadOnlyList<LeaderboardEntryDto> Entries);

/// <summary>A game with a leaderboard (<c>GET /leaderboards</c>).</summary>
public sealed record LeaderboardGameDto(string GameKey, string GameName, int Players);

public sealed record FriendDto(AccountDto Account, FriendshipStatus Status, bool Incoming, PresenceStatus Presence);

public sealed record PresenceDto(Guid AccountId, PresenceStatus Status, GameInfo? Game);
