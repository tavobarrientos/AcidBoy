using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using AcidBoy.Online;
using AcidBoy.Server.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace AcidBoy.Server.Auth;

/// <summary>Issues short-lived JWT access tokens and rotating refresh tokens.</summary>
public sealed class TokenService(AcidBoyDb db, IOptions<AuthOptions> options, TimeProvider time)
{
    private readonly AuthOptions _options = options.Value;

    public static TokenValidationParameters ValidationParameters(AuthOptions options) => new()
    {
        ValidIssuer = options.Issuer,
        ValidAudience = options.Issuer,
        IssuerSigningKey = new SymmetricSecurityKey(options.SigningKeyBytes()),
        ClockSkew = TimeSpan.FromSeconds(30),
        NameClaimType = JwtRegisteredClaimNames.Name,
    };

    /// <exception cref="AccountBannedException">The account is banned.</exception>
    public async Task<TokenResponse> IssueAsync(Account account, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        if (account.IsBanned(now)) throw new AccountBannedException(account.BannedUntil!.Value, account.BanReason);
        var expires = now + _options.AccessTokenLifetime;
        string access = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _options.Issuer,
            Audience = _options.Issuer,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expires.UtcDateTime,
            Subject = new ClaimsIdentity([
                new Claim(JwtRegisteredClaimNames.Sub, account.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Name, account.DisplayName),
            ]),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(_options.SigningKeyBytes()), SecurityAlgorithms.HmacSha256),
        });

        string refresh = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        db.RefreshTokens.Add(new RefreshToken
        {
            AccountId = account.Id,
            TokenHash = Hash(refresh),
            CreatedAt = now,
            ExpiresAt = now + _options.RefreshTokenLifetime,
        });
        account.LastSeenAt = now;
        await db.SaveChangesAsync(ct);
        return new TokenResponse(access, expires, refresh, account.ToDto());
    }

    /// <summary>Trades a refresh token for new tokens; the old refresh token stops working. Null if it is invalid.</summary>
    public async Task<TokenResponse?> RefreshAsync(string refreshToken, CancellationToken ct = default)
    {
        var token = await FindAsync(refreshToken, ct);
        if (token is null) return null;
        var account = await db.Accounts.FindAsync([token.AccountId], ct);
        if (account is null) return null;
        token.RevokedAt = time.GetUtcNow();
        return await IssueAsync(account, ct);
    }

    /// <summary>Signs the account out everywhere (a ban): every refresh token stops working.</summary>
    public async Task<int> RevokeAllAsync(Guid accountId, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        return await db.RefreshTokens.Where(t => t.AccountId == accountId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
    }

    public async Task RevokeAsync(string refreshToken, CancellationToken ct = default)
    {
        var token = await FindAsync(refreshToken, ct);
        if (token is null) return;
        token.RevokedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    private async Task<RefreshToken?> FindAsync(string refreshToken, CancellationToken ct)
    {
        byte[] hash = Hash(refreshToken);
        var now = time.GetUtcNow();
        var token = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        return token is { RevokedAt: null } && token.ExpiresAt > now ? token : null;
    }

    private static byte[] Hash(string token) => SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token));
}

public static class ClaimsPrincipalExtensions
{
    /// <summary>The signed-in account's id (the token's subject).</summary>
    public static Guid AccountId(this ClaimsPrincipal user) =>
        Guid.Parse(user.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? user.FindFirstValue(ClaimTypes.NameIdentifier)
                   ?? throw new InvalidOperationException("Not signed in"));
}
