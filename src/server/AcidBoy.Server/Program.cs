using AcidBoy.Server.Admin;
using AcidBoy.Server;
using AcidBoy.Online;
using AcidBoy.Server.Auth;
using AcidBoy.Server.Data;
using AcidBoy.Server.Lobby;
using AcidBoy.Server.Matches;
using AcidBoy.Server.Relay;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults(); // telemetry and service discovery; exported to the Aspire dashboard under the AppHost
builder.AddSelfHosting(); // /info, health checks, trusted proxies, persistent Data Protection keys

builder.Services.Configure<AuthOptions>(builder.Configuration.GetSection(AuthOptions.Section));
builder.Services.Configure<RelayOptions>(builder.Configuration.GetSection(RelayOptions.Section));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddDbContext<AcidBoyDb>(o => o.UseNpgsql(builder.Configuration.GetConnectionString("AcidBoy")));
// Database traces and metrics. No retrying execution strategy: the services use their own transactions.
// No health check either: SelfHosting has DatabaseHealthCheck.
builder.EnrichNpgsqlDbContext<AcidBoyDb>(settings =>
{
    settings.DisableRetry = true;
    settings.DisableHealthChecks = true;
});

builder.Services.AddScoped<TokenService>();
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<MatchService>();
builder.Services.AddScoped<LeaderboardService>();
builder.Services.AddSingleton<LeaderboardCache>();
builder.Services.AddScoped<FriendService>();
builder.Services.AddSingleton<LoginCodes>();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<ModerationCache>();
builder.Services.AddSingleton<RelayTickets>();
builder.Services.AddSingleton<LinkRelay>();
builder.Services.AddSingleton<LobbyState>();
builder.Services.AddSingleton<PresenceNotifier>();
builder.Services.AddSingleton<Microsoft.AspNetCore.SignalR.IUserIdProvider, SubjectUserIdProvider>();

// Which OAuth providers exist is decided at startup; everything else reads AuthOptions lazily.
var startupAuth = builder.Configuration.GetSection(AuthOptions.Section).Get<AuthOptions>() ?? new AuthOptions();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer()
    .AddOAuthProviders(startupAuth);
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<IOptions<AuthOptions>>((jwt, auth) =>
    {
        jwt.MapInboundClaims = false;
        jwt.TokenValidationParameters = TokenService.ValidationParameters(auth.Value);
        jwt.Events = new JwtBearerEvents
        {
            // Browsers' and SignalR's WebSocket clients cannot send headers, so the hub accepts the token in the query.
            OnMessageReceived = context =>
            {
                if (context.HttpContext.Request.Path.StartsWithSegments(LobbyServer.Path)
                    && context.Request.Query["access_token"] is { Count: > 0 } token)
                    context.Token = token;
                return Task.CompletedTask;
            },
            // A banned player's 15-minute access token stops working at once, not when it expires.
            OnTokenValidated = async context =>
            {
                var moderation = context.HttpContext.RequestServices.GetRequiredService<ModerationCache>();
                if (context.Principal is { } user && await moderation.IsBannedAsync(user.AccountId(), context.HttpContext.RequestAborted)
                    && !IsLobbyPoll(context.HttpContext))
                    context.Fail("This account is banned.");
            },
        };
    });
builder.Services.AddAuthorization();
PasswordAccounts.AddPasswordAccounts(builder, startupAuth);
builder.AddAdminDashboard();
builder.Services.AddSignalR(o => o.MaximumReceiveMessageSize = 16 * 1024);

var app = builder.Build();
app.Services.GetRequiredService<PresenceNotifier>().Start();

// Fail at startup, not on the first sign-in, when the signing key is missing.
app.Services.GetRequiredService<IOptions<AuthOptions>>().Value.SigningKeyBytes();
app.WarnAboutUnsafeSettings();

if (app.Configuration.GetValue("Database:MigrateOnStartup", true))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<AcidBoyDb>().Database.MigrateAsync();
    int abandoned = await scope.ServiceProvider.GetRequiredService<MatchService>().EndAbandonedAsync();
    if (abandoned > 0) app.Logger.LogInformation("Closed {Count} matches left open by the last run", abandoned);
    await scope.ServiceProvider.GetRequiredService<MatchService>().BackfillOutcomesAsync();
    await AdminSetup.PromoteBootstrapAccountsAsync(app.Services);
}

app.UseForwardedHeaders(); // X-Forwarded-For/-Proto from the proxies in ReverseProxy (SelfHosting)
// Pings every 10 s; a peer that stops answering them (a crashed or unplugged PC) is dropped after 20 s more.
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(10), KeepAliveTimeout = TimeSpan.FromSeconds(20) });
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter(); // password sign-in (PasswordAccounts.RateLimitPolicy)

app.MapAdminDashboard(); // its own branch at /admin, before the game API's endpoints
app.MapGet("/", () => Results.Text("AcidBoy server"));
app.MapSelfHostingEndpoints();
app.MapAuthEndpoints();
PasswordAccounts.MapPasswordEndpoints(app);
app.MapOAuthEndpoints();
app.MapApiEndpoints();
app.MapHub<LobbyHub>(LobbyServer.Path);
app.Map("/relay/{matchId:guid}", (HttpContext context, Guid matchId, LinkRelay relay) => relay.HandleAsync(context, matchId));

app.Run();

// A long-polling client's "receive" request on the lobby connection it already has (GET /hubs/lobby?id=...).
// A banned player may still make it, so the ban notice reaches them: LobbyState.DisconnectAccountAsync
// queues the notice and closes the connection a moment later (LobbyState.NoticeGrace). A queued message
// can complete the pending poll just before the ban, and refusing the next poll would lose the notice.
// It only receives: new connections (negotiate), hub calls (POST) and every other endpoint stay refused.
static bool IsLobbyPoll(HttpContext context) =>
    HttpMethods.IsGet(context.Request.Method)
    && context.Request.Path.Equals(LobbyServer.Path, StringComparison.OrdinalIgnoreCase)
    && context.Request.Query.ContainsKey("id")
    && !context.WebSockets.IsWebSocketRequest;

public partial class Program;
