using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using Microsoft.AspNetCore.SignalR.Client;

namespace AcidBoy.Online;

internal enum OnlineState { SignedOut, SigningIn, Connecting, Online, Offline }

/// <summary>
/// The emulator's side of AcidBoy Online: sign-in and tokens, the lobby hub connection, and a mirror
/// of the lobby (current channel or room, chat, friends, challenges) for the menus to show.
/// <para>
/// Everything public is used from the main thread. Network work runs on the thread pool and posts
/// its results back through <see cref="Poll"/>, so the state here only changes inside Poll or a
/// public method; <see cref="Version"/> counts those changes for screens that redraw lists.
/// </para>
/// </summary>
internal sealed class OnlineClient : IDisposable
{
    private readonly ConcurrentQueue<Action> _posted = new();
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly Lock _tokenLock = new();
    private readonly Func<HttpMessageHandler>? _handlerFactory;
    private readonly Func<Uri, CancellationToken, Task<WebSocket>>? _relayConnector;
    private readonly Action<HttpConnectionOptionsShim>? _hubOptions;
    private CancellationTokenSource _session = new();
    private HttpClient _http;
    private HubConnection? _hub;
    private string? _accessToken;
    private DateTimeOffset _accessExpires;
    private string? _refreshToken;
    private string? _roomPassword;
    /// <summary>Member events between the server's <see cref="LobbyClient.EnteringLobby"/> and
    /// <see cref="LobbyClient.LobbyEntered"/>, to apply on top of its member list; null when no join is under way.</summary>
    private List<Action>? _entering;
    /// <summary>Counts <see cref="LobbyClient.LobbyEntered"/> events shown. The join's reply can overtake them (SignalR
    /// handles replies apart from events), so a reply that finds its lobby already shown by one leaves it alone.</summary>
    private int _lobbiesEntered;
    /// <summary>Set by <see cref="LeaveLobby"/> until the next join: a join's late events must not bring the lobby back.</summary>
    private bool _leftLobby;
    private GameInfo? _game;

    /// <param name="server">Base URL of the AcidBoy server; null until the player adds one.</param>
    /// <param name="handlerFactory">Test hook: HTTP handler for every request (e.g. an in-memory server).</param>
    /// <param name="relayConnector">Test hook: opens the relay WebSocket.</param>
    /// <param name="hubOptions">Test hook: adjusts the hub transport.</param>
    public OnlineClient(Uri? server, Func<HttpMessageHandler>? handlerFactory = null,
        Func<Uri, CancellationToken, Task<WebSocket>>? relayConnector = null, Action<HttpConnectionOptionsShim>? hubOptions = null)
    {
        Server = server;
        _handlerFactory = handlerFactory;
        _relayConnector = relayConnector;
        _hubOptions = hubOptions;
        _http = CreateHttp();
    }

    /// <summary>The server in use; null until the player adds one.</summary>
    public Uri? Server { get; private set; }

    /// <summary>What the server said about itself (<c>/info</c>), once checked.</summary>
    public ServerInfoDto? Info { get; private set; }
    public OnlineState State { get; private set; } = OnlineState.SignedOut;
    public AccountDto? Account { get; private set; }
    /// <summary>Why the last sign-in or connection failed.</summary>
    public string? LastError { get; private set; }
    public bool IsOnline => State == OnlineState.Online;

    public IReadOnlyList<ProviderDto> Providers { get; private set; } = [];
    public IReadOnlyList<ChannelDto> Channels { get; private set; } = [];
    public LobbyDto? Lobby { get; private set; }
    public List<MemberDto> Members { get; } = [];
    public List<ChatMessageDto> Chat { get; } = [];
    public List<FriendDto> Friends { get; } = [];
    public List<ChallengeDto> IncomingChallenges { get; } = [];
    /// <summary>The challenge this player sent and is waiting on.</summary>
    public (Guid Id, AccountDto To)? OutgoingChallenge { get; private set; }
    public IReadOnlyList<MatchSummaryDto> History { get; private set; } = [];
    /// <summary>This player's W/L/D per game.</summary>
    public IReadOnlyList<PlayerRecordDto> Records { get; private set; } = [];
    /// <summary>Games that have a leaderboard.</summary>
    public IReadOnlyList<LeaderboardGameDto> LeaderboardGames { get; private set; } = [];

    /// <summary>Increases whenever anything shown in the menus changes.</summary>
    public int Version { get; private set; }

    /// <summary>A short message for the player (errors, challenges, friends coming online).</summary>
    public event Action<string>? Message;
    /// <summary>A line was added to <see cref="Chat"/>: a player's message or a join/leave notice.</summary>
    public event Action<ChatMessageDto>? ChatArrived;
    /// <summary>Someone challenged this player.</summary>
    public event Action<ChallengeDto>? ChallengeReceived;
    /// <summary>A friend invited this player to a private room.</summary>
    public event Action<RoomInviteDto>? RoomInviteReceived;
    /// <summary>Both players agreed to link: connect to the relay now.</summary>
    public event Action<MatchReadyDto>? MatchReady;
    /// <summary>The refresh token for a server changed (null after signing out): save it with that server.</summary>
    public event Action<Uri, string?>? RefreshTokenChanged;

    /// <summary>Runs the work that background tasks posted. Call every frame, even in menus.</summary>
    public void Poll()
    {
        while (_posted.TryDequeue(out var action)) action();
    }

    private void Post(Action action) => _posted.Enqueue(action);

    private void Changed() => Version++;

    // ------------------------------------------------------------------ sign-in

    /// <summary>
    /// Switches to another server (or to none). The current sign-in is left alone, not revoked: it
    /// stays saved with its server for switching back. With <paramref name="refreshToken"/>, signs
    /// in to the new server with it; otherwise loads its sign-in options.
    /// </summary>
    public void SetServer(Uri? server, string? refreshToken = null)
    {
        if (server != Server)
        {
            Disconnect();
            Server = server;
            _http.Dispose();
            _http = CreateHttp();
            Info = null;
            Providers = [];
            LastError = null;
            Changed();
        }
        if (server is null) return;
        if (refreshToken is not null) Resume(refreshToken);
        else if (State is OnlineState.SignedOut or OnlineState.Offline) LoadProviders();
    }

    /// <summary>Checks the server (<see cref="CheckServerAsync"/>) and fetches the sign-in options it offers.</summary>
    public void LoadProviders()
    {
        if (Server is null) return;
        Run(async ct =>
        {
            await CheckServerAsync(ct);
            var providers = await _http.GetFromJsonAsync<List<ProviderDto>>("auth/providers", ct) ?? [];
            Post(() =>
            {
                Providers = providers;
                Changed();
            });
        }, failed: error => FailSignIn(error));
    }

    /// <summary>
    /// Asks a server who it is, without switching to it: the "Add server" check. Reports the server's
    /// info, or why it can't be used, on the main thread.
    /// </summary>
    public void Probe(Uri server, Action<ServerInfoDto?, string?> done) => _ = Task.Run(async () =>
    {
        ServerInfoDto? info = null;
        string? error;
        try
        {
            using var http = CreateHttp(server);
            info = await FetchInfoAsync(http, CancellationToken.None);
            error = CompatibilityProblem(info);
        }
        catch (Exception ex)
        {
            error = DescribeProbeFailure(ex);
        }
        Post(() =>
        {
            done(error is null ? info : null, error);
            Changed();
        });
    });

    /// <summary>Why this app can't use a server, or null when the versions match.</summary>
    public static string? CompatibilityProblem(ServerInfoDto info)
    {
        if (info.ProtocolVersion == OnlineProtocol.Version) return null;
        return info.ProtocolVersion < OnlineProtocol.Version
            ? $"This server is older than this app (AcidBoy Online version {info.ProtocolVersion}, this app {OnlineProtocol.Version}); it needs updating"
            : $"This server is newer than this app (AcidBoy Online version {info.ProtocolVersion}, this app {OnlineProtocol.Version}); update AcidBoy";
    }

    private static async Task<ServerInfoDto> FetchInfoAsync(HttpClient http, CancellationToken ct)
    {
        using var response = await http.GetAsync(OnlineProtocol.InfoPath.TrimStart('/'), ct);
        if (response.StatusCode == HttpStatusCode.NotFound) throw new NotAnAcidBoyServerException();
        response.EnsureSuccessStatusCode();
        try
        {
            return await response.Content.ReadFromJsonAsync<ServerInfoDto>(ct) is { Name: not null } info ? info : throw new NotAnAcidBoyServerException();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException)
        {
            throw new NotAnAcidBoyServerException();
        }
    }

    /// <summary>Fetches <see cref="Info"/> and refuses a server this app can't talk to.</summary>
    private async Task CheckServerAsync(CancellationToken ct)
    {
        ServerInfoDto info;
        try
        {
            info = await FetchInfoAsync(_http, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new InvalidOperationException(DescribeProbeFailure(ex), ex);
        }
        Post(() =>
        {
            Info = info;
            Changed();
        });
        if (CompatibilityProblem(info) is { } problem) throw new InvalidOperationException(problem);
    }

    private static string DescribeProbeFailure(Exception ex) => ex switch
    {
        NotAnAcidBoyServerException => "No AcidBoy server answers at this address (or it is older than this app)",
        TaskCanceledException => "The server did not answer",
        HttpRequestException { StatusCode: { } status } => $"The server answered with an error ({(int)status})",
        HttpRequestException { InnerException: { } inner } => $"Could not reach the server: {inner.Message}",
        _ => $"Could not reach the server: {ex.Message}",
    };

    private sealed class NotAnAcidBoyServerException : Exception;

    /// <summary>
    /// An http(s) server address ("host", "host:port" or a full URL), or null if invalid. Without a
    /// scheme, a domain gets https (public servers sit behind HTTPS, and a first request over http
    /// would send passwords in the clear before any redirect); localhost, IP addresses and .local
    /// names, typical for a server on the local network, get http.
    /// </summary>
    public static Uri? ParseServerUrl(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (!text.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate("http://" + text, UriKind.Absolute, out var bare)) return null;
            bool local = bare.IsLoopback || bare.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6
                || bare.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase);
            text = (local ? "http://" : "https://") + text;
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || uri.Host.Length == 0)
            return null;
        // A trailing slash makes relative paths ("auth/dev") resolve under the server's base path.
        return uri.AbsolutePath.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");
    }

    /// <summary>
    /// Whether a password sent to this server would travel unencrypted over the internet: plain
    /// http to anything but this computer or the local network.
    /// </summary>
    public static bool IsInsecure(Uri server)
    {
        if (server.Scheme == Uri.UriSchemeHttps || server.IsLoopback) return false;
        if (server.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)) return false;
        if (!IPAddress.TryParse(server.Host.Trim('[', ']'), out var address)) return true;
        if (address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal) return false;
        byte[] b = address.MapToIPv4().GetAddressBytes();
        return address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && !address.IsIPv4MappedToIPv6
            || !(b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254));
    }

    /// <summary>Signs in through the browser with an OAuth provider.</summary>
    public void SignIn(string provider, IOAuthBrowser browser)
    {
        BeginSignIn();
        var ct = _session.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromMinutes(5));
                await CheckServerAsync(timeout.Token);
                var result = await browser.SignInAsync(RequireServer(), provider, timeout.Token);
                var response = await _http.PostAsJsonAsync("auth/token", new TokenRequest(result.Code, result.CodeVerifier), timeout.Token);
                await CompleteSignInAsync(response, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                FailSignIn(ex is OperationCanceledException ? "Sign-in timed out" : Describe(ex));
            }
            catch (Exception) { } // canceled by the player
        }, ct);
    }

    /// <summary>Name-only sign-in, offered only by development servers.</summary>
    public void SignInDev(string name)
    {
        BeginSignIn();
        var ct = _session.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await CheckServerAsync(ct);
                await CompleteSignInAsync(await _http.PostAsJsonAsync("auth/dev", new DevLoginRequest(name), ct), ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                FailSignIn(Describe(ex));
            }
            catch (Exception) { }
        }, ct);
    }

    /// <summary>Signs in with a username and password kept by the server.</summary>
    public void SignInPassword(string userName, string password) => PasswordSignIn("auth/password/login", userName, password);

    /// <summary>Creates a password account on the server and signs in to it.</summary>
    public void Register(string userName, string password) => PasswordSignIn("auth/password/register", userName, password);

    private void PasswordSignIn(string path, string userName, string password)
    {
        BeginSignIn();
        var ct = _session.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await CheckServerAsync(ct);
                var response = await _http.PostAsJsonAsync(path, new PasswordSignInRequest(userName, password), ct);
                if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound)
                    throw new HttpRequestException(await ErrorMessageAsync(response, ct)); // wrong password, name taken, ...
                await CompleteSignInAsync(response, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                FailSignIn(Describe(ex));
            }
            catch (Exception) { }
        }, ct);
    }

    /// <summary>Changes the signed-in player's password; reports null on success or the server's reason.</summary>
    public void ChangePassword(string current, string replacement, Action<string?> done) => Run(async ct =>
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "auth/password/change")
        {
            Content = JsonContent.Create(new PasswordChangeRequest(current, replacement)),
        };
        using var response = await SendAsync(request, ct);
        string? error = response.IsSuccessStatusCode ? null
            : response.StatusCode == HttpStatusCode.NotFound ? "This server has no password accounts"
            : await ErrorMessageAsync(response, ct);
        Post(() => done(error));
    }, failed: error => done(error));

    /// <summary>Signs in again with a saved refresh token (at startup).</summary>
    public void Resume(string refreshToken)
    {
        BeginSignIn();
        var ct = _session.Token;
        var server = RequireServer();
        _ = Task.Run(async () =>
        {
            try
            {
                await CheckServerAsync(ct);
                var response = await _http.PostAsJsonAsync("auth/refresh", new RefreshRequest(refreshToken), ct);
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    string error = response.StatusCode == HttpStatusCode.Forbidden
                        ? await ErrorMessageAsync(response, ct) : "Your sign-in expired; please sign in again";
                    Post(() =>
                    {
                        State = OnlineState.SignedOut;
                        LastError = error;
                        if (response.StatusCode == HttpStatusCode.Forbidden) Message?.Invoke(error);
                        RefreshTokenChanged?.Invoke(server, null);
                        Changed();
                    });
                    return;
                }
                await CompleteSignInAsync(response, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Keep the token: the server may just be down. "Reconnect" tries again.
                lock (_tokenLock) _refreshToken = refreshToken;
                FailSignIn(Describe(ex), OnlineState.Offline);
            }
            catch (Exception) { }
        }, ct);
    }

    /// <summary>Tries the hub connection again after it was lost.</summary>
    public void Reconnect()
    {
        string? refresh;
        lock (_tokenLock) refresh = _refreshToken;
        if (refresh is not null) Resume(refresh);
    }

    public void CancelSignIn()
    {
        if (State is OnlineState.SigningIn or OnlineState.Connecting) SignOut(revoke: false);
    }

    /// <summary>Signs out of the current server: the saved sign-in is forgotten and, with <paramref name="revoke"/>, ended on the server.</summary>
    public void SignOut(bool revoke = true)
    {
        bool wasSignedIn = Account is not null;
        string? refresh = Disconnect();
        if (revoke && refresh is not null && Server is { } server)
        {
            // Its own client: switching servers disposes _http while this is still on its way.
            var http = CreateHttp(server);
            _ = Task.Run(async () =>
            {
                try
                {
                    await http.PostAsJsonAsync("auth/logout", new RefreshRequest(refresh));
                }
                catch (Exception) { } // the token expires on its own
                finally
                {
                    http.Dispose();
                }
            });
        }
        if ((wasSignedIn || refresh is not null) && Server is { } current) RefreshTokenChanged?.Invoke(current, null);
    }

    /// <summary>Drops the connection and tokens without forgetting the saved sign-in; returns the refresh token it had.</summary>
    private string? Disconnect()
    {
        string? refresh;
        lock (_tokenLock)
        {
            refresh = _refreshToken;
            _refreshToken = _accessToken = null;
        }
        _session.Cancel();
        _session = new CancellationTokenSource();
        var hub = _hub;
        _hub = null;
        if (hub is not null) _ = hub.DisposeAsync().AsTask();
        State = OnlineState.SignedOut;
        Account = null;
        ClearLobbyState();
        Friends.Clear();
        History = [];
        Changed();
        return refresh;
    }

    private void BeginSignIn()
    {
        Disconnect();
        State = OnlineState.SigningIn;
        LastError = null;
        Changed();
    }

    private void FailSignIn(string error, OnlineState state = OnlineState.SignedOut) => Post(() =>
    {
        State = state;
        LastError = error;
        Message?.Invoke(error);
        Changed();
    });

    private async Task CompleteSignInAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(response.StatusCode switch
            {
                HttpStatusCode.NotFound => "This server does not offer that sign-in",
                HttpStatusCode.Forbidden => await ErrorMessageAsync(response, ct), // e.g. banned, with the reason
                _ => $"Sign-in failed ({(int)response.StatusCode})",
            });
        var tokens = (await response.Content.ReadFromJsonAsync<TokenResponse>(ct))!;
        StoreTokens(tokens);
        Post(() =>
        {
            Account = tokens.Account;
            State = OnlineState.Connecting;
            Changed();
        });
        await ConnectHubAsync(ct);
    }

    /// <summary>The server's explanation in a refused response (<see cref="ErrorResponse"/>), or a generic one.</summary>
    private static async Task<string> ErrorMessageAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            if (await response.Content.ReadFromJsonAsync<ErrorResponse>(ct) is { Error.Length: > 0 } body) return body.Error;
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException) { }
        return $"The server refused the request ({(int)response.StatusCode})";
    }

    private void StoreTokens(TokenResponse tokens)
    {
        lock (_tokenLock)
        {
            _accessToken = tokens.AccessToken;
            _accessExpires = tokens.AccessTokenExpires;
            _refreshToken = tokens.RefreshToken;
        }
        var server = Server;
        if (server is not null) Post(() => RefreshTokenChanged?.Invoke(server, tokens.RefreshToken));
    }

    /// <summary>A valid access token, refreshed when it is about to expire.</summary>
    private async Task<string> AccessTokenAsync(CancellationToken ct)
    {
        lock (_tokenLock)
            if (_accessToken is not null && _accessExpires - DateTimeOffset.UtcNow > TimeSpan.FromMinutes(1))
                return _accessToken;

        await _refreshLock.WaitAsync(ct);
        try
        {
            string? refresh;
            lock (_tokenLock)
            {
                if (_accessToken is not null && _accessExpires - DateTimeOffset.UtcNow > TimeSpan.FromMinutes(1))
                    return _accessToken;
                refresh = _refreshToken;
            }
            if (refresh is null) throw new InvalidOperationException("Not signed in");
            var response = await _http.PostAsJsonAsync("auth/refresh", new RefreshRequest(refresh), ct);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                string error = response.StatusCode == HttpStatusCode.Forbidden
                    ? await ErrorMessageAsync(response, ct) : "Your sign-in expired; please sign in again";
                Post(() =>
                {
                    SignOut(revoke: false);
                    LastError = error;
                    Message?.Invoke(error);
                });
                throw new InvalidOperationException(error);
            }
            response.EnsureSuccessStatusCode();
            var tokens = (await response.Content.ReadFromJsonAsync<TokenResponse>(ct))!;
            StoreTokens(tokens);
            return tokens.AccessToken;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    // ------------------------------------------------------------------ hub

    /// <summary>Lets tests pick the SignalR transport without referencing it from the emulator.</summary>
    internal sealed class HttpConnectionOptionsShim(Microsoft.AspNetCore.Http.Connections.Client.HttpConnectionOptions options)
    {
        public Microsoft.AspNetCore.Http.Connections.Client.HttpConnectionOptions Options { get; } = options;
    }

    private async Task ConnectHubAsync(CancellationToken ct)
    {
        var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(RequireServer(), LobbyServer.Path.TrimStart('/')), o =>
            {
                o.AccessTokenProvider = async () => await AccessTokenAsync(CancellationToken.None);
                if (_handlerFactory is not null) o.HttpMessageHandlerFactory = _ => _handlerFactory();
                _hubOptions?.Invoke(new HttpConnectionOptionsShim(o));
            })
            .WithAutomaticReconnect()
            .Build();

        hub.On<string>(LobbyClient.EnteringLobby, _ => Post(() => _entering = []));
        hub.On<LobbyDto>(LobbyClient.LobbyEntered, lobby => Post(() =>
        {
            // Joins and leaves that came after EnteringLobby, in the order they happened, on top of the member list
            // (applying one the list already has changes nothing).
            var crossed = _entering;
            _entering = null;
            if (_leftLobby) return;
            _lobbiesEntered++;
            if (lobby.Target != Lobby?.Target) _roomPassword = null; // the join's reply sets it
            ShowLobby(lobby);
            crossed?.ForEach(apply => apply());
            Changed();
        }));
        hub.On<MemberDto>(LobbyClient.MemberJoined, m => PostMemberEvent(() =>
        {
            if (Members.All(x => x.AccountId != m.AccountId)) AddNotice($"{m.DisplayName} joined");
            UpsertMember(m);
        }));
        hub.On<MemberDto>(LobbyClient.MemberUpdated, m => PostMemberEvent(() => UpsertMember(m)));
        hub.On<Guid>(LobbyClient.MemberLeft, id => PostMemberEvent(() =>
        {
            if (Members.Find(m => m.AccountId == id) is { } member) AddNotice($"{member.DisplayName} left");
            Members.RemoveAll(m => m.AccountId == id);
            Changed();
        }));
        hub.On<ChatMessageDto>(LobbyClient.Chat, message => Post(() =>
        {
            if (message.Target != Lobby?.Target) return;
            AddChat(message);
        }));
        hub.On<ChallengeDto>(LobbyClient.ChallengeReceived, challenge => Post(() =>
        {
            IncomingChallenges.Add(challenge);
            Changed();
            ChallengeReceived?.Invoke(challenge);
        }));
        hub.On<Guid, string>(LobbyClient.ChallengeClosed, (id, reason) => Post(() =>
        {
            bool mine = OutgoingChallenge?.Id == id;
            if (mine) OutgoingChallenge = null;
            int removed = IncomingChallenges.RemoveAll(c => c.ChallengeId == id);
            if (mine || removed > 0) Message?.Invoke(reason);
            Changed();
        }));
        hub.On<MatchReadyDto>(LobbyClient.MatchReady, ready => Post(() =>
        {
            OutgoingChallenge = null;
            IncomingChallenges.Clear();
            Changed();
            MatchReady?.Invoke(ready);
        }));
        hub.On<PresenceDto>(LobbyClient.PresenceChanged, presence => Post(() =>
        {
            int index = Friends.FindIndex(f => f.Account.Id == presence.AccountId);
            if (index < 0) return;
            var friend = Friends[index];
            if (friend.Presence == PresenceStatus.Offline && presence.Status != PresenceStatus.Offline)
                Message?.Invoke($"{friend.Account.DisplayName} is online");
            Friends[index] = friend with { Presence = presence.Status };
            Changed();
        }));
        hub.On<FriendDto>(LobbyClient.FriendUpdated, friend => Post(() =>
        {
            int index = Friends.FindIndex(f => f.Account.Id == friend.Account.Id);
            if (index >= 0) Friends[index] = friend;
            else Friends.Add(friend);
            if (friend.Status == FriendshipStatus.Pending && friend.Incoming) Message?.Invoke($"{friend.Account.DisplayName} sent you a friend request");
            else if (friend.Status == FriendshipStatus.Accepted) Message?.Invoke($"You and {friend.Account.DisplayName} are now friends");
            Changed();
        }));
        hub.On<RoomInviteDto>(LobbyClient.RoomInvite, invite => Post(() => RoomInviteReceived?.Invoke(invite)));
        // Moderator and server messages (kicked, muted, banned, channel closed) are shown as toasts.
        hub.On<string>(LobbyClient.Notice, text => Post(() =>
        {
            Message?.Invoke(text);
            Changed();
        }));

        hub.Reconnecting += _ =>
        {
            Post(() =>
            {
                if (_hub != hub) return;
                _entering = null; // a join under way is lost with the connection
                State = OnlineState.Connecting;
                Changed();
            });
            return Task.CompletedTask;
        };
        hub.Reconnected += _ =>
        {
            Post(() =>
            {
                if (_hub != hub) return;
                State = OnlineState.Online;
                Changed();
                RestoreAfterReconnect();
            });
            return Task.CompletedTask;
        };
        hub.Closed += error =>
        {
            Post(() =>
            {
                if (_hub != hub) return;
                _hub = null;
                State = OnlineState.Offline;
                LastError = "Lost the connection to the server";
                ClearLobbyState();
                Message?.Invoke(LastError);
                Changed();
            });
            return Task.CompletedTask;
        };

        await hub.StartAsync(ct);
        Post(() =>
        {
            if (ct.IsCancellationRequested)
            {
                _ = hub.DisposeAsync().AsTask();
                return;
            }
            _hub = hub;
            State = OnlineState.Online;
            LastError = null;
            Changed();
            Message?.Invoke($"Online as {Account?.DisplayName}");
            if (_game is not null) Invoke(LobbyServer.SetGame, _game);
            LoadFriends();
        });
    }

    /// <summary>After a dropped connection the server has forgotten our lobby; join it again.</summary>
    private void RestoreAfterReconnect()
    {
        Invoke(LobbyServer.SetGame, _game);
        if (Lobby is not { } lobby) return;
        if (lobby.InviteCode is { } code) JoinRoom(code, _roomPassword);
        else if (lobby.Target.StartsWith("channel:", StringComparison.Ordinal)) JoinChannel(lobby.Target["channel:".Length..]);
    }

    // ------------------------------------------------------------------ lobby

    /// <summary>Tells the server (and the players in the lobby) which game is loaded.</summary>
    public void SetGame(GameInfo? game)
    {
        _game = game;
        if (IsOnline) Invoke(LobbyServer.SetGame, game);
    }

    public void LoadChannels() => Hub(async (hub, ct) =>
    {
        var channels = await hub.InvokeAsync<List<ChannelDto>>(LobbyServer.ListChannels, ct);
        Post(() =>
        {
            Channels = channels;
            Changed();
        });
    });

    public void JoinChannel(string id, Action? joined = null) => EnterLobby(
        (hub, ct) => hub.InvokeAsync<LobbyDto>(LobbyServer.JoinChannel, id, ct), null, joined);

    public void CreateRoom(string? password, Action? joined = null) => EnterLobby(
        (hub, ct) => hub.InvokeAsync<LobbyDto>(LobbyServer.CreateRoom, string.IsNullOrEmpty(password) ? null : password, ct), password, joined);

    public void JoinRoom(string code, string? password, Action? joined = null, Action<string>? failed = null) => EnterLobby(
        (hub, ct) => hub.InvokeAsync<LobbyDto>(LobbyServer.JoinRoom, code, string.IsNullOrEmpty(password) ? null : password, ct), password, joined, failed);

    private void EnterLobby(Func<HubConnection, CancellationToken, Task<LobbyDto>> enter, string? password, Action? joined, Action<string>? failed = null)
    {
        _leftLobby = false;
        int entered = _lobbiesEntered;
        Hub(async (hub, ct) =>
        {
            var lobby = await enter(hub, ct);
            Post(() =>
            {
                // Servers that send LobbyEntered show the lobby through it, with the member events since on top; the
                // reply shows it only when it came first (the event follows) or the server sends none.
                if (_lobbiesEntered == entered || Lobby?.Target != lobby.Target) ShowLobby(lobby);
                _roomPassword = lobby.InviteCode is null ? null : password;
                Changed();
                joined?.Invoke();
            });
        }, failed);
    }

    private void ShowLobby(LobbyDto lobby)
    {
        Lobby = lobby;
        Members.Clear();
        Members.AddRange(lobby.Members);
        Chat.Clear();
        Chat.AddRange(lobby.RecentChat);
    }

    public void LeaveLobby()
    {
        _leftLobby = true;
        ClearLobbyState();
        Changed();
        Invoke(LobbyServer.LeaveLobby);
    }

    public void SendChat(string text) => Invoke(LobbyServer.SendChat, text);

    public void Challenge(AccountDto player) => Hub(async (hub, ct) =>
    {
        var id = await hub.InvokeAsync<Guid>(LobbyServer.Challenge, player.Id, ct);
        Post(() =>
        {
            OutgoingChallenge = (id, player);
            Message?.Invoke($"Challenged {player.DisplayName}; waiting for an answer");
            Changed();
        });
    });

    public void CancelChallenge()
    {
        if (OutgoingChallenge is not { } challenge) return;
        OutgoingChallenge = null;
        Changed();
        Invoke(LobbyServer.CancelChallenge, challenge.Id);
    }

    public void RespondToChallenge(ChallengeDto challenge, bool accept)
    {
        IncomingChallenges.RemoveAll(c => c.ChallengeId == challenge.ChallengeId);
        Changed();
        Invoke(LobbyServer.RespondToChallenge, challenge.ChallengeId, accept);
    }

    public void InviteToRoom(AccountDto friend) => Hub(async (hub, ct) =>
    {
        await hub.InvokeAsync(LobbyServer.InviteToRoom, friend.Id, ct);
        Post(() => Message?.Invoke($"Invited {friend.DisplayName}"));
    });

    /// <summary>Chat lines from <see cref="Guid.Empty"/> are notices (joins, leaves), not player messages.</summary>
    public static bool IsNotice(ChatMessageDto line) => line.FromId == Guid.Empty;

    private void AddNotice(string text)
    {
        if (Lobby is { } lobby) AddChat(new ChatMessageDto(lobby.Target, Guid.Empty, "", text, DateTimeOffset.Now));
    }

    private void AddChat(ChatMessageDto line)
    {
        Chat.Add(line);
        if (Chat.Count > LobbyLimits.RecentChatCount * 2) Chat.RemoveAt(0);
        Changed();
        ChatArrived?.Invoke(line);
    }

    private void UpsertMember(MemberDto member)
    {
        int index = Members.FindIndex(m => m.AccountId == member.AccountId);
        if (index >= 0) Members[index] = member;
        else if (Lobby is not null) Members.Add(member);
        Changed();
    }

    /// <summary>Applies a lobby member event on the main thread, or keeps it for the lobby of a join under way (<see cref="LobbyClient.LobbyEntered"/>).</summary>
    private void PostMemberEvent(Action apply) => Post(() =>
    {
        if (_entering is { } pending) pending.Add(apply);
        else apply();
    });

    private void ClearLobbyState()
    {
        _entering = null;
        Lobby = null;
        _roomPassword = null;
        Members.Clear();
        Chat.Clear();
        IncomingChallenges.Clear();
        OutgoingChallenge = null;
    }

    // ------------------------------------------------------------------ friends & history

    public void LoadFriends() => Api(async ct =>
    {
        var friends = await GetAsync<List<FriendDto>>("me/friends", ct);
        Post(() =>
        {
            Friends.Clear();
            Friends.AddRange(friends);
            Changed();
        });
    });

    /// <summary>Sends a friend request, or accepts theirs.</summary>
    public void AddFriend(AccountDto player) => Api(async ct =>
    {
        var response = await SendAsync(HttpMethod.Post, $"me/friends/{player.Id}", ct);
        response.EnsureSuccessStatusCode();
        string outcome = (await response.Content.ReadFromJsonAsync<string>(ct)) ?? "";
        Post(() => Message?.Invoke(outcome switch
        {
            "Accepted" or "AlreadyFriends" => $"You and {player.DisplayName} are friends",
            _ => $"Friend request sent to {player.DisplayName}",
        }));
        await LoadFriendsNowAsync(ct);
    });

    /// <summary>Removes a friend, declines their request or withdraws ours.</summary>
    public void RemoveFriend(AccountDto player) => Api(async ct =>
    {
        await SendAsync(HttpMethod.Delete, $"me/friends/{player.Id}", ct);
        await LoadFriendsNowAsync(ct);
    });

    private async Task LoadFriendsNowAsync(CancellationToken ct)
    {
        var friends = await GetAsync<List<FriendDto>>("me/friends", ct);
        Post(() =>
        {
            Friends.Clear();
            Friends.AddRange(friends);
            Changed();
        });
    }

    public void SearchPlayers(string name, Action<IReadOnlyList<AccountDto>> found) => Api(async ct =>
    {
        var players = await GetAsync<List<AccountDto>>($"accounts?name={Uri.EscapeDataString(name)}", ct);
        Post(() => found(players));
    });

    public void LoadHistory() => Api(async ct =>
    {
        var history = await GetAsync<List<MatchSummaryDto>>("me/matches", ct);
        Post(() =>
        {
            History = history;
            Changed();
        });
    });

    /// <summary>Loads one match in full (results, who ended it) and hands it to <paramref name="loaded"/>.</summary>
    public void LoadMatch(Guid matchId, Action<MatchDetailDto> loaded) => Api(async ct =>
    {
        var detail = await GetAsync<MatchDetailDto>($"me/matches/{matchId}", ct);
        Post(() => loaded(detail));
    });

    public void LoadRecords() => Api(async ct =>
    {
        var records = await GetAsync<List<PlayerRecordDto>>("me/records", ct);
        Post(() =>
        {
            Records = records;
            Changed();
        });
    });

    public void LoadLeaderboardGames() => Api(async ct =>
    {
        var games = await GetAsync<List<LeaderboardGameDto>>("leaderboards", ct);
        Post(() =>
        {
            LeaderboardGames = games;
            Changed();
        });
    });

    public void LoadLeaderboard(string gameKey, Action<LeaderboardDto> loaded) => Api(async ct =>
    {
        var board = await GetAsync<LeaderboardDto>($"leaderboards/{Uri.EscapeDataString(gameKey)}?top=20", ct);
        Post(() => loaded(board));
    });

    /// <summary>Reports a game event seen by this emulator during a match (e.g. a finished trade).</summary>
    public void ReportResult(Guid matchId, ReportResultRequest report) => Api(async ct =>
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"matches/{matchId}/results") { Content = JsonContent.Create(report) };
        var response = await SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            // Both players may create the result row at the same moment; one retry settles it.
            await Task.Delay(200, ct);
            using var retry = new HttpRequestMessage(HttpMethod.Post, $"matches/{matchId}/results") { Content = JsonContent.Create(report) };
            await SendAsync(retry, ct);
        }
    }, quiet: true);

    // ------------------------------------------------------------------ relay

    /// <summary>Opens the relayed link-cable connection for a match (used by <see cref="NetworkLink.Connect"/>).</summary>
    public async Task<Stream> OpenRelayAsync(MatchReadyDto ready, CancellationToken ct)
    {
        var builder = new UriBuilder(new Uri(RequireServer(), $"relay/{ready.MatchId}"))
        {
            Query = "ticket=" + Uri.EscapeDataString(ready.RelayTicket),
        };
        WebSocket socket;
        if (_relayConnector is not null)
        {
            socket = await _relayConnector(builder.Uri, ct);
        }
        else
        {
            builder.Scheme = builder.Scheme == Uri.UriSchemeHttps ? "wss" : "ws";
            var client = new ClientWebSocket();
            client.Options.KeepAliveInterval = TimeSpan.FromSeconds(10);
            client.Options.KeepAliveTimeout = TimeSpan.FromSeconds(20); // notice a server that vanished
            try
            {
                await client.ConnectAsync(builder.Uri, ct);
            }
            catch
            {
                client.Dispose();
                throw;
            }
            socket = client;
        }
        return WebSocketStream.Create(socket, WebSocketMessageType.Binary, TimeSpan.FromSeconds(2));
    }

    // ------------------------------------------------------------------ plumbing

    private HttpClient CreateHttp(Uri? server = null) =>
        new(_handlerFactory?.Invoke() ?? new SocketsHttpHandler(), disposeHandler: true)
        {
            BaseAddress = server ?? Server,
            Timeout = TimeSpan.FromSeconds(20),
        };

    private Uri RequireServer() => Server ?? throw new InvalidOperationException("Add a server first (Online > Servers)");

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        return await SendAsync(request, ct);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AccessTokenAsync(ct));
        return await _http.SendAsync(request, ct);
    }

    private async Task<T> GetAsync<T>(string url, CancellationToken ct)
    {
        var response = await SendAsync(HttpMethod.Get, url, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(ct))!;
    }

    /// <summary>Runs background work for the current session; failures become a message.</summary>
    private void Run(Func<CancellationToken, Task> work, string? errorPrefix = null, Action<string>? failed = null, bool quiet = false)
    {
        var ct = _session.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await work(ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                string error = errorPrefix is null ? Describe(ex) : $"{errorPrefix}: {Describe(ex)}";
                if (quiet) return;
                Post(() =>
                {
                    if (failed is not null) failed(error);
                    else Message?.Invoke(error);
                });
            }
            catch (Exception) { } // canceled: signed out meanwhile
        }, ct);
    }

    private void Api(Func<CancellationToken, Task> work, bool quiet = false)
    {
        if (Account is null) return;
        Run(work, quiet: quiet);
    }

    private void Hub(Func<HubConnection, CancellationToken, Task> work, Action<string>? failed = null)
    {
        if (_hub is not { } hub || !IsOnline)
        {
            Message?.Invoke("Not connected to the server");
            return;
        }
        Run(ct => work(hub, ct), failed: failed);
    }

    private void Invoke(string method, params object?[] args) => Hub((hub, ct) => hub.InvokeCoreAsync(method, args, ct));

    /// <summary>Turns exceptions into short messages; hub errors already carry one for the player.</summary>
    public static string Describe(Exception ex) => ex switch
    {
        // "An unexpected error occurred invoking 'X' on the server. HubException: <the server's text>"
        Microsoft.AspNetCore.SignalR.HubException hub when hub.Message.IndexOf("HubException: ", StringComparison.Ordinal) is var i and >= 0
            => hub.Message[(i + "HubException: ".Length)..],
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } => "Not found",
        HttpRequestException { StatusCode: null, InnerException: { } inner } => inner.Message,
        TaskCanceledException => "The server did not answer",
        _ => ex.Message,
    };

    public void Dispose()
    {
        _session.Cancel();
        if (_hub is { } hub) hub.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
        _http.Dispose();
    }
}
