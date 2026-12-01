using System.Security.Claims;
using AcidBoy.Online;
using AcidBoy.Server.Admin.Components;
using AcidBoy.Server.Auth;
using AcidBoy.Server.Data;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

namespace AcidBoy.Server.Admin;

/// <summary>The "Admin" configuration section.</summary>
public sealed class AdminOptions
{
    public const string Section = "Admin";

    /// <summary>
    /// Provider identities that are always Admins, as "github:&lt;numeric user id&gt;". Keep this in
    /// user-secrets or environment variables. Only GitHub identities can sign in to the dashboard.
    /// </summary>
    public List<string> Bootstrap { get; set; } = [];
}

/// <summary>
/// The admin dashboard's sign-in and authorization. The dashboard lives in its own <c>/admin</c>
/// pipeline branch with its own cookie, so the game API's JWTs never open it and its cookie is
/// never sent anywhere else.
/// </summary>
public static class AdminSetup
{
    /// <summary>The scheme admin policies authenticate with; it forwards to <see cref="CookieScheme"/>.</summary>
    public const string Scheme = "Admin";
    public const string CookieScheme = "AdminCookie";
    public const string ModeratorPolicy = "Moderator";
    public const string AdminPolicy = "Admin";

    public static void AddAdminDashboard(this WebApplicationBuilder builder)
    {
        builder.Services.Configure<AdminOptions>(builder.Configuration.GetSection(AdminOptions.Section));
        builder.Services.AddScoped<AdminService>();
        builder.Services.AddSingleton<AdminRateLimiter>();
        builder.Services.AddSingleton<IAuthorizationHandler, StaffRoleHandler>();

        builder.Services.AddAuthentication()
            .AddPolicyScheme(Scheme, "Admin dashboard", o => o.ForwardDefaultSelector = _ => CookieScheme)
            .AddCookie(CookieScheme, o =>
            {
                o.Cookie.Name = "acidboy.admin";
                o.Cookie.Path = "/admin";
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Strict;
                o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
                o.ExpireTimeSpan = TimeSpan.FromHours(8);
                o.SlidingExpiration = false;
                // Full paths: the handler builds redirects from the path base the request had before
                // the /admin branch (the main pipeline's authentication middleware records it).
                o.LoginPath = "/admin/login";
                o.AccessDeniedPath = "/admin/denied";
                o.LogoutPath = "/admin/logout";
            });

        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(ModeratorPolicy, p => p.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser()
                .AddRequirements(new StaffRoleRequirement(AccountRole.Moderator)))
            .AddPolicy(AdminPolicy, p => p.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser()
                .AddRequirements(new StaffRoleRequirement(AccountRole.Admin)));

        builder.Services.AddRazorComponents().AddInteractiveServerComponents();
        builder.Services.AddCascadingAuthenticationState();
    }

    /// <summary>Hosts the dashboard at <c>/admin</c> in its own branch of the pipeline.</summary>
    public static void MapAdminDashboard(this WebApplication app)
    {
        app.Map("/admin", admin =>
        {
            admin.UseRouting();
            // Only the admin cookie identifies users here; the game API's JWTs are never looked at.
            admin.Use(async (context, next) =>
            {
                var result = await context.AuthenticateAsync(Scheme);
                context.User = result.Succeeded ? result.Principal! : new ClaimsPrincipal(new ClaimsIdentity());
                await next(context);
            });
            admin.UseAuthorization();
            admin.UseAntiforgery();
            admin.UseEndpoints(endpoints =>
            {
                endpoints.MapStaticAssets();
                endpoints.MapRazorComponents<App>()
                    .AddInteractiveServerRenderMode()
                    .RequireAuthorization(ModeratorPolicy);

                endpoints.MapGet("/login/github", (IOptions<AuthOptions> auth) =>
                {
                    if (!auth.Value.Providers.TryGetValue(AuthProviders.GitHub, out var github) || !github.IsConfigured)
                        return Results.Redirect("/admin/login?error=github-not-configured");
                    var properties = new AuthenticationProperties { RedirectUri = "/admin/signin-complete" };
                    // Round-trips through GitHub inside the encrypted OAuth state, so it can't be forged.
                    properties.Items[AdminSignInItem] = AuthProviders.GitHub;
                    return Results.Challenge(properties, [AuthProviders.GitHub]);
                }).AllowAnonymous();

                endpoints.MapGet("/signin-complete", SignInCompleteAsync).AllowAnonymous();

                endpoints.MapPost("/logout", async (HttpContext context) =>
                {
                    await context.SignOutAsync(CookieScheme);
                    return Results.Redirect("/admin/login?signed-out=1");
                }).RequireAuthorization(ModeratorPolicy); // the antiforgery middleware validates the form token
            });
        });
    }

    /// <summary>
    /// The GitHub OAuth handler (shared with the game's sign-in) put the identity in the External
    /// cookie. Only a GitHub identity whose account is staff gets an admin cookie.
    /// </summary>
    private static async Task<IResult> SignInCompleteAsync(HttpContext context, AccountService accounts, AcidBoyDb db,
        IOptions<AdminOptions> options, TimeProvider time)
    {
        var result = await context.AuthenticateAsync(OAuthSetup.ExternalScheme);
        await context.SignOutAsync(OAuthSetup.ExternalScheme);
        var id = result.Principal?.FindFirst(ClaimTypes.NameIdentifier);
        // Only an admin sign-in started at /admin/login/github counts (the marker travels in the
        // protected OAuth state), and the identity must come from the GitHub handler.
        bool startedHere = result.Properties?.Items.TryGetValue(AdminSignInItem, out var provider) == true && provider == AuthProviders.GitHub;
        if (!result.Succeeded || id is null || !startedHere || !IsGitHubIssuer(id.Issuer))
            return Results.Redirect("/admin/login?error=github-only");

        string name = result.Principal!.FindFirstValue(ClaimTypes.Name) ?? "Admin";
        var account = await accounts.FindOrCreateAsync(AuthProviders.GitHub, id.Value, name, null, context.RequestAborted);
        await PromoteBootstrapAsync(db, options.Value, account, time.GetUtcNow(), context.RequestAborted);

        if (account.Role < AccountRole.Moderator || account.IsBanned(time.GetUtcNow()))
            return Results.Redirect("/admin/denied");

        db.AuditLog.Add(new AuditEntry { ActorId = account.Id, Action = AuditActions.SignIn, Target = account.DisplayName, At = time.GetUtcNow() });
        await db.SaveChangesAsync(context.RequestAborted);

        var identity = new ClaimsIdentity([
            new Claim(JwtRegisteredClaimNames.Sub, account.Id.ToString()),
            new Claim(ClaimTypes.Name, account.DisplayName),
        ], CookieScheme, ClaimTypes.Name, ClaimTypes.Role);
        await context.SignInAsync(CookieScheme, new ClaimsPrincipal(identity));
        return Results.Redirect("/admin/");
    }

    /// <summary>Marks an OAuth round trip as an admin sign-in (stored in the protected authentication properties).</summary>
    private const string AdminSignInItem = "acidboy-admin";

    /// <summary>
    /// The GitHub handler labels its claims with <see cref="AspNet.Security.OAuth.GitHub.GitHubAuthenticationDefaults.Issuer"/>
    /// ("GitHub"), not with the scheme name.
    /// </summary>
    public static bool IsGitHubIssuer(string issuer) =>
        string.Equals(issuer, AspNet.Security.OAuth.GitHub.GitHubAuthenticationDefaults.Issuer, StringComparison.Ordinal)
        || string.Equals(issuer, AuthProviders.GitHub, StringComparison.Ordinal);

    /// <summary>Makes the account an Admin if one of its identities is in <see cref="AdminOptions.Bootstrap"/>.</summary>
    public static async Task PromoteBootstrapAsync(AcidBoyDb db, AdminOptions options, Account account, DateTimeOffset now, CancellationToken ct)
    {
        if (account.Role == AccountRole.Admin || options.Bootstrap.Count == 0) return;
        var logins = await db.ExternalLogins.Where(l => l.AccountId == account.Id).Select(l => l.Provider + ":" + l.ProviderUserId).ToListAsync(ct);
        if (!logins.Any(l => options.Bootstrap.Contains(l, StringComparer.OrdinalIgnoreCase))) return;
        account.Role = AccountRole.Admin;
        db.AuditLog.Add(new AuditEntry { ActorId = account.Id, TargetAccountId = account.Id, Action = AuditActions.GrantRole,
            Target = account.DisplayName, Details = """{"role":"Admin","source":"bootstrap"}""", At = now });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>At startup: promotes bootstrap identities that already have accounts.</summary>
    public static async Task PromoteBootstrapAccountsAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AcidBoyDb>();
        var options = scope.ServiceProvider.GetRequiredService<IOptions<AdminOptions>>().Value;
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow();
        foreach (string entry in options.Bootstrap)
        {
            int colon = entry.IndexOf(':');
            if (colon <= 0) continue;
            string provider = entry[..colon], userId = entry[(colon + 1)..];
            var account = await db.ExternalLogins.Where(l => l.Provider == provider && l.ProviderUserId == userId)
                .Select(l => l.Account).FirstOrDefaultAsync();
            if (account is not null) await PromoteBootstrapAsync(db, options, account, now, CancellationToken.None);
        }
    }
}

/// <summary>Requires a staff role, read from the database on every check so a revoked role takes effect at once.</summary>
public sealed record StaffRoleRequirement(AccountRole Minimum) : IAuthorizationRequirement;

public sealed class StaffRoleHandler(IServiceScopeFactory scopes, TimeProvider time) : AuthorizationHandler<StaffRoleRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, StaffRoleRequirement requirement)
    {
        if (context.User.FindFirstValue(JwtRegisteredClaimNames.Sub) is not { } sub || !Guid.TryParse(sub, out var id)) return;
        using var scope = scopes.CreateScope();
        var account = await scope.ServiceProvider.GetRequiredService<AcidBoyDb>().Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id);
        if (account is not null && account.Role >= requirement.Minimum && !account.IsBanned(time.GetUtcNow()))
            context.Succeed(requirement);
    }
}

public static class AuditActions
{
    public const string SignIn = "SignIn";
    public const string Kick = "Kick";
    public const string Mute = "Mute";
    public const string Unmute = "Unmute";
    public const string Ban = "Ban";
    public const string Unban = "Unban";
    public const string GrantRole = "GrantRole";
    public const string RevokeRole = "RevokeRole";
    public const string ChannelCreate = "ChannelCreate";
    public const string ChannelUpdate = "ChannelUpdate";
    public const string ChannelReorder = "ChannelReorder";
    public const string ChannelDelete = "ChannelDelete";
}
