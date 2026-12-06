using AcidBoy.Online;
using AcidBoy.Server.Data;
using Microsoft.Extensions.Options;

namespace AcidBoy.Server.Auth;

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/auth");

        auth.MapGet("/providers", (IOptions<AuthOptions> options) =>
        {
            var list = new List<ProviderDto>();
            foreach (var (id, name) in OAuthSetup.Known)
                if (options.Value.Providers.TryGetValue(id, out var client) && client.IsConfigured)
                    list.Add(new ProviderDto(id, name));
            if (options.Value.Passwords.Enabled) list.Add(new ProviderDto(AuthProviders.Password, "Username and password"));
            if (options.Value.EnableDevLogin) list.Add(new ProviderDto(AuthProviders.Dev, "Developer (name only)"));
            return list;
        });

        auth.MapPost("/dev", async (DevLoginRequest request, IOptions<AuthOptions> options, AccountService accounts, TokenService tokens, CancellationToken ct) =>
        {
            if (!options.Value.EnableDevLogin) return Results.NotFound();
            string name = AccountService.CleanName(request.Name);
            var account = await accounts.FindOrCreateAsync(AuthProviders.Dev, name.ToLowerInvariant(), name, null, ct);
            try
            {
                return Results.Ok(await tokens.IssueAsync(account, ct));
            }
            catch (AccountBannedException banned)
            {
                return banned.ToResult();
            }
        });

        auth.MapPost("/refresh", async (RefreshRequest request, TokenService tokens, CancellationToken ct) =>
        {
            try
            {
                return await tokens.RefreshAsync(request.RefreshToken, ct) is { } response ? Results.Ok(response) : Results.Unauthorized();
            }
            catch (AccountBannedException banned)
            {
                return banned.ToResult();
            }
        });

        auth.MapPost("/logout", async (RefreshRequest request, TokenService tokens, CancellationToken ct) =>
        {
            await tokens.RevokeAsync(request.RefreshToken, ct);
            return Results.NoContent();
        });

        app.MapGet("/me", async (HttpContext context, AcidBoyDb db, CancellationToken ct) =>
            await db.Accounts.FindAsync([context.User.AccountId()], ct) is { } account ? Results.Ok(account.ToDto()) : Results.NotFound())
            .RequireAuthorization();
    }
}
