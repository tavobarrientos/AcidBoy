using AcidBoy.Online;

namespace AcidBoy.Mobile.Game.Online;

/// <summary>
/// AcidBoy Online for the whole app: one <see cref="OnlineClient"/>, its saved servers (<see cref="MobileSettings.OnlineServers"/>)
/// and their sign-ins, kept in <see cref="SecureStorage"/> (the Android Keystore, the iOS Keychain). It polls the client on
/// the main thread, so everything here, the client included, is used from the main thread only.
/// <para>
/// Nothing is torn down when the app goes to the background: a browser sign-in sends it there, and dropping the
/// connection would cancel the sign-in. The lobby connection reconnects by itself after a short gap; after a long one
/// (the system closed the socket) <see cref="OnResumed"/> signs in again.
/// </para>
/// </summary>
internal sealed class OnlineService
{
    private const string TokenKeyPrefix = "online-token:";
    private readonly IDispatcherTimer _timer;

    public OnlineService(IDispatcher dispatcher)
    {
        var current = CurrentServer;
        Client = new OnlineClient(current is null ? null : new Uri(current.Url));
        Client.RefreshTokenChanged += (server, token) => _ = SaveTokenAsync(server, token);
        Client.Message += Notify;
        Client.ChatArrived += line =>
        {
            if (Unread.Add(line, Client.Account?.Id)) UnreadArrived?.Invoke(line);
        };

        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(33);
        _timer.Tick += (_, _) => Client.Poll();
        _timer.Start();

        if (current is not null) _ = ResumeAsync(new Uri(current.Url));
    }

    public OnlineClient Client { get; }

    /// <summary>Lobby messages the player hasn't seen: <see cref="Pages.ChatPage"/> opens and closes it.</summary>
    public UnreadChat Unread { get; } = new();

    /// <summary>Raised on the main thread when another player writes while the chat isn't on screen.</summary>
    public event Action<ChatMessageDto>? UnreadArrived;

    /// <summary>The client's latest message for the player (an error, a challenge sent, a friend online).</summary>
    public string? LastMessage { get; private set; }

    /// <summary>Raised on the main thread with each of the client's messages.</summary>
    public event Action<string>? Message;

    /// <summary>Tells the player something about AcidBoy Online, like the client's own messages (on the main thread).</summary>
    public void Notify(string message)
    {
        LastMessage = message;
        Message?.Invoke(message);
    }

    /// <summary>The saved server in use, or null.</summary>
    public static SavedOnlineServer? CurrentServer =>
        Find(MobileSettings.OnlineCurrentServer) ?? MobileSettings.OnlineServers.FirstOrDefault();

    /// <summary>The server's own name when known, else its address.</summary>
    public string ServerName => Client.Info?.Name is { Length: > 0 } name ? name
        : Find(Client.Server?.AbsoluteUri)?.Name ?? Client.Server?.Authority ?? "";

    private static SavedOnlineServer? Find(string? url) =>
        url is { Length: > 0 } ? MobileSettings.OnlineServers.FirstOrDefault(s => string.Equals(s.Url, url, StringComparison.OrdinalIgnoreCase)) : null;

    /// <summary>Adds a server (or renames it) and switches to it.</summary>
    public void AddServer(Uri server, string? name)
    {
        var servers = MobileSettings.OnlineServers;
        int index = servers.FindIndex(s => string.Equals(s.Url, server.AbsoluteUri, StringComparison.OrdinalIgnoreCase));
        var entry = new SavedOnlineServer(server.AbsoluteUri, name);
        if (index < 0) servers.Add(entry);
        else servers[index] = entry;
        MobileSettings.OnlineServers = servers;
        _ = SwitchToAsync(server);
    }

    /// <summary>Makes a saved server the current one, signing in with its saved sign-in if it has one.</summary>
    public async Task SwitchToAsync(Uri server)
    {
        MobileSettings.OnlineCurrentServer = server.AbsoluteUri;
        string? token = await LoadTokenAsync(server);
        if (MobileSettings.OnlineCurrentServer != server.AbsoluteUri) return; // switched again meanwhile
        Client.SetServer(server, token);
    }

    /// <summary>Forgets a server and its sign-in (signing out of it first if it is the one in use).</summary>
    public async Task RemoveServerAsync(Uri server)
    {
        if (Client.Server == server) Client.SignOut();
        await SaveTokenAsync(server, null);
        var servers = MobileSettings.OnlineServers;
        servers.RemoveAll(s => string.Equals(s.Url, server.AbsoluteUri, StringComparison.OrdinalIgnoreCase));
        MobileSettings.OnlineServers = servers;
        if (Client.Server != server) return;
        if (servers.FirstOrDefault() is { } next) await SwitchToAsync(new Uri(next.Url));
        else
        {
            MobileSettings.OnlineCurrentServer = "";
            Client.SetServer(null);
        }
    }

    /// <summary>Whether a server has a saved sign-in.</summary>
    public static async Task<bool> IsSignedInAsync(Uri server) => await LoadTokenAsync(server) is not null;

    /// <summary>Forgets a server's sign-in; for the server in use, also ends it on the server.</summary>
    public async Task SignOutAsync(Uri server)
    {
        if (Client.Server == server)
        {
            Client.SignOut();
            Client.LoadProviders();
        }
        await SaveTokenAsync(server, null);
    }

    /// <summary>Back in the foreground: if the connection was lost meanwhile, tries again.</summary>
    public void OnResumed()
    {
        if (Client.State == OnlineState.Offline) Client.Reconnect();
    }

    private async Task ResumeAsync(Uri server)
    {
        if (await LoadTokenAsync(server) is { } token && Client.Server == server && Client.State == OnlineState.SignedOut)
            Client.Resume(token);
    }

    private static string TokenKey(Uri server) => TokenKeyPrefix + server.AbsoluteUri.ToLowerInvariant();

    private static async Task<string?> LoadTokenAsync(Uri server)
    {
        try
        {
            return await SecureStorage.Default.GetAsync(TokenKey(server));
        }
        catch (Exception ex) // a keystore that can't be read (e.g. restored from a backup): sign in again
        {
            System.Diagnostics.Debug.WriteLine($"AcidBoy: online sign-in not readable: {ex.Message}");
            SecureStorage.Default.Remove(TokenKey(server));
            return null;
        }
    }

    private static async Task SaveTokenAsync(Uri server, string? token)
    {
        try
        {
            if (token is null) SecureStorage.Default.Remove(TokenKey(server));
            else if (Find(server.AbsoluteUri) is not null) await SecureStorage.Default.SetAsync(TokenKey(server), token);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"AcidBoy: online sign-in not saved: {ex.Message}");
        }
    }
}
