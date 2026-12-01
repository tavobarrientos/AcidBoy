using System.Buffers.Text;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace AcidBoy.Desktop.Online;

/// <summary>
/// Browser sign-in for a desktop app (RFC 8252): listens on a random loopback port, opens the
/// server's <c>/auth/{provider}/start</c> page in the browser, and waits for the redirect that
/// carries the one-time code. PKCE makes a stolen code useless to anyone but this process.
/// </summary>
internal sealed class OAuthLoopback
{
    public const string CallbackPath = "/callback";

    public sealed record Result(string Code, string CodeVerifier);

    /// <summary>Opens the URL in the default browser. Replaceable for tests.</summary>
    public Action<string> OpenBrowser { get; init; } = DefaultOpenBrowser;

    public async Task<Result> SignInAsync(Uri server, string provider, CancellationToken ct)
    {
        string verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        string challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string state = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            string redirect = $"http://127.0.0.1:{port}{CallbackPath}";
            var start = new Uri(server, $"auth/{Uri.EscapeDataString(provider)}/start" +
                $"?redirect_uri={Uri.EscapeDataString(redirect)}&code_challenge={challenge}&state={state}");
            OpenBrowser(start.AbsoluteUri);

            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(ct);
                var query = await HandleRequestAsync(client, ct);
                if (query is null) continue; // e.g. /favicon.ico
                if (query.GetValueOrDefault("state") != state) continue; // not ours
                string code = query.GetValueOrDefault("code") ?? throw new InvalidOperationException("The server did not return a sign-in code.");
                return new Result(code, verifier);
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

        return callback ? ParseQuery(q < 0 ? "" : target[(q + 1)..]) : null;
    }

    public static Dictionary<string, string> ParseQuery(string query)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string key = Uri.UnescapeDataString((eq < 0 ? pair : pair[..eq]).Replace('+', ' '));
            values[key] = eq < 0 ? "" : Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
        }
        return values;
    }

    private static void DefaultOpenBrowser(string url)
    {
        if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        else if (OperatingSystem.IsMacOS()) Process.Start("open", url);
        else Process.Start("xdg-open", url);
    }
}
