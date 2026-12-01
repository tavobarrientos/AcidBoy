using AcidBoy.Online;
using AcidBoy.Server.Data;
using Microsoft.Extensions.Caching.Memory;

namespace AcidBoy.Server.Auth;

/// <summary>Thrown when a banned account tries to sign in or refresh its tokens.</summary>
public sealed class AccountBannedException(DateTimeOffset until, string? reason) : Exception(Describe(until, reason))
{
    /// <summary>Bans "forever" are stored with this end date (far future, still a valid PostgreSQL timestamp).</summary>
    public static readonly DateTimeOffset Permanent = new(9999, 12, 31, 0, 0, 0, TimeSpan.Zero);

    public static string Describe(DateTimeOffset until, string? reason)
    {
        string when = until >= Permanent ? "permanently" : $"until {until:yyyy-MM-dd HH:mm} UTC";
        return string.IsNullOrWhiteSpace(reason) ? $"This account is banned {when}." : $"This account is banned {when}: {reason}";
    }

    /// <summary>The HTTP answer for sign-in endpoints: 403 with a message the emulator shows.</summary>
    public IResult ToResult() => Results.Json(new ErrorResponse(Message), statusCode: StatusCodes.Status403Forbidden);
}

/// <summary>
/// Answers "is this account banned?" for every authenticated game request without a database query
/// each time. Entries live 30 s and are dropped as soon as a moderator changes the account.
/// </summary>
public sealed class ModerationCache(IMemoryCache cache, IServiceScopeFactory scopes, TimeProvider time)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    public async ValueTask<bool> IsBannedAsync(Guid accountId, CancellationToken ct = default)
    {
        if (cache.TryGetValue(Key(accountId), out DateTimeOffset? cached))
            return cached is { } until && until > time.GetUtcNow();

        using var scope = scopes.CreateScope();
        var account = await scope.ServiceProvider.GetRequiredService<AcidBoyDb>().Accounts.FindAsync([accountId], ct);
        var bannedUntil = account?.BannedUntil;
        cache.Set(Key(accountId), bannedUntil, Lifetime);
        return bannedUntil is { } u && u > time.GetUtcNow();
    }

    /// <summary>Forgets what is known about the account (call after banning or unbanning it).</summary>
    public void Invalidate(Guid accountId) => cache.Remove(Key(accountId));

    private static string Key(Guid accountId) => "ban:" + accountId;
}
