using AcidBoy.Online;

namespace AcidBoy.Server.Data;

public sealed class Account
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public required string DisplayName { get; set; }
    public string? AvatarUrl { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastSeenAt { get; set; } = DateTimeOffset.UtcNow;
    public List<ExternalLogin> Logins { get; set; } = [];

    /// <summary>Staff role; set only by the server (bootstrap config or an admin), never by a client.</summary>
    public AccountRole Role { get; set; }

    /// <summary>Banned until this time; <see cref="DateTimeOffset.MaxValue"/> is permanent. Null: not banned.</summary>
    public DateTimeOffset? BannedUntil { get; set; }
    public string? BanReason { get; set; }

    /// <summary>Chat is refused until this time. Null: not muted.</summary>
    public DateTimeOffset? MutedUntil { get; set; }
    public string? MuteReason { get; set; }

    public bool IsBanned(DateTimeOffset now) => BannedUntil is { } until && until > now;
    public bool IsMuted(DateTimeOffset now) => MutedUntil is { } until && until > now;

    public AccountDto ToDto() => new(Id, DisplayName, AvatarUrl);
}

/// <summary>Staff roles, ordered by power: each includes everything the one before it can do.</summary>
public enum AccountRole { Player = 0, Moderator = 1, Admin = 2 }

/// <summary>Something staff did, kept for accountability. Written with the change it describes.</summary>
public sealed class AuditEntry
{
    public long Id { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public Guid ActorId { get; set; }
    public required string Action { get; set; }
    public Guid? TargetAccountId { get; set; }
    /// <summary>What was acted on, readable (a player name, a channel id).</summary>
    public string Target { get; set; } = "";
    /// <summary>JSON with the action's details (reason, duration, old and new values).</summary>
    public string Details { get; set; } = "{}";

    public Account? Actor { get; set; }
    public Account? TargetAccount { get; set; }
}

/// <summary>An identity at an OAuth provider (or the dev login) linked to an account.</summary>
public sealed class ExternalLogin
{
    public long Id { get; set; }
    public required string Provider { get; set; }
    public required string ProviderUserId { get; set; }
    public Guid AccountId { get; set; }
    public Account? Account { get; set; }
}

/// <summary>
/// A username and password account's credentials. The account also has an <see cref="ExternalLogin"/>
/// with provider "local" and the username, so bootstrap Admins and lookups work as for OAuth.
/// </summary>
public sealed class PasswordCredential
{
    public Guid AccountId { get; set; }
    public Account? Account { get; set; }

    /// <summary>Lowercase; unique.</summary>
    public required string UserName { get; set; }

    /// <summary>ASP.NET Core Identity's PasswordHasher format (PBKDF2 with a salt).</summary>
    public required string PasswordHash { get; set; }

    /// <summary>Wrong passwords since the last success or lockout.</summary>
    public int FailedAttempts { get; set; }

    /// <summary>Sign-in is refused until this time after too many wrong passwords.</summary>
    public DateTimeOffset? LockedUntil { get; set; }

    public DateTimeOffset ChangedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class RefreshToken
{
    public long Id { get; set; }
    public Guid AccountId { get; set; }
    /// <summary>SHA-256 of the token; the token itself is only ever held by the client.</summary>
    public required byte[] TokenHash { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

/// <summary>A public lobby. Seeded by migrations; private rooms live only in memory.</summary>
public sealed class Channel
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public string Description { get; set; } = "";
    public int SortOrder { get; set; }
}

public sealed class Friendship
{
    public long Id { get; set; }
    public Guid RequesterId { get; set; }
    public Guid AddresseeId { get; set; }
    public FriendshipStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Account? Requester { get; set; }
    public Account? Addressee { get; set; }
}

/// <summary>One relayed link session between two players.</summary>
public sealed class Match
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid HostId { get; set; }
    public Guid GuestId { get; set; }
    public string HostGameTitle { get; set; } = "";
    public string? HostRomSha1 { get; set; }
    public string GuestGameTitle { get; set; } = "";
    public string? GuestRomSha1 { get; set; }
    /// <summary>"channel:&lt;id&gt;" or "room:&lt;code&gt;" where the challenge was made, if any.</summary>
    public string? Lobby { get; set; }
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>When both players reached the relay.</summary>
    public DateTimeOffset? ConnectedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public MatchEndReason? EndReason { get; set; }
    public long BytesRelayed { get; set; }
    /// <summary>The player whose side ended the session (unplugged or dropped), if known.</summary>
    public Guid? EndedById { get; set; }

    /// <summary>The PvP game the verified results came from (see <c>GameKeys</c>), or null.</summary>
    public string? GameKey { get; set; }
    /// <summary>Verified rounds won by each side, and drawn rounds.</summary>
    public int HostWins { get; set; }
    public int GuestWins { get; set; }
    public int Draws { get; set; }
    /// <summary>When the outcome was decided: a verified set result, or the end of a match with verified rounds.</summary>
    public DateTimeOffset? DecidedAt { get; set; }
    /// <summary>The winner once decided; null for a draw or an undecided match.</summary>
    public Guid? WinnerId { get; set; }

    public Account? Host { get; set; }
    public Account? Guest { get; set; }
    public List<MatchResult> Results { get; set; } = [];
}

/// <summary>
/// One player's results in one game, kept in step with their decided matches (a cache that
/// <c>MatchService</c> rebuilds from <see cref="Match"/> rows whenever one of their matches is decided).
/// </summary>
public sealed class PlayerGameRecord
{
    public Guid AccountId { get; set; }
    public required string GameKey { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }
    public int Draws { get; set; }
    public int RoundsWon { get; set; }
    public int RoundsLost { get; set; }
    public DateTimeOffset LastPlayedAt { get; set; }
    public Account? Account { get; set; }

    public int Matches => Wins + Losses + Draws;
}

/// <summary>
/// A game-specific event (a trade, a battle) observed by the players' emulators. Each side reports
/// its own view; the result is verified when both reports are identical.
/// </summary>
public sealed class MatchResult
{
    public long Id { get; set; }
    public Guid MatchId { get; set; }
    public int Sequence { get; set; }
    public ResultKind Kind { get; set; }
    public string? HostPayload { get; set; }
    public string? GuestPayload { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public bool Verified => HostPayload is not null && HostPayload == GuestPayload;
    public string Payload => HostPayload ?? GuestPayload ?? "{}";
}
