using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AcidBoy.Core;

namespace AcidBoy.Client.Automation;

/// <summary>
/// A command port for driving an <see cref="EmulatorHost"/> from a script: frame-exact button presses, work RAM and
/// high RAM reads, and pictures of the screen. It listens on the loopback address only; on a phone, reach it with
/// <c>adb forward tcp:5741 tcp:5741</c>. Apps start it only in builds made for it (the mobile app's
/// <c>-p:AcidBoyAutomation=true</c>), because anything on the device could connect.
/// <para>
/// One command per line, one reply per line: <c>ok ...</c> or <c>error ...</c>. Several clients may connect; their
/// presses queue up in the order they arrive.
/// </para>
/// <list type="bullet">
/// <item><c>ping</c>: <c>ok acidboy-automation 1</c>.</item>
/// <item><c>state</c>: <c>ok frames=N paused=0|1 title=...</c>.</item>
/// <item><c>peek ADDR [COUNT]</c>: COUNT bytes (default 1, at most 4096) from hex ADDR (C000-DFFF, FF80-FFFE), as hex.</item>
/// <item><c>press STEP...</c>: STEP is <c>BUTTONS:FRAMES</c>, BUTTONS <c>none</c> or names joined by <c>+</c>
///   (<c>right left up down a b select start l r</c>; L and R only on consoles that have them); replies <c>ok frames=N</c> once the last frame has run.</item>
/// <item><c>speed N</c>: fast-forward factor, 1 (normal) to 16.</item>
/// <item><c>pause</c> / <c>resume</c>.</item>
/// <item><c>shot [SCALE]</c>: the current picture as a base-64 PNG, scaled 1 to 4 times.</item>
/// </list>
/// </summary>
public sealed class AutomationServer : IDisposable
{
    public const int DefaultPort = 5741;
    public const int ProtocolVersion = 1;
    private const int MaxPeek = 4096;
    private const int MaxFramesPerStep = 60 * 60;

    private readonly EmulatorHost _host;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();

    /// <summary>Starts listening on 127.0.0.1:<paramref name="port"/> (0 picks a free port, see <see cref="Port"/>).</summary>
    public AutomationServer(EmulatorHost host, int port = DefaultPort)
    {
        _host = host;
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptAsync();
    }

    public int Port { get; }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch (Exception) { return; } // stopped
            _ = ServeAsync(client);
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII);
                await using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
                while (!_stop.IsCancellationRequested && await reader.ReadLineAsync(_stop.Token) is { } line)
                {
                    if (line.Trim() == "quit") break;
                    await writer.WriteLineAsync(await ExecuteAsync(line));
                }
            }
            catch (Exception) { } // the client went away, or the server stopped
        }
    }

    /// <summary>Runs one command line and returns its reply line.</summary>
    public async Task<string> ExecuteAsync(string line)
    {
        string[] words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return "error empty command";
        try
        {
            switch (words[0].ToLowerInvariant())
            {
                case "ping":
                    return $"ok acidboy-automation {ProtocolVersion}";
                case "state":
                    return $"ok frames={_host.FramesRun} paused={(_host.IsPaused ? 1 : 0)} title={_host.Session.Media.Title}";
                case "peek":
                    return Peek(words);
                case "press":
                    await _host.RunScript(ParseSteps(words.AsSpan(1)));
                    return $"ok frames={_host.FramesRun}";
                case "speed":
                    _host.FastForward = Math.Clamp(int.Parse(Arg(words, 1), CultureInfo.InvariantCulture), 1, 16);
                    return "ok";
                case "pause":
                    _host.Pause();
                    return "ok";
                case "resume":
                    _host.Resume();
                    return "ok";
                case "shot":
                    return "ok " + Shot(words.Length > 1 ? int.Parse(words[1], CultureInfo.InvariantCulture) : 1);
                default:
                    return $"error unknown command {words[0]}";
            }
        }
        catch (OperationCanceledException) { return "error cancelled"; }
        catch (Exception e) when (e is FormatException or ArgumentException or OverflowException) { return "error " + e.Message; }
    }

    private static string Arg(string[] words, int index) =>
        index < words.Length ? words[index] : throw new ArgumentException($"{words[0]} needs more arguments");

    private string Peek(string[] words)
    {
        ushort address = ushort.Parse(Arg(words, 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        int count = words.Length > 2 ? int.Parse(words[2], CultureInfo.InvariantCulture) : 1;
        if (count is < 1 or > MaxPeek) throw new ArgumentException($"count must be 1 to {MaxPeek}");
        byte[] bytes = _host.Inspect(emulator =>
        {
            if (emulator is not IMemoryInspector memory) throw new ArgumentException("this console's memory can't be read");
            var result = new byte[count];
            for (int i = 0; i < count; i++) result[i] = memory.Peek((ushort)(address + i));
            return result;
        });
        return "ok " + Convert.ToHexString(bytes);
    }

    /// <summary>Parses <c>BUTTONS:FRAMES</c> steps, such as <c>down:16</c>, <c>a+b:2</c> or <c>none:30</c>.</summary>
    public static List<(int Buttons, int Frames)> ParseSteps(ReadOnlySpan<string> words)
    {
        if (words.IsEmpty) throw new ArgumentException("press needs at least one BUTTONS:FRAMES step");
        var steps = new List<(int, int)>(words.Length);
        foreach (string word in words)
        {
            int colon = word.LastIndexOf(':');
            if (colon <= 0) throw new ArgumentException($"step '{word}' is not BUTTONS:FRAMES");
            int frames = int.Parse(word.AsSpan(colon + 1), CultureInfo.InvariantCulture);
            if (frames is < 1 or > MaxFramesPerStep) throw new ArgumentException($"frames must be 1 to {MaxFramesPerStep}");
            int buttons = 0;
            foreach (string name in word[..colon].Split('+'))
            {
                buttons |= name.ToLowerInvariant() switch
                {
                    "none" => 0,
                    "right" => 1 << (int)Button.Right,
                    "left" => 1 << (int)Button.Left,
                    "up" => 1 << (int)Button.Up,
                    "down" => 1 << (int)Button.Down,
                    "a" => 1 << (int)Button.A,
                    "b" => 1 << (int)Button.B,
                    "select" => 1 << (int)Button.Select,
                    "start" => 1 << (int)Button.Start,
                    "l" => 1 << (int)Button.L,
                    "r" => 1 << (int)Button.R,
                    _ => throw new ArgumentException($"unknown button '{name}'"),
                };
            }
            steps.Add((buttons, frames));
        }
        return steps;
    }

    private string Shot(int scale)
    {
        if (scale is < 1 or > 4) throw new ArgumentException("scale must be 1 to 4");
        uint[] frame = [];
        if (_host.CopyFrame(ref frame, out int width, out int height) == 0) throw new ArgumentException("no frame yet");
        return Convert.ToBase64String(Png.Encode(frame, width, height, scale));
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _listener.Stop();
        _stop.Dispose();
    }
}
