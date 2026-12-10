using System.Net.Sockets;
using AcidBoy.Client.Automation;
using AcidBoy.Client.SaveStates;
using AcidBoy.Core;
using AcidBoy.GB;

namespace AcidBoy.Tests.Client;

public sealed class AutomationTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "acidboy-automation-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    // Once per frame, at the start of VBlank, adds 1 to 0xC000 if A is held:
    //   LD HL,C000; LD A,10; LDH (00),A            select the action buttons
    //   loop: LDH A,(44); CP 90; JR NZ,loop         wait for LY = 144
    //   LDH A,(00); BIT 0,A; JR NZ,+1; INC (HL)    A pressed reads 0
    //   wait: LDH A,(44); CP 90; JR Z,wait; JR loop
    private static readonly byte[] CountA =
    [
        0x21, 0x00, 0xC0, 0x3E, 0x10, 0xE0, 0x00,
        0xF0, 0x44, 0xFE, 0x90, 0x20, 0xFA,
        0xF0, 0x00, 0xCB, 0x47, 0x20, 0x01, 0x34,
        0xF0, 0x44, 0xFE, 0x90, 0x28, 0xFA, 0x18, 0xEB,
    ];

    private EmulatorHost Host(int fastForward = 1)
    {
        var session = new EmulatorSession(TestRoms.Create(0x00, romBanks: 2, program: CountA, programAt: 0x150),
            Path.Combine(_folder, "game.sav"), new EmulatorOptions());
        var host = new EmulatorHost(session) { SoundEnabled = false, FastForward = fastForward };
        host.Resume();
        return host;
    }

    private const int ButtonA = 1 << (int)Button.A;

    private static byte Counter(EmulatorHost host) => host.Inspect(emulator => ((IMemoryInspector)emulator).Peek(0xC000));

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task A_Script_Holds_Buttons_For_Exactly_Its_Frames(int fastForward)
    {
        using var host = Host(fastForward);
        await host.RunScript([(0, 10)]).WaitAsync(TimeSpan.FromSeconds(5));
        byte before = Counter(host);
        long framesBefore = host.FramesRun;

        await host.RunScript([(ButtonA, 3), (0, 5)]).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(3, (byte)(Counter(host) - before));
        Assert.True(host.FramesRun - framesBefore >= 8);
    }

    [Fact]
    public async Task Scripts_Queue_Up_In_Order()
    {
        using var host = Host();
        await host.RunScript([(0, 5)]).WaitAsync(TimeSpan.FromSeconds(5));
        byte before = Counter(host);

        var first = host.RunScript([(ButtonA, 2), (0, 2)]);
        var second = host.RunScript([(ButtonA, 4), (0, 2)]);
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(first.IsCompletedSuccessfully);
        Assert.Equal(6, (byte)(Counter(host) - before));
    }

    [Fact]
    public async Task Disposing_The_Host_Cancels_A_Pending_Script()
    {
        var host = Host();
        host.Pause();
        var pending = host.RunScript([(ButtonA, 5)]);
        host.Dispose();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Steps_Parse_Buttons_And_Frames()
    {
        var steps = AutomationServer.ParseSteps(["down:16", "a+b:2", "none:30", "START:1"]);
        Assert.Equal(
            [(1 << (int)Button.Down, 16), ((1 << (int)Button.A) | (1 << (int)Button.B), 2), (0, 30), (1 << (int)Button.Start, 1)],
            steps);
        Assert.Equal([((1 << (int)Button.L) | (1 << (int)Button.R), 4)], AutomationServer.ParseSteps(["l+R:4"]));
        Assert.Throws<ArgumentException>(() => AutomationServer.ParseSteps(["jump:3"]));
        Assert.Throws<ArgumentException>(() => AutomationServer.ParseSteps(["a:0"]));
        Assert.Throws<ArgumentException>(() => AutomationServer.ParseSteps(["a"]));
    }

    [Fact]
    public async Task The_Server_Presses_Peeks_And_Takes_Pictures_Over_Loopback()
    {
        using var host = Host();
        using var server = new AutomationServer(host, port: 0);
        using var client = new TcpClient();
        await client.ConnectAsync(System.Net.IPAddress.Loopback, server.Port);
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream);
        using var writer = new StreamWriter(stream) { NewLine = "\n", AutoFlush = true };

        async Task<string> Send(string command)
        {
            await writer.WriteLineAsync(command);
            return await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)) ?? "";
        }

        Assert.Equal($"ok acidboy-automation {AutomationServer.ProtocolVersion}", await Send("ping"));
        Assert.StartsWith("ok frames=", await Send("press none:5"));
        byte before = Convert.FromHexString((await Send("peek c000")).Split(' ')[1])[0];

        Assert.StartsWith("ok frames=", await Send("press a:4 none:3"));
        string peek = await Send("peek C000 2");
        byte[] bytes = Convert.FromHexString(peek.Split(' ')[1]);
        Assert.Equal(2, bytes.Length);
        Assert.Equal(4, (byte)(bytes[0] - before));

        byte[] png = Convert.FromBase64String((await Send("shot 2")).Split(' ')[1]);
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], png[..4]);
        Assert.Equal(GameBoy.ScreenWidth * 2, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));

        Assert.StartsWith("error", await Send("peek 8000"));
        Assert.StartsWith("error", await Send("press fly:3"));
        Assert.StartsWith("error", await Send("dance"));
        Assert.StartsWith("ok frames=", await Send("state"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Bench_Runs_Unpaced_And_Reports_The_Speed(bool paused)
    {
        using var host = Host();
        host.SoundEnabled = true; // nothing drains the audio buffer: paced play would stop once it fills
        if (paused) host.Pause();
        using var server = new AutomationServer(host, port: 0);
        long before = host.FramesRun;

        string reply = await server.ExecuteAsync("bench 1").WaitAsync(TimeSpan.FromSeconds(10));

        var fields = reply.Split(' ').Skip(2).Select(f => f.Split('=')).ToDictionary(f => f[0], f => double.Parse(f[1], System.Globalization.CultureInfo.InvariantCulture));
        Assert.StartsWith("ok bench frames=", reply);
        Assert.True(fields["speed"] > 1.1, reply); // unpaced: faster than real time, even on a busy CI machine
        Assert.InRange(fields["seconds"], 1, 3);
        Assert.Equal(fields["fps"] / GameBoy.FramesPerSecond, fields["speed"], 0.05);
        Assert.True(host.FramesRun - before >= fields["frames"]);
        if (paused) Assert.Equal(0, host.Audio.AvailableFrames); // the sound was thrown away
        Assert.Equal(paused, host.IsPaused);

        long after = host.FramesRun;
        await Task.Delay(200);
        if (paused) Assert.Equal(after, host.FramesRun); // still paused afterwards
    }

    [Fact]
    public async Task Bench_Refuses_Bad_Durations_And_A_Second_Run()
    {
        using var host = Host();
        using var server = new AutomationServer(host, port: 0);
        Assert.StartsWith("error", await server.ExecuteAsync("bench"));
        Assert.StartsWith("error", await server.ExecuteAsync("bench 0"));
        Assert.StartsWith("error", await server.ExecuteAsync("bench 601"));
        var first = server.ExecuteAsync("bench 1");
        Assert.StartsWith("error", await server.ExecuteAsync("bench 1"));
        Assert.StartsWith("ok bench", await first.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Disposing_The_Host_Cancels_A_Bench()
    {
        var host = Host();
        var bench = host.RunBenchmark(TimeSpan.FromSeconds(30));
        host.Dispose();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => bench.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Load_Goes_Through_The_Apps_Loader_And_Game_Commands_Wait_For_A_Game()
    {
        EmulatorHost? current = null;
        var loaded = new List<string>();
        using var server = new AutomationServer(() => current, path =>
        {
            if (!File.Exists(path)) throw new FileNotFoundException($"no file {path}");
            loaded.Add(path);
            current = Host();
            return Task.FromResult("loaded " + Path.GetFileName(path));
        }, port: 0);

        Assert.Equal("error no game open", await server.ExecuteAsync("bench 1"));
        Assert.Equal("error no game open", await server.ExecuteAsync("state"));
        Assert.StartsWith("error unknown command", await server.ExecuteAsync("dance"));
        Assert.StartsWith("error", await server.ExecuteAsync("load"));
        Assert.StartsWith("error no file", await server.ExecuteAsync("load " + Path.Combine(_folder, "missing.gb")));

        Directory.CreateDirectory(_folder);
        string rom = Path.Combine(_folder, "my game.gb");
        File.WriteAllBytes(rom, [0]);
        Assert.Equal("ok loaded my game.gb", await server.ExecuteAsync("load " + rom));
        Assert.Equal([rom], loaded);
        try
        {
            Assert.StartsWith("ok frames=", await server.ExecuteAsync("state"));
        }
        finally
        {
            current?.Dispose();
        }
    }

    [Fact]
    public async Task A_Server_Without_A_Loader_Refuses_Load()
    {
        using var host = Host();
        using var server = new AutomationServer(host, port: 0);
        Assert.StartsWith("error", await server.ExecuteAsync("load /some/game.gba"));
    }

    [Fact]
    public async Task Savestate_And_Loadstate_Go_Through_The_Apps_Store()
    {
        var session = new EmulatorSession(FakeEmulatorCore.Rom(), Path.Combine(_folder, "fake.sav"), new EmulatorOptions(),
            new EmulatorFactory(new FakeEmulatorCore()));
        var fake = (FakeEmulatorCore.Emulator)session.Emulator;
        var store = SaveStateStore.For(Path.Combine(_folder, "states"), session);
        using var host = new EmulatorHost(session) { SoundEnabled = false };
        using var server = new AutomationServer(host, port: 0) { States = () => store };

        host.Resume();
        Assert.StartsWith("ok", await server.ExecuteAsync("press none:3"));
        host.Pause();
        int saved = fake.Frames;
        Assert.Equal("ok", await server.ExecuteAsync("savestate 4"));
        Assert.Equal("ok", await server.ExecuteAsync("savestate auto"));
        Assert.True(store.Exists(4) && store.Exists(SaveStateStore.AutoSlot));

        host.Resume();
        Assert.StartsWith("ok", await server.ExecuteAsync("press none:5"));
        host.Pause();
        Assert.Equal("ok", await server.ExecuteAsync("loadstate 4"));
        Assert.Equal(saved, fake.Frames);

        Assert.StartsWith("error", await server.ExecuteAsync("loadstate 5")); // empty
        Assert.StartsWith("error", await server.ExecuteAsync("savestate 10"));
        Assert.StartsWith("error", await server.ExecuteAsync("savestate"));

        using var without = new AutomationServer(host, port: 0);
        Assert.StartsWith("error", await without.ExecuteAsync("savestate 1"));
    }

    [Fact]
    public void Png_Decodes_To_The_Same_Pixels()
    {
        uint[] pixels = [0xFF0000FF, 0xFF00FF00, 0xFFFF0000, 0xFF102030];
        byte[] png = Png.Encode(pixels, 2, 2);
        // IDAT follows the 8-byte signature and the 25-byte IHDR chunk.
        int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(33));
        using var zlib = new System.IO.Compression.ZLibStream(new MemoryStream(png, 41, length), System.IO.Compression.CompressionMode.Decompress);
        var raw = new MemoryStream();
        zlib.CopyTo(raw);
        Assert.Equal(new byte[] { 0, 0xFF, 0, 0, 0, 0xFF, 0, 0, 0, 0, 0xFF, 0x30, 0x20, 0x10 }, raw.ToArray());
    }
}
