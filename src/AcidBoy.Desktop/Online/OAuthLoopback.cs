using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AcidBoy.Online;

namespace AcidBoy.Desktop.Online;

/// <summary>
/// Browser sign-in for a desktop app (RFC 8252): listens on a random loopback port, opens the
/// server's <c>/auth/{provider}/start</c> page in the browser, and waits for the redirect that
/// carries the one-time code. PKCE makes a stolen code useless to anyone but this process.
/// </summary>
internal sealed class OAuthLoopback : IOAuthBrowser
{
    public const string CallbackPath = "/callback";

    /// <summary>Opens the URL in the default browser. Replaceable for tests.</summary>
    public Action<string> OpenBrowser { get; init; } = DefaultOpenBrowser;

    public async Task<OAuthCode> SignInAsync(Uri server, string provider, CancellationToken ct)
    {
        var request = new OAuthRequest();

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            string redirect = $"http://127.0.0.1:{port}{CallbackPath}";
            OpenBrowser(request.StartUri(server, provider, redirect).AbsoluteUri);

            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(ct);
                var query = await HandleRequestAsync(client, ct);
                if (query is null) continue; // e.g. /favicon.ico
                if (query.GetValueOrDefault("state") != request.State) continue; // not ours
                string code = query.GetValueOrDefault("code") ?? throw new InvalidOperationException("The server did not return a sign-in code.");
                return new OAuthCode(code, request.Verifier);
            }
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>Reads one HTTP request; answers it and returns the callback's query, or null for other paths.</summary>
    private static async Task<Dictionary<string, string>?> HandleRequestAsync(TcpClient client, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var stream = client.GetStream();
        var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        string? requestLine = await reader.ReadLineAsync(timeout.Token);
        while (!string.IsNullOrEmpty(await reader.ReadLineAsync(timeout.Token))) { } // skip headers

        string target = requestLine?.Split(' ') is [_, var t, ..] ? t : "/";
        int q = target.IndexOf('?');
        string path = q < 0 ? target : target[..q];
        bool callback = path == CallbackPath;

        string body = callback
            ? "<!doctype html><meta charset=utf-8><title>AcidBoy</title><body style=\"font-family:sans-serif;text-align:center;margin-top:20vh\">" +
              "<h1>Signed in</h1><p>You can close this tab and go back to AcidBoy.</p>"
            : "Not found";
        byte[] content = Encoding.UTF8.GetBytes(body);
        string head = $"HTTP/1.1 {(callback ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\n" +
                      $"Content-Length: {content.Length}\r\nConnection: close\r\nCache-Control: no-store\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), timeout.Token);
        await stream.WriteAsync(content, timeout.Token);

        return callback ? OAuthRequest.ParseQuery(q < 0 ? "" : target[(q + 1)..]) : null;
    }

    private static void DefaultOpenBrowser(string url)
    {
        try
        {
            if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS()) Process.Start("open", url);
            else Process.Start("xdg-open", url);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // No browser to open, as can happen in SteamOS Gaming Mode: say what to do instead of
            // showing the system's error.
            throw new InvalidOperationException(Platform.SteamOs.Current.IsGamingMode
                ? "Could not open a web browser. Sign in once from Desktop Mode; Gaming Mode then signs in by itself"
                : "Could not open a web browser to sign in", ex);
        }
    }
}
