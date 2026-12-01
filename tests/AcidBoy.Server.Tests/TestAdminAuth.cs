using System.Security.Claims;
using System.Text.Encodings.Web;
using AcidBoy.Server.Admin;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

namespace AcidBoy.Server.Tests;

/// <summary>
/// Stands in for the GitHub sign-in in tests: a request carrying <see cref="Header"/> (an account id)
/// is signed in to the admin dashboard as that account. Roles still come from the database.
/// </summary>
public sealed class TestAdminHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "TestAdmin";
    public const string Header = "X-Test-Admin";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(Header, out var id)) return Task.FromResult(AuthenticateResult.NoResult());
        var identity = new ClaimsIdentity([new Claim(JwtRegisteredClaimNames.Sub, id.ToString()), new Claim(ClaimTypes.Name, "test")], SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }

    public static void Register(IServiceCollection services)
    {
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestAdminHandler>(SchemeName, _ => { });
        services.PostConfigure<PolicySchemeOptions>(AdminSetup.Scheme, o =>
            o.ForwardDefaultSelector = context => context.Request.Headers.ContainsKey(Header) ? SchemeName : AdminSetup.CookieScheme);
    }

    /// <summary>The identity the dashboard sees for <paramref name="accountId"/>, for calling AdminService directly.</summary>
    public static ClaimsPrincipal Principal(Guid accountId) =>
        new(new ClaimsIdentity([new Claim(JwtRegisteredClaimNames.Sub, accountId.ToString())], SchemeName));
}
