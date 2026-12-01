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

    public AccountDto ToDto() => new(Id, DisplayName, AvatarUrl);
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

    public Account? Host { get; set; }
    public Account? Guest { get; set; }
    public List<MatchResult> Results { get; set; } = [];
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
