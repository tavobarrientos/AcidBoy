using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Threading.Channels;
using AcidBoy.Online;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Testcontainers.PostgreSql;

namespace AcidBoy.Server.Tests;

/// <summary>A test that needs Docker (for PostgreSQL); skipped when Docker is not running.</summary>
public sealed class DockerFactAttribute : FactAttribute
{
    private static readonly Lazy<bool> Available = new(() =>
    {
        try
        {
            using var docker = Process.Start(new ProcessStartInfo("docker", "info")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            });
            if (docker is null) return false;
            docker.StandardOutput.ReadToEndAsync();
            docker.StandardError.ReadToEndAsync();
            return docker.WaitForExit(15_000) && docker.ExitCode == 0;
        }
        catch (Exception)
        {
            return false;
        }
    });

    public DockerFactAttribute()
    {
        if (!Available.Value) Skip = "Docker is not available";
    }
}

[CollectionDefinition(Name)]
public sealed class ServerCollection : ICollectionFixture<ServerFixture>
{
    public const string Name = "server";
}

/// <summary>One PostgreSQL container and one in-memory AcidBoy server shared by the integration tests.</summary>
public sealed class ServerFixture : IAsyncLifetime
{
    /// <summary>Promoted to Admin by configuration (Admin:Bootstrap).</summary>
    public const string BootstrapIdentity = "github:bootstrap-test-1";
    /// <summary>A password account name that is a bootstrap Admin (it may register even when registration is closed).</summary>
    public const string BootstrapUserName = "bootstrap-boss";
    public const string SigningKey = "dGVzdC1zaWduaW5nLWtleS10ZXN0LXNpZ25pbmcta2V5LTEyMzQ1Njc4OTA=";
    private PostgreSqlContainer? _db;
    private WebApplicationFactory<Program>? _factory;
    private WebApplicationFactory<Program>? _passwords, _closedPasswords;

    public WebApplicationFactory<Program> Factory => _factory ?? throw new InvalidOperationException("Docker is not available");

    public async Task InitializeAsync()
    {
        if (new DockerFactAttribute().Skip is not null) return;
        _db = new PostgreSqlBuilder("postgres:17").Build();
        await _db.StartAsync();
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.UseEnvironment("Testing");
            web.UseSetting("ConnectionStrings:AcidBoy", _db.GetConnectionString());
            web.UseSetting("Auth:SigningKey", SigningKey);
            web.UseSetting("Auth:EnableDevLogin", "true");
            web.UseSetting("Relay:WaitForPartner", "00:00:03");
            web.UseSetting("Admin:Bootstrap:0", BootstrapIdentity);
            web.UseSetting("Admin:Bootstrap:1", $"local:{BootstrapUserName}");
            web.UseSetting("Auth:Passwords:RequestsPerMinute", "100000"); // every test request comes from one address
            web.ConfigureTestServices(TestAdminHandler.Register);
        });
        _factory.CreateClient().Dispose(); // starts the server and runs the migrations
    }

    /// <summary>The same server and database with password accounts on and open registration.</summary>
    public WebApplicationFactory<Program> PasswordServer => _passwords ??= Factory.WithWebHostBuilder(web =>
        web.UseSetting("Auth:Passwords:Enabled", "true"));

    /// <summary>Password accounts on, registration closed (staff create accounts).</summary>
    public WebApplicationFactory<Program> ClosedPasswordServer => _closedPasswords ??= Factory.WithWebHostBuilder(web =>
    {
        web.UseSetting("Auth:Passwords:Enabled", "true");
        web.UseSetting("Auth:Passwords:Registration", "Closed");
    });

    public async Task DisposeAsync()
    {
        if (_passwords is not null) await _passwords.DisposeAsync();
        if (_closedPasswords is not null) await _closedPasswords.DisposeAsync();
        if (_factory is not null) await _factory.DisposeAsync();
        if (_db is not null) await _db.DisposeAsync();
    }

    /// <summary>Signs in with the dev login; names are made unique per call so tests don't share accounts.</summary>
    public async Task<TestPlayer> SignInAsync(string name)
    {
        var http = Factory.CreateClient();
        var response = await http.PostAsJsonAsync("/auth/dev", new DevLoginRequest($"{name}-{Guid.NewGuid():N}"[..24]));
        response.EnsureSuccessStatusCode();
        var tokens = (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        return new TestPlayer(this, http, tokens);
    }

    public async Task<WebSocket> ConnectRelayAsync(Guid matchId, string ticket, CancellationToken ct = default) =>
        await Factory.Server.CreateWebSocketClient()
            .ConnectAsync(new Uri(Factory.Server.BaseAddress, $"relay/{matchId}?ticket={Uri.EscapeDataString(ticket)}"), ct);
}

/// <summary>A signed-in player with an HTTP client and (once connected) a lobby hub connection that records every event.</summary>
public sealed class TestPlayer(ServerFixture server, HttpClient http, TokenResponse tokens) : IAsyncDisposable
{
    private readonly Dictionary<string, Channel<object?[]>> _events = [];

    public HttpClient Http { get; } = http;
    public TokenResponse Tokens { get; } = tokens;
    public AccountDto Account => Tokens.Account;
    public Guid Id => Account.Id;
    private HubConnection? _hub;
    public HubConnection Hub => _hub ?? throw new InvalidOperationException("Call ConnectAsync first");

    public async Task<HubConnection> ConnectAsync()
    {
        var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(server.Factory.Server.BaseAddress, LobbyServer.Path.TrimStart('/')), o =>
            {
                o.Transports = HttpTransportType.LongPolling; // TestServer has no real sockets
                o.HttpMessageHandlerFactory = _ => server.Factory.Server.CreateHandler();
                o.AccessTokenProvider = () => Task.FromResult<string?>(Tokens.AccessToken);
            })
            .Build();
        foreach (var method in typeof(LobbyClient).GetFields().Select(f => (string)f.GetValue(null)!))
        {
            var channel = Channel.CreateUnbounded<object?[]>();
            _events[method] = channel;
            var types = method switch
            {
                LobbyClient.MemberJoined or LobbyClient.MemberUpdated => [typeof(MemberDto)],
                LobbyClient.MemberLeft => [typeof(Guid)],
                LobbyClient.Chat => [typeof(ChatMessageDto)],
                LobbyClient.ChallengeReceived => [typeof(ChallengeDto)],
                LobbyClient.ChallengeClosed => [typeof(Guid), typeof(string)],
                LobbyClient.MatchReady => [typeof(MatchReadyDto)],
                LobbyClient.PresenceChanged => [typeof(PresenceDto)],
                LobbyClient.FriendUpdated => [typeof(FriendDto)],
                LobbyClient.RoomInvite => [typeof(RoomInviteDto)],
                LobbyClient.Notice or LobbyClient.EnteringLobby => [typeof(string)],
                LobbyClient.LobbyEntered => [typeof(LobbyDto)],
                _ => Type.EmptyTypes,
            };
            hub.On(method, types, args =>
            {
                channel.Writer.TryWrite(args);
                return Task.CompletedTask;
            });
        }
        await hub.StartAsync();
        _hub = hub;
        return hub;
    }

    /// <summary>Waits for the next <paramref name="method"/> event matching <paramref name="where"/>, skipping others.</summary>
    public async Task<T> NextAsync<T>(string method, Func<T, bool>? where = null, int timeoutMs = 10_000)
    {
        using var timeout = new CancellationTokenSource(timeoutMs);
        while (true)
        {
            object?[] args;
            try
            {
                args = await _events[method].Reader.ReadAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException($"{Account.DisplayName} did not receive {method}");
            }
            var value = (T)args[0]!;
            if (where is null || where(value)) return value;
        }
    }

    public async Task<object?[]> NextRawAsync(string method, int timeoutMs = 10_000)
    {
        using var timeout = new CancellationTokenSource(timeoutMs);
        return await _events[method].Reader.ReadAsync(timeout.Token);
    }

    public async ValueTask DisposeAsync()
    {
        if (_hub is not null) await _hub.DisposeAsync();
        Http.Dispose();
    }
}
