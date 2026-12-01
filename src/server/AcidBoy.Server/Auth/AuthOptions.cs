namespace AcidBoy.Server.Auth;

/// <summary>The "Auth" configuration section.</summary>
public sealed class AuthOptions
{
    public const string Section = "Auth";

    /// <summary>Base64 key of at least 32 bytes that signs access tokens and relay tickets. Required.</summary>
    public string SigningKey { get; set; } = "";

    public string Issuer { get; set; } = "acidboy";

    public TimeSpan AccessTokenLifetime { get; set; } = TimeSpan.FromMinutes(15);

    public TimeSpan RefreshTokenLifetime { get; set; } = TimeSpan.FromDays(60);

    /// <summary>Allows <c>POST /auth/dev</c>: sign in with just a name. Never enable on a public server.</summary>
    public bool EnableDevLogin { get; set; }

    /// <summary>Client id/secret per provider ("github", "discord", "google"). Providers without both are disabled.</summary>
    public Dictionary<string, OAuthClient> Providers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public byte[] SigningKeyBytes()
    {
        byte[] key;
        try
        {
            key = Convert.FromBase64String(SigningKey);
        }
        catch (FormatException)
        {
            throw new InvalidOperationException("Auth:SigningKey must be base64.");
        }
        if (key.Length < 32)
            throw new InvalidOperationException("Auth:SigningKey must be at least 32 bytes (e.g. `openssl rand -base64 32`).");
        return key;
    }
}

public sealed class OAuthClient
{
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    public bool IsConfigured => ClientId.Length > 0 && ClientSecret.Length > 0;
}
