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
}

public enum PresenceStatus { Offline, Online, InMatch }

public enum FriendshipStatus { Pending, Accepted }

/// <summary>What a game-specific result describes; the payload's JSON shape depends on it.</summary>
public enum ResultKind { Trade, Battle }

/// <summary>OAuth providers the server may offer. Which ones are enabled is returned by <c>GET /auth/providers</c>.</summary>
public static class AuthProviders
{
    public const string GitHub = "github";
    public const string Discord = "discord";
    public const string Google = "google";
    /// <summary>Name-only login without a password, for development servers only.</summary>
    public const string Dev = "dev";
}

public sealed record AccountDto(Guid Id, string DisplayName, string? AvatarUrl);

/// <summary>Exchanges the one-time code from the OAuth loopback redirect (PKCE).</summary>
public sealed record TokenRequest(string Code, string CodeVerifier);

public sealed record RefreshRequest(string RefreshToken);

public sealed record DevLoginRequest(string Name);

public sealed record TokenResponse(string AccessToken, DateTimeOffset AccessTokenExpires, string RefreshToken, AccountDto Account);

public sealed record ProviderDto(string Id, string Name);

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
    DateTimeOffset StartedAt, DateTimeOffset? EndedAt, MatchEndReason? EndReason, IReadOnlyList<MatchResultDto> Results);

public sealed record FriendDto(AccountDto Account, FriendshipStatus Status, bool Incoming, PresenceStatus Presence);

public sealed record PresenceDto(Guid AccountId, PresenceStatus Status, GameInfo? Game);
