using System.Net;
using System.Reflection;
using AcidBoy.Online;
using AcidBoy.Server.Auth;
using AcidBoy.Server.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace AcidBoy.Server;

/// <summary>The "Server" configuration section: how this server introduces itself to players.</summary>
public sealed class ServerOptions
{
    public const string Section = "Server";

    /// <summary>Shown in the emulator's server list. Empty: the host name players connect to.</summary>
    public string Name { get; set; } = "";

    /// <summary>Optional message of the day, shown in the emulator's Online menu.</summary>
    public string? Motd { get; set; }
}

/// <summary>
/// The "ReverseProxy" configuration section: which proxies may set <c>X-Forwarded-For</c> and
/// <c>X-Forwarded-Proto</c>. Without it only a proxy on this machine is trusted, so behind a proxy in
/// another container the server would see every player as the proxy and build http:// OAuth callbacks.
/// </summary>
public sealed class ReverseProxyOptions
{
    public const string Section = "ReverseProxy";

    /// <summary>Trust forwarded headers from any address. Only when nothing but the proxy can reach the server.</summary>
    public bool TrustAll { get; set; }

    /// <summary>Proxy addresses to trust, e.g. "10.0.0.5".</summary>
    public List<string> KnownProxies { get; set; } = [];

    /// <summary>Networks to trust, in CIDR notation, e.g. "172.16.0.0/12".</summary>
    public List<string> KnownNetworks { get; set; } = [];
}

/// <summary>What a server run by anyone needs: trusted proxies, persistent keys, health checks and <c>/info</c>.</summary>
public static class SelfHosting
{
    public const string InfoPath = OnlineProtocol.InfoPath;
    public const string HealthPath = "/health";
    public const string AlivePath = "/alive";

    /// <summary>The server build, without the source revision suffix.</summary>
    public static string ServerVersion { get; } =
        typeof(SelfHosting).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(SelfHosting).Assembly.GetName().Version?.ToString() ?? "0";

    public static void AddSelfHosting(this WebApplicationBuilder builder)
    {
        builder.Services.Configure<ServerOptions>(builder.Configuration.GetSection(ServerOptions.Section));

        var proxy = builder.Configuration.GetSection(ReverseProxyOptions.Section).Get<ReverseProxyOptions>() ?? new ReverseProxyOptions();
        builder.Services.Configure<ForwardedHeadersOptions>(options => ConfigureForwardedHeaders(options, proxy));

        // Keys protect the admin cookie and OAuth state. Kept in memory they change on every restart,
        // signing staff out and breaking sign-ins in progress; Docker keeps them in its /data volume.
        var protection = builder.Services.AddDataProtection().SetApplicationName("AcidBoy");
        if (builder.Configuration["DataProtection:KeysPath"] is { Length: > 0 } keys)
            protection.PersistKeysToFileSystem(new DirectoryInfo(keys));

        builder.Services.AddHealthChecks()
            .AddCheck("self", () => HealthCheckResult.Healthy(), ["live"])
            .AddCheck<DatabaseHealthCheck>("database");
    }

    public static void ConfigureForwardedHeaders(ForwardedHeadersOptions options, ReverseProxyOptions proxy)
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        if (proxy.TrustAll)
        {
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            return;
        }
        foreach (string address in proxy.KnownProxies)
            options.KnownProxies.Add(IPAddress.Parse(address));
        foreach (string network in proxy.KnownNetworks)
            options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
    }

    /// <summary>Logs settings that are fine on a developer's machine and dangerous on a public server.</summary>
    public static void WarnAboutUnsafeSettings(this WebApplication app)
    {
        if (app.Environment.IsDevelopment()) return;
        if (app.Services.GetRequiredService<IOptions<AuthOptions>>().Value.EnableDevLogin)
            app.Logger.LogWarning("Auth:EnableDevLogin is on: anyone can sign in as any player by typing a name. " +
                                  "Turn it off on a public server and use passwords or OAuth instead.");
    }

    /// <summary>Maps <c>/info</c>, <c>/health</c> (every check, including the database) and <c>/alive</c>.</summary>
    public static void MapSelfHostingEndpoints(this WebApplication app)
    {
        app.MapGet(InfoPath, (HttpContext context, IOptions<ServerOptions> server, IOptions<AuthOptions> auth) =>
        {
            string name = server.Value.Name is { Length: > 0 } configured ? configured : context.Request.Host.Host;
            string? motd = string.IsNullOrWhiteSpace(server.Value.Motd) ? null : server.Value.Motd;
            var passwords = auth.Value.Passwords;
            return new ServerInfoDto(name, motd, ServerVersion, OnlineProtocol.Version, passwords.Enabled, passwords.RegistrationOpen);
        });
        app.MapHealthChecks(HealthPath);
        app.MapHealthChecks(AlivePath, new HealthCheckOptions { Predicate = r => r.Tags.Contains("live") });
    }
}

/// <summary>Healthy when PostgreSQL answers.</summary>
internal sealed class DatabaseHealthCheck(IServiceScopeFactory scopes) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        try
        {
            return await scope.ServiceProvider.GetRequiredService<AcidBoyDb>().Database.CanConnectAsync(ct)
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("The database does not answer");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("The database does not answer", ex);
        }
    }
}
