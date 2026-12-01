using AcidBoy.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace AcidBoy.Server.Auth;

public sealed class AccountService(AcidBoyDb db)
{
    public const int MaxDisplayNameLength = 32;

    /// <summary>Finds the account linked to a provider identity, creating it on first sign-in.</summary>
    public async Task<Account> FindOrCreateAsync(string provider, string providerUserId, string displayName, string? avatarUrl, CancellationToken ct = default)
    {
        var login = await db.ExternalLogins.Include(l => l.Account)
            .FirstOrDefaultAsync(l => l.Provider == provider && l.ProviderUserId == providerUserId, ct);
        if (login?.Account is { } existing)
        {
            if (avatarUrl is not null) existing.AvatarUrl = avatarUrl;
            return existing;
        }

        var account = new Account { DisplayName = CleanName(displayName), AvatarUrl = avatarUrl };
        account.Logins.Add(new ExternalLogin { Provider = provider, ProviderUserId = providerUserId });
        db.Accounts.Add(account);
        await db.SaveChangesAsync(ct);
        return account;
    }

    public static string CleanName(string name)
    {
        var clean = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (clean.Length == 0) clean = "Player";
        return clean.Length > MaxDisplayNameLength ? clean[..MaxDisplayNameLength] : clean;
    }
}
