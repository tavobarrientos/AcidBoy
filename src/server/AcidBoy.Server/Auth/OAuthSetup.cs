using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using AcidBoy.Online;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.Extensions.Options;

namespace AcidBoy.Server.Auth;

/// <summary>
/// Desktop sign-in (RFC 8252): the emulator opens the browser at <c>/auth/{provider}/start</c> with a
/// loopback <c>redirect_uri</c> and a PKCE <c>code_challenge</c>. The provider's OAuth dance runs
/// entirely on the server, which holds the client secrets; at the end the browser is sent to the
/// loopback address with a one-time code that the emulator trades at <c>POST /auth/token</c>.
/// </summary>
public static class OAuthSetup
{
    /// <summary>Cookie scheme that briefly holds the provider identity between the callback and <c>/auth/complete</c>.</summary>
    public const string ExternalScheme = "External";
    private const string AvatarClaim = "urn:acidboy:avatar";

    public static readonly IReadOnlyList<(string Id, string Name)> Known =
    [
        (AuthProviders.GitHub, "GitHub"),
        (AuthProviders.Discord, "Discord"),
        (AuthProviders.Google, "Google"),
    ];

    public static AuthenticationBuilder AddOAuthProviders(this AuthenticationBuilder builder, AuthOptions options)
    {
        builder.AddCookie(ExternalScheme, o =>
        {
            o.Cookie.Name = "acidboy.external";
            o.ExpireTimeSpan = TimeSpan.FromMinutes(10);
        });

        if (Configured(options, AuthProviders.GitHub) is { } github)
            builder.AddGitHub(AuthProviders.GitHub, o =>
            {
                Apply(o, github, AuthProviders.GitHub);
                o.Scope.Add("read:user");
                o.ClaimActions.MapJsonKey(AvatarClaim, "avatar_url");
            });

        if (Configured(options, AuthProviders.Discord) is { } discord)
            builder.AddDiscord(AuthProviders.Discord, o =>
            {
                Apply(o, discord, AuthProviders.Discord);
                o.ClaimActions.MapCustomJson(AvatarClaim, user =>
                    user.TryGetProperty("avatar", out var hash) && hash.GetString() is { } h && user.TryGetProperty("id", out var id)
                        ? $"https://cdn.discordapp.com/avatars/{id.GetString()}/{h}.png" : null);
                o.ClaimActions.MapCustomJson(ClaimTypes.Name, user =>
                    user.TryGetProperty("global_name", out var g) && g.GetString() is { Length: > 0 } global ? global
                    : user.TryGetProperty("username", out var u) ? u.GetString() : null);
            });

        if (Configured(options, AuthProviders.Google) is { } google)
            builder.AddGoogle(AuthProviders.Google, o =>
            {
                Apply(o, google, AuthProviders.Google);
                o.ClaimActions.MapJsonKey(AvatarClaim, "picture");
            });

        return builder;
    }

    private static OAuthClient? Configured(AuthOptions options, string id) =>
        options.Providers.TryGetValue(id, out var client) && client.IsConfigured ? client : null;

    private static void Apply(OAuthOptions o, OAuthClient client, string id)
    {
        o.ClientId = client.ClientId;
        o.ClientSecret = client.ClientSecret;
        o.SignInScheme = ExternalScheme;
        o.CallbackPath = $"/auth/callback/{id}"; // register this URL at the provider
        o.SaveTokens = false;
    }

    public static void MapOAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/auth");

        // Step 1: the emulator opens the browser here.
        auth.MapGet("/{provider}/start", (string provider, string? redirect_uri, string? code_challenge, string? state,
            IOptions<AuthOptions> options) =>
        {
            if (Configured(options.Value, provider) is null) return Results.NotFound("Unknown or disabled sign-in provider.");
            if (!IsAllowedRedirect(redirect_uri))
                return Results.BadRequest($"redirect_uri must be http://127.0.0.1:<port>/... (a loopback address) or {OnlineProtocol.AppRedirectUri}.");
            if (code_challenge is not { Length: >= 43 and <= 128 }) return Results.BadRequest("A PKCE code_challenge (S256) is required.");

            var properties = new AuthenticationProperties { RedirectUri = "/auth/complete" };
            properties.Items["provider"] = provider;
            properties.Items["redirect_uri"] = redirect_uri;
            properties.Items["code_challenge"] = code_challenge;
            properties.Items["client_state"] = state ?? "";
            return Results.Challenge(properties, [provider]);
        });

        // Step 2: the provider handler (at its callback path) signed the identity into the External cookie and sent us here.
        auth.MapGet("/complete", async (HttpContext context, AccountService accounts, LoginCodes codes) =>
        {
            var result = await context.AuthenticateAsync(ExternalScheme);
            await context.SignOutAsync(ExternalScheme);
            if (!result.Succeeded || result.Properties?.Items is not { } items
                || !items.TryGetValue("provider", out var provider) || provider is null
                || !items.TryGetValue("redirect_uri", out var redirect) || !IsAllowedRedirect(redirect)
                || !items.TryGetValue("code_challenge", out var challenge) || challenge is null)
                return Results.BadRequest("Sign-in failed or expired. Start again from AcidBoy.");

            var user = result.Principal!;
            string? id = user.FindFirstValue(ClaimTypes.NameIdentifier);
            if (id is null) return Results.BadRequest("The provider did not return a user id.");
            string name = user.FindFirstValue(ClaimTypes.Name) ?? user.FindFirstValue(ClaimTypes.GivenName) ?? "Player";
            var account = await accounts.FindOrCreateAsync(provider, id, name, user.FindFirstValue(AvatarClaim), context.RequestAborted);

            string code = codes.Issue(account.Id, challenge);
            items.TryGetValue("client_state", out var clientState);
            return Results.Redirect(QueryString(redirect!, ("code", code), ("state", clientState ?? "")));
        });

        // Step 3: the emulator trades the code (plus its PKCE verifier) for tokens.
        auth.MapPost("/token", async (TokenRequest request, LoginCodes codes, Data.AcidBoyDb db, TokenService tokens, CancellationToken ct) =>
        {
            if (codes.Redeem(request.Code, request.CodeVerifier) is not { } accountId) return Results.Unauthorized();
            var account = await db.Accounts.FindAsync([accountId], ct);
            if (account is null) return Results.Unauthorized();
            try
            {
                return Results.Ok(await tokens.IssueAsync(account, ct));
            }
            catch (AccountBannedException banned)
            {
                return banned.ToResult();
            }
        });
    }

    /// <summary>
    /// Where a sign-in code may be sent: a plain-HTTP loopback address (desktops) or exactly the mobile app's own
    /// URL scheme, so codes never go to another machine. Another app could claim the scheme, but PKCE makes a code
    /// useless without the verifier, which never leaves the app that started the sign-in.
    /// </summary>
    public static bool IsAllowedRedirect(string? uri) => IsLoopback(uri) || uri == OnlineProtocol.AppRedirectUri;

    /// <summary>Plain-HTTP loopback redirects, for desktop apps (RFC 8252).</summary>
    public static bool IsLoopback(string? uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttp && u.IsLoopback
        && (u.Host == "127.0.0.1" || u.Host == "[::1]" || u.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase));

    private static string QueryString(string uri, params (string Key, string Value)[] values)
    {
        var builder = new StringBuilder(uri);
        char separator = uri.Contains('?') ? '&' : '?';
        foreach (var (key, value) in values)
        {
            builder.Append(separator).Append(key).Append('=').Append(Uri.EscapeDataString(value));
            separator = '&';
        }
        return builder.ToString();
    }
}

/// <summary>One-time login codes bound to a PKCE challenge; valid for one minute.</summary>
public sealed class LoginCodes(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<string, (Guid Account, string Challenge, DateTimeOffset Expires)> _codes = new();

    public string Issue(Guid accountId, string codeChallenge)
    {
        var now = time.GetUtcNow();
        foreach (var (old, entry) in _codes)
            if (entry.Expires <= now) _codes.TryRemove(old, out _);
        string code = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        _codes[code] = (accountId, codeChallenge, now + Lifetime);
        return code;
    }

    public Guid? Redeem(string code, string codeVerifier)
    {
        if (!_codes.TryRemove(code, out var entry) || entry.Expires <= time.GetUtcNow()) return null;
        string expected = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(entry.Challenge))
            ? entry.Account : null;
    }
}
