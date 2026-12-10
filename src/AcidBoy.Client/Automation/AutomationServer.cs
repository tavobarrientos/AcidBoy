using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AcidBoy.Client.SaveStates;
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
/// <item><c>ping</c>: <c>ok acidboy-automation 3</c> (the <see cref="ProtocolVersion"/>).</item>
/// <item><c>state</c>: <c>ok frames=N paused=0|1 title=...</c>.</item>
/// <item><c>peek ADDR [COUNT]</c>: COUNT bytes (default 1, at most 4096) from hex ADDR (C000-DFFF, FF80-FFFE), as hex.</item>
/// <item><c>press STEP...</c>: STEP is <c>BUTTONS:FRAMES</c>, BUTTONS <c>none</c> or names joined by <c>+</c>
///   (<c>right left up down a b select start l r</c>; L and R only on consoles that have them); replies <c>ok frames=N</c> once the last frame has run.</item>
/// <item><c>speed N</c>: fast-forward factor, 1 (normal) to 16.</item>
/// <item><c>pause</c> / <c>resume</c>.</item>
/// <item><c>shot [SCALE]</c>: the current picture as a base-64 PNG, scaled 1 to 4 times.</item>
/// <item><c>bench SECONDS</c>: runs the game unpaced for 1 to 600 seconds (see <see cref="EmulatorHost.RunBenchmark"/>),
///   then <c>ok bench frames=N seconds=S fps=F speed=X</c>, X being 1 at real time.</item>
/// <item><c>savestate SLOT</c> / <c>loadstate SLOT</c>: saves or loads a save state, SLOT being <c>auto</c> (or 0) or 1
///   to 9, in the store the app gives (<see cref="States"/>; <c>error</c> without one, while linked or for an empty
///   slot). They reply <c>ok</c> once the file is written or the state loaded.</item>
/// <item><c>load PATH</c>: opens the game file at PATH (the rest of the line), in apps that give a loader; the
///   reply is the loader's.</item>
/// </list>
/// Commands about the game answer <c>error no game open</c> while there is none.
/// </summary>
public sealed class AutomationServer : IDisposable
{
    public const int DefaultPort = 5741;
    public const int ProtocolVersion = 3;
    private const int MaxBenchSeconds = 600;
    private const int MaxPeek = 4096;
    private const int MaxFramesPerStep = 60 * 60;

    private readonly Func<EmulatorHost?> _host;
    private readonly Func<string, Task<string>>? _load;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();

    /// <summary>Starts listening on 127.0.0.1:<paramref name="port"/> (0 picks a free port, see <see cref="Port"/>).</summary>
    public AutomationServer(EmulatorHost host, int port = DefaultPort) : this(() => host, null, port) { }

    /// <summary>
    /// A server that outlives games: <paramref name="host"/> gives the game being played (null: none), and
    /// <paramref name="load"/>, if given, opens a game file for the <c>load</c> command and returns the reply's text.
    /// It may throw <see cref="IOException"/>, <see cref="InvalidDataException"/>, <see cref="NotSupportedException"/>
    /// or <see cref="UnauthorizedAccessException"/>, which become <c>error</c> replies.
    /// </summary>
    public AutomationServer(Func<EmulatorHost?> host, Func<string, Task<string>>? load, int port = DefaultPort)
    {
        _host = host;
        _load = load;
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptAsync();
    }

    public int Port { get; }

    /// <summary>The save states of the game being played, for <c>savestate</c> and <c>loadstate</c>; null: none.</summary>
    public Func<SaveStateStore?>? States { get; init; }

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
                case "load":
                    if (_load is null) return "error this app can't load games";
                    string path = line.Trim()[4..].Trim();
                    if (path.Length == 0) throw new ArgumentException("load needs a path");
                    return "ok " + await _load(path);
            }
            if (_host() is not { } host) return words[0].ToLowerInvariant() is "state" or "peek" or "press" or "speed" or "pause" or "resume" or "shot" or "bench"
                    or "savestate" or "loadstate"
                ? "error no game open"
                : $"error unknown command {words[0]}";
            switch (words[0].ToLowerInvariant())
            {
                case "state":
                    return $"ok frames={host.FramesRun} paused={(host.IsPaused ? 1 : 0)} title={host.Session.Media.Title}";
                case "peek":
                    return Peek(host, words);
                case "press":
                    await host.RunScript(ParseSteps(words.AsSpan(1)));
                    return $"ok frames={host.FramesRun}";
                case "speed":
                    host.FastForward = Math.Clamp(int.Parse(Arg(words, 1), CultureInfo.InvariantCulture), 1, 16);
                    return "ok";
                case "pause":
                    host.Pause();
                    return "ok";
                case "resume":
                    host.Resume();
                    return "ok";
                case "shot":
                    return "ok " + Shot(host, words.Length > 1 ? int.Parse(words[1], CultureInfo.InvariantCulture) : 1);
                case "bench":
                    return await Bench(host, words);
                case "savestate":
                    await host.SaveStateAsync(Store(), ParseSlot(Arg(words, 1)));
                    return "ok";
                case "loadstate":
                    await host.LoadStateAsync(Store(), ParseSlot(Arg(words, 1)));
                    return "ok";
                default:
                    return $"error unknown command {words[0]}";
            }
        }
        catch (OperationCanceledException) { return "error cancelled"; }
        catch (Exception e) when (e is FormatException or ArgumentException or OverflowException or InvalidOperationException
            or IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException
            or StateException) { return "error " + e.Message; }
    }

    private static async Task<string> Bench(EmulatorHost host, string[] words)
    {
        double seconds = double.Parse(Arg(words, 1), CultureInfo.InvariantCulture);
        if (!(seconds is >= 1 and <= MaxBenchSeconds)) throw new ArgumentException($"seconds must be 1 to {MaxBenchSeconds}");
        var result = await host.RunBenchmark(TimeSpan.FromSeconds(seconds));
        return string.Create(CultureInfo.InvariantCulture,
            $"ok bench frames={result.Frames} seconds={result.Seconds:0.00} fps={result.FramesPerSecond:0.0} speed={result.Speed:0.00}");
    }

    private SaveStateStore Store() =>
        States?.Invoke() ?? throw new InvalidOperationException("save states are not available here");

    /// <summary><c>auto</c> or a number from 0 (the auto slot) to 9.</summary>
    public static int ParseSlot(string text)
    {
        if (text.Equals("auto", StringComparison.OrdinalIgnoreCase)) return SaveStateStore.AutoSlot;
        int slot = int.Parse(text, CultureInfo.InvariantCulture);
        if (!SaveStateStore.IsSlot(slot)) throw new ArgumentException($"slot must be auto or {SaveStateStore.FirstSlot} to {SaveStateStore.LastSlot}");
        return slot;
    }

    private static string Arg(string[] words, int index) =>
        index < words.Length ? words[index] : throw new ArgumentException($"{words[0]} needs more arguments");

    private static string Peek(EmulatorHost host, string[] words)
    {
        ushort address = ushort.Parse(Arg(words, 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        int count = words.Length > 2 ? int.Parse(words[2], CultureInfo.InvariantCulture) : 1;
        if (count is < 1 or > MaxPeek) throw new ArgumentException($"count must be 1 to {MaxPeek}");
        byte[] bytes = host.Inspect(emulator =>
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

    private static string Shot(EmulatorHost host, int scale)
    {
        if (scale is < 1 or > 4) throw new ArgumentException("scale must be 1 to 4");
        uint[] frame = [];
        if (host.CopyFrame(ref frame, out int width, out int height) == 0) throw new ArgumentException("no frame yet");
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
