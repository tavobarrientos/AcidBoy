using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace AcidBoy.Desktop.Online;

/// <summary>The one-time code a browser sign-in brings back, with the PKCE verifier that redeems it.</summary>
internal sealed record OAuthCode(string Code, string CodeVerifier);

/// <summary>
/// Shows the server's <c>/auth/{provider}/start</c> page and waits for its redirect: a loopback listener on a desktop,
/// the system's web authenticator on a phone.
/// </summary>
internal interface IOAuthBrowser
{
    Task<OAuthCode> SignInAsync(Uri server, string provider, CancellationToken ct);
}

/// <summary>PKCE (RFC 7636, S256) values and the start URL every browser sign-in uses.</summary>
internal sealed class OAuthRequest
{
    public string Verifier { get; } = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
    public string State { get; } = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
    public string Challenge => Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier)));

    public Uri StartUri(Uri server, string provider, string redirectUri) =>
        new(server, $"auth/{Uri.EscapeDataString(provider)}/start" +
            $"?redirect_uri={Uri.EscapeDataString(redirectUri)}&code_challenge={Challenge}&state={State}");

    /// <summary>Parses a query string (without the '?'), decoding '+' as a space.</summary>
    public static Dictionary<string, string> ParseQuery(string query)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string key = Uri.UnescapeDataString((eq < 0 ? pair : pair[..eq]).Replace('+', ' '));
            values[key] = eq < 0 ? "" : Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
        }
        return values;
    }
}
