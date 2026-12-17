using System.Diagnostics;
using AcidBoy.Client.Link;
using AcidBoy.Client.SaveStates;
using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GB.Cartridges;
using AcidBoy.GB.Hardware;

namespace AcidBoy.Tests.Client;

public sealed class EmulatorHostTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "acidboy-host-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private static GameBoy Gb(EmulatorSession session) => (GameBoy)session.Emulator;

    // JR -2: loops forever, so frames keep coming.
    private EmulatorSession Session(byte type = 0x00, byte ramSizeCode = 0) =>
        new(TestRoms.Create(type, romBanks: 2, ramSizeCode: ramSizeCode, program: [0x18, 0xFE]),
            Path.Combine(_folder, "game.sav"), new EmulatorOptions());

    private EmulatorSession SgbSession(bool border) =>
        new(TestRoms.Create(0x00, romBanks: 2, program: [0x18, 0xFE], sgb: true),
            Path.Combine(_folder, "game.sav"), new EmulatorOptions { Model = "sgb", SgbBorder = border });

    private static void WaitFor(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            Thread.Sleep(5);
        }
    }

    [Fact]
    public void It_Starts_Paused_And_Runs_Once_Resumed()
    {
        using var host = new EmulatorHost(Session()) { SoundEnabled = false };
        Thread.Sleep(50);
        Assert.True(host.IsPaused);
        Assert.Equal(0, host.FrameVersion);

        host.Resume();
        WaitFor(() => host.FrameVersion >= 3);

        uint[] frame = [];
        Assert.True(host.CopyFrame(ref frame, out int width, out int height) > 0);
        Assert.Equal((GameBoy.ScreenWidth, GameBoy.ScreenHeight), (width, height));
        Assert.Equal(width * height, frame.Length);

        host.Pause();
        long paused = host.FrameVersion;
        Thread.Sleep(100);
        Assert.Equal(paused, host.FrameVersion);
    }

    [Fact]
    public void Without_Sound_It_Runs_At_The_Consoles_Speed()
    {
        using var host = new EmulatorHost(Session()) { SoundEnabled = false };
        host.Resume();
        WaitFor(() => host.FrameVersion >= 1);
        long start = host.FrameVersion;
        Thread.Sleep(500);
        long frames = host.FrameVersion - start;
        Assert.InRange(frames, 20, 36); // ~30 in half a second; slack for busy machines
    }

    [Fact]
    public void With_Sound_It_Fills_The_Audio_Buffer_And_Waits_For_The_Device()
    {
        using var host = new EmulatorHost(Session());
        host.Resume();
        WaitFor(() => host.Audio.AvailableFrames >= EmulatorHost.TargetBufferedFrames);
        long frames = host.FrameVersion;
        Thread.Sleep(100); // nobody drains the buffer, so the emulation holds
        Assert.Equal(frames, host.FrameVersion);

        host.Audio.Read(new float[EmulatorHost.TargetBufferedFrames * 2]); // the device takes ~50 ms
        WaitFor(() => host.FrameVersion > frames);
    }

    [Fact]
    public void Buttons_From_Every_Source_Reach_The_Console()
    {
        using var host = new EmulatorHost(Session()) { SoundEnabled = false };
        host.SetButton(InputSource.Touch, Button.A, true);
        host.SetButton(InputSource.Gamepad, Button.Start, true);
        Assert.Equal((1 << (int)Button.A) | (1 << (int)Button.Start), host.Buttons);

        host.Resume();
        long version = host.FrameVersion;
        WaitFor(() => host.FrameVersion > version + 1);
        host.Pause();
        Assert.True(Gb(host.Session).Joypad.AnyPressed);

        host.SetButton(InputSource.Touch, Button.A, false);
        host.ReleaseAll(InputSource.Gamepad);
        Assert.Equal(0, host.Buttons);
    }

    [Fact]
    public void Pausing_And_Closing_Write_The_Battery_Save()
    {
        var host = new EmulatorHost(Session(type: 0x03, ramSizeCode: 0x02));
        var cartridge = (Cartridge)host.Session.Media;
        cartridge.Write(0x0000, 0x0A);
        cartridge.Write(0xA000, 0x55);

        host.Pause();
        Assert.True(File.Exists(host.Session.SavePath));
        File.Delete(host.Session.SavePath);

        host.Dispose(); // closing always writes, to keep a real-time clock current
        Assert.True(File.Exists(host.Session.SavePath));
    }

    [Fact]
    public void Reset_Starts_A_New_Console_With_The_Same_Palette()
    {
        using var host = new EmulatorHost(Session()) { SoundEnabled = false };
        host.DmgPalette = Ppu.GrayPalette;
        var before = Gb(host.Session);
        host.Reset();
        Assert.NotSame(before, Gb(host.Session));
        Assert.Same(Ppu.GrayPalette, Gb(host.Session).Ppu.DmgPalette);
    }

    [Fact]
    public void The_Sgb_Border_Switches_At_Once_And_Survives_A_Reset()
    {
        using var host = new EmulatorHost(SgbSession(border: true)) { SoundEnabled = false };
        host.Resume();
        WaitFor(() => host.FrameVersion >= 1);
        uint[] frame = [];
        host.CopyFrame(ref frame, out int width, out _);
        Assert.Equal(256, width);

        host.SgbBorder = false;
        long after = host.FrameVersion;
        WaitFor(() => host.FrameVersion > after + 1);
        host.CopyFrame(ref frame, out width, out int height);
        Assert.Equal((GameBoy.ScreenWidth, GameBoy.ScreenHeight), (width, height));

        host.Reset(); // the session's options still say "border on"; the switch wins
        Assert.False(Gb(host.Session).Sgb!.BorderEnabled);
    }

    [Fact]
    public void Frames_Have_The_Emulators_Size()
    {
        using var host = new EmulatorHost(SgbSession(border: true)) { SoundEnabled = false };
        host.Resume();
        WaitFor(() => host.FrameVersion >= 1);
        host.Pause();
        uint[] frame = [];
        host.CopyFrame(ref frame, out int width, out int height);
        var emulator = host.Session.Emulator;
        Assert.Equal((emulator.FrameWidth, emulator.FrameHeight), (width, height));
        Assert.Equal((256, 224), (width, height));
        Assert.Equal(width * height, frame.Length);
    }

    private EmulatorSession FakeSession() =>
        new(FakeEmulatorCore.Rom(), Path.Combine(_folder, "fake.sav"), new EmulatorOptions(), new EmulatorFactory(new FakeEmulatorCore()));

    [Fact]
    public void Any_Emulator_Runs_With_Its_Own_Frame_Size_And_Buttons()
    {
        var session = FakeSession();
        var fake = (FakeEmulatorCore.Emulator)session.Emulator;
        using var host = new EmulatorHost(session) { SoundEnabled = false };
        host.SetButton(InputSource.Touch, Button.Start, true);
        host.SetButton(InputSource.Touch, Button.L, true); // beyond the Game Boy's buttons, but this console has it
        host.Resume();
        WaitFor(() => host.FrameVersion >= 3);
        host.Pause();

        uint[] frame = [];
        long version = host.CopyFrame(ref frame, out int width, out int height);
        Assert.Equal((240, 160), (width, height));
        Assert.True(version > 0);
        Assert.Equal((uint)fake.Frames, frame[0]);
        Assert.Equal((1 << (int)Button.Start) | (1 << (int)Button.L), fake.HeldButtons);
    }

    [Fact]
    public void The_Game_Boy_Ignores_The_Shoulder_Buttons_It_Is_Given()
    {
        using var host = new EmulatorHost(Session()) { SoundEnabled = false };
        host.SetButton(InputSource.Touch, Button.L, true);
        host.SetButton(InputSource.Touch, Button.R, true);
        host.Resume();
        WaitFor(() => host.FrameVersion >= 3);
        host.Pause();
        Assert.False(Gb(host.Session).Joypad.AnyPressed);
    }

    [Fact]
    public void The_Link_Cable_Needs_A_Link_Port_And_Two_Games_Of_The_Same_Family()
    {
        using var host = new EmulatorHost(FakeSession()) { SoundEnabled = false };
        Assert.Throws<InvalidOperationException>(() => host.AttachPartner(LinkSession([0x18, 0xFE], "partner")));

        using var gameBoy = new EmulatorHost(Session()) { SoundEnabled = false };
        Assert.Throws<InvalidOperationException>(() => gameBoy.AttachPartner(FakeSession()));
        var advance = new EmulatorSession(GBA.GbaTestRoms.Create(), Path.Combine(_folder, "advance.sav"), new EmulatorOptions());
        Assert.Throws<InvalidOperationException>(() => gameBoy.AttachPartner(advance));
        Assert.Null(gameBoy.Partner);
    }

    [Fact]
    public void Reset_With_Options_Changes_The_Hardware_Model()
    {
        using var host = new EmulatorHost(Session()) { SoundEnabled = false };
        Assert.Same(HardwareModel.Dmg, Gb(host.Session).Model);
        host.Reset(new EmulatorOptions { Model = "cgb" });
        Assert.Same(HardwareModel.Cgb, Gb(host.Session).Model);
        host.Reset(); // keeps the new options
        Assert.Same(HardwareModel.Cgb, Gb(host.Session).Model);
    }

    [Fact]
    public void Fast_Forward_Runs_Several_Frames_Per_Normal_Frame()
    {
        using var host = new EmulatorHost(Session()) { SoundEnabled = false, FastForward = 4 };
        host.Resume();
        WaitFor(() => host.FrameVersion >= 10);
        host.Pause();
        // Frames shown keep the normal pace; each one stands for four the console ran.
        long cycles = Gb(host.Session).Bus.ElapsedDots;
        Assert.True(cycles >= host.FrameVersion * 4 * 70224 - 70224, $"{cycles} dots for {host.FrameVersion} frames");

        host.FastForward = 0;
        Assert.Equal(1, host.FastForward);
    }

    [Fact]
    public void Pausing_And_Resuming_After_Dispose_Do_Nothing()
    {
        // The mobile app disposes the host on Quit, then the page closing pauses it again.
        var host = new EmulatorHost(Session()) { SoundEnabled = false };
        host.Resume();
        host.Dispose();
        host.Pause();
        host.Resume();
    }
    // ------------------------------------------------------------------ link cable

    private EmulatorSession LinkSession(byte[] program, string name) =>
        new(TestRoms.Create(0x00, romBanks: 2, program: program, programAt: 0x150), Path.Combine(_folder, name + ".sav"), new EmulatorOptions());

    private static byte SerialData(EmulatorHost host, int console)
    {
        host.Pause(); // the console is read on this thread, so stop the emulation first
        var session = console == 0 ? host.Session : host.Partner!;
        return (byte)Gb(session).Serial.Read(0xFF01);
    }

    [Fact]
    public void Two_Games_Linked_In_One_Host_Swap_Bytes_And_Show_Both_Screens()
    {
        // Console 0 runs first in each slice: as the slave it is armed before the master starts.
        using var host = new EmulatorHost(LinkSession(LinkSteppingTests.Transfer(0x99, 0x80), "slave")) { SoundEnabled = false };
        host.AttachPartner(LinkSession(LinkSteppingTests.Transfer(0x42, 0x81), "master"));
        Assert.True(host.Linked);
        host.Resume();
        WaitFor(() => host.FrameVersion >= 5);

        uint[] frame = [];
        Assert.True(host.CopyFrame(1, ref frame, out int width, out int height) > 0);
        Assert.Equal((GameBoy.ScreenWidth, GameBoy.ScreenHeight), (width, height));
        Assert.Equal(0x42, SerialData(host, 0));
        Assert.Equal(0x99, SerialData(host, 1));

        host.DetachLink();
        Assert.False(host.Linked);
        Assert.Equal(0, host.CopyFrame(1, ref frame, out width, out _));
        Assert.Equal(0, width);
    }

    [Fact]
    public void Each_Player_Plays_Their_Own_Console()
    {
        using var host = new EmulatorHost(Session()) { SoundEnabled = false };
        host.AttachPartner(LinkSession([0x18, 0xFE], "partner"));
        host.SetButton(1, InputSource.Touch, Button.A, true);
        Assert.Equal(0, host.Buttons);
        Assert.Equal(1 << (int)Button.A, host.PlayerButtons(1));

        host.Resume();
        long version = host.FrameVersion;
        WaitFor(() => host.FrameVersion > version + 1);
        host.Pause();
        Assert.False(Gb(host.Session).Joypad.AnyPressed);
        Assert.True(Gb(host.Partner!).Joypad.AnyPressed);

        host.ReleaseAll(InputSource.Touch); // every player
        Assert.Equal(0, host.PlayerButtons(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => host.SetButton(2, InputSource.Touch, Button.A, true));
    }

    [Fact]
    public void A_Reset_Keeps_The_Link_Plugged_In()
    {
        // Console 0 runs first in each slice: as the slave it is armed before the master starts.
        using var host = new EmulatorHost(LinkSession(LinkSteppingTests.Transfer(0x99, 0x80), "slave")) { SoundEnabled = false };
        host.AttachPartner(LinkSession(LinkSteppingTests.Transfer(0x42, 0x81), "master"));
        host.DmgPalette = Ppu.GrayPalette;
        host.Reset();
        Assert.Same(Ppu.GrayPalette, Gb(host.Partner!).Ppu.DmgPalette);

        host.Resume();
        WaitFor(() => host.FrameVersion >= 5);
        Assert.Equal(0x42, SerialData(host, 0));
        Assert.Equal(0x99, SerialData(host, 1));
    }

    [Fact]
    public void Fast_Forward_Is_Ignored_While_Linked()
    {
        using var host = new EmulatorHost(Session()) { SoundEnabled = false, FastForward = 4 };
        host.AttachPartner(LinkSession([0x18, 0xFE], "partner"));
        host.Resume();
        WaitFor(() => host.FrameVersion >= 10);
        host.Pause();
        long dots = Gb(host.Session).Bus.ElapsedDots;
        Assert.True(dots < (host.FrameVersion + 1) * 70224 + 1000, $"{dots} dots for {host.FrameVersion} frames");
    }

    [Fact]
    public void The_Same_Session_Cannot_Be_Its_Own_Partner()
    {
        using var host = new EmulatorHost(Session()) { SoundEnabled = false };
        Assert.Throws<ArgumentException>(() => host.AttachPartner(host.Session));
    }

    private static (NetworkLink A, NetworkLink B) StreamLinks(string titleA = "A", string titleB = "B")
    {
        var (a, b) = DuplexStream.CreatePair();
        return (NetworkLink.Connect(_ => Task.FromResult<Stream>(a), titleA, null, isHost: true, "test"),
                NetworkLink.Connect(_ => Task.FromResult<Stream>(b), titleB, null, isHost: false, "test"));
    }

    [Fact]
    public void Two_Hosts_Linked_Over_A_Stream_Swap_Bytes()
    {
        var (linkA, linkB) = StreamLinks();
        using var master = new EmulatorHost(LinkSession(LinkSteppingTests.Transfer(0x42, 0x81), "master")) { SoundEnabled = false };
        using var slave = new EmulatorHost(LinkSession(LinkSteppingTests.Transfer(0x99, 0x80), "slave")) { SoundEnabled = false };
        slave.AttachNetwork(linkA);
        master.AttachNetwork(linkB);
        Assert.Same(linkA, slave.Network);

        // Paused hosts still poll the link, so the handshake completes before anything runs.
        WaitFor(() => linkA.PeerTitle is not null && linkB.PeerTitle is not null);
        // The games run on their own clocks until both use the cable, so the slave listens before the master sends,
        // as on real hardware: a byte sent to a Game Boy that is not listening is lost.
        slave.Resume();
        WaitFor(() => linkA.InUse);
        master.Resume();
        WaitFor(() => linkA.LocalTime > 70224 * 10 && linkB.LocalTime > 70224 * 10);
        Assert.Equal(0x99, SerialData(master, 0));
        Assert.Equal(0x42, SerialData(slave, 0));
    }

    [Fact]
    public void The_Frame_Hook_Runs_For_Linked_Frames_Only_While_The_Link_Is_Plugged_In()
    {
        var (linkA, linkB) = StreamLinks();
        using var host = new EmulatorHost(Session()) { SoundEnabled = false };
        using var partner = new EmulatorHost(Session()) { SoundEnabled = false };
        int frames = 0;
        IEmulator? seen = null;
        host.Resume();
        WaitFor(() => host.FrameVersion >= 3); // alone: no hook yet

        host.AttachNetwork(linkA, gb =>
        {
            seen = gb;
            Interlocked.Increment(ref frames);
        });
        partner.AttachNetwork(linkB);
        Assert.Equal(0, Volatile.Read(ref frames)); // nothing ran in lockstep before the partner answered
        partner.Resume();
        WaitFor(() => Volatile.Read(ref frames) >= 5);
        Assert.Same(Gb(host.Session), seen);

        host.DetachLink();
        int after = Volatile.Read(ref frames);
        long version = host.FrameVersion;
        WaitFor(() => host.FrameVersion >= version + 3); // runs alone again
        Assert.Equal(after, Volatile.Read(ref frames));
    }

    [Fact]
    public async Task A_Script_Counts_Frames_A_Network_Partner_Hands_Out_In_Pieces()
    {
        // Both games keep using the cable (loop: SB = data, SC = control, wait for bit 7 to clear), so the link keeps
        // them in step; an idle cable would let the host run freely.
        static byte[] Repeat(byte data, byte control) =>
            [0x3E, data, 0xE0, 0x01, 0x3E, control, 0xE0, 0x02, 0xF0, 0x02, 0xCB, 0x7F, 0x20, 0xFA, 0x18, 0xF0];
        var (linkA, peer) = StreamLinks();
        using var host = new EmulatorHost(LinkSession(Repeat(0x99, 0x80), "listener")) { SoundEnabled = false };
        GameBoy partner = AcidBoy.Tests.GB.LinkTests.Create(Repeat(0x42, 0x81));
        host.AttachNetwork(linkA);
        peer.Attach(partner);
        using var stop = new CancellationTokenSource();
        // The partner reports a third of a frame at a time, less often than the host waits for it, so every call on
        // the host stops partway through a frame (as a GBA child following its parent's clock does).
        var driver = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                peer.Run(partner, 70224 / 3, 0);
                Thread.Sleep(15);
            }
        });
        try
        {
            host.Resume();
            long before = host.FramesRun;
            await host.RunScript([(0, 6)]).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(host.FramesRun - before >= 6);
        }
        finally
        {
            stop.Cancel();
            await driver;
            peer.Dispose();
        }
    }

    [Fact]
    public void A_Paused_Host_Keeps_Its_Partner_Informed_And_Reports_The_Link_Closing()
    {
        var (linkA, peer) = StreamLinks();
        peer.UnresponsiveTimeout = TimeSpan.FromSeconds(2);
        using var host = new EmulatorHost(Session()) { SoundEnabled = false };
        host.AttachNetwork(linkA);
        string? reason = "not raised";
        using var closed = new ManualResetEventSlim();
        host.LinkClosed += error =>
        {
            reason = error;
            closed.Set();
        };

        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(3)) // longer than the peer's timeout
        {
            peer.Poll();
            Thread.Sleep(20);
        }
        Assert.Equal(LinkState.Connected, peer.State);
        Assert.Equal(LinkActivity.Paused, peer.PeerActivity);

        peer.Dispose(); // the partner unplugs
        Assert.True(closed.Wait(5000));
        Assert.Null(reason); // a goodbye, not an error
        Assert.Null(host.Network);
        Assert.False(host.Linked);
    }

    // ------------------------------------------------------------------ save states

    private SaveStateStore FakeStore(EmulatorSession session) => SaveStateStore.For(Path.Combine(_folder, "states"), session);

    [Fact]
    public async Task A_Loaded_State_Brings_Back_The_Game_And_Shows_Its_Picture_While_Paused()
    {
        var session = FakeSession();
        var fake = (FakeEmulatorCore.Emulator)session.Emulator;
        var at = new DateTimeOffset(2026, 12, 10, 12, 31, 0, TimeSpan.Zero);
        using var host = new EmulatorHost(session) { SoundEnabled = false, Time = new FixedTime(at) };
        var store = FakeStore(session);
        Assert.True(host.CanUseStates);

        host.Resume();
        WaitFor(() => host.FrameVersion >= 3);
        host.Pause();
        int saved = fake.Frames;
        await host.SaveStateAsync(store, 2);
        Assert.Equal(at, store.List()[2].Header!.SavedAt);

        host.Resume();
        WaitFor(() => fake.Frames >= saved + 5);
        host.Pause();
        long version = host.FrameVersion;

        await host.LoadStateAsync(store, 2);
        Assert.Equal(saved, fake.Frames);
        Assert.True(host.FrameVersion > version); // published at once, though paused
        uint[] frame = [];
        host.CopyFrame(ref frame, out _, out _);
        Assert.Equal((uint)saved, frame[0]);
    }

    [Fact]
    public async Task Loading_An_Empty_Slot_Leaves_The_Game_Alone()
    {
        var session = FakeSession();
        var fake = (FakeEmulatorCore.Emulator)session.Emulator;
        using var host = new EmulatorHost(session) { SoundEnabled = false };
        host.Resume();
        WaitFor(() => fake.Frames >= 3);
        host.Pause();
        int frames = fake.Frames;
        await Assert.ThrowsAsync<StateException>(() => host.LoadStateAsync(FakeStore(session), 7));
        Assert.Equal(frames, fake.Frames);
    }

    [Fact]
    public async Task States_Are_Off_While_Linked()
    {
        using var host = new EmulatorHost(Session()) { SoundEnabled = false };
        host.AttachPartner(LinkSession([0x18, 0xFE], "partner"));
        var store = SaveStateStore.For(Path.Combine(_folder, "states"), host.Session);

        Assert.False(host.CanUseStates);
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => host.SaveStateAsync(store, 1));
        Assert.Equal("Save states are off while linked.", e.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.LoadStateAsync(store, 1));
        Assert.False(Directory.Exists(store.Folder));
    }

    // ------------------------------------------------------------------ mirrored network links

    /// <summary>A session of the shared Multiplayer test ROM (<see cref="MirroredLinkTests.Sender"/>), set up as a player.</summary>
    private EmulatorSession MirrorSession(string name, bool sender)
    {
        var session = new EmulatorSession(GBA.GbaTestRoms.Create(MirroredLinkTests.Sender()), Path.Combine(_folder, name + ".sav"), new EmulatorOptions());
        var gba = (AcidBoy.GBA.GameBoyAdvance)session.Emulator;
        gba.Interrupts.MasterEnable = false;
        gba.Io.Write16(0x134, 0);      // RCNT
        gba.Io.Write16(0x128, 0x6003); // SIOCNT: Multiplayer, 115200 bps
        if (sender) MirroredLinkTests.SetSender(gba);
        return session;
    }

    private static (NetworkLink Host, NetworkLink Join) MirrorLinks(EmulatorSession host, EmulatorSession join, TimeSpan oneWay)
    {
        var (a, b) = LatencyStream.CreatePair(oneWay);
        return (NetworkLink.Connect(_ => Task.FromResult(a), "HOST", host.RomSha1, isHost: true, "test", ConsoleFamily.GameBoyAdvance),
                NetworkLink.Connect(_ => Task.FromResult(b), "JOIN", join.RomSha1, isHost: false, "test", ConsoleFamily.GameBoyAdvance));
    }

    [Fact]
    public async Task Two_Hosts_Run_A_Mirrored_Link_Showing_And_Hearing_Only_Their_Own_Console()
    {
        Directory.CreateDirectory(_folder);
        var hostSession = MirrorSession("host", sender: true);
        var joinSession = MirrorSession("join", sender: false);
        var (hostLink, joinLink) = MirrorLinks(hostSession, joinSession, TimeSpan.FromMilliseconds(20));
        using var host = new EmulatorHost(hostSession) { SoundEnabled = false };
        using var join = new EmulatorHost(joinSession) { SoundEnabled = false };
        int hooked = 0;
        host.AttachNetwork(hostLink, _ => Interlocked.Increment(ref hooked));
        join.AttachNetwork(joinLink);
        Assert.NotNull(hostLink.MirrorPartnerFactory); // the host made one from its session
        host.Resume();
        join.Resume();

        WaitFor(() => hostLink.Mode == LinkMode.Mirrored && joinLink.Mode == LinkMode.Mirrored && hostLink.MirrorReady && joinLink.MirrorReady);
        long start = host.FramesRun;
        // Scripted input counts mirrored frames, one per frame run.
        await host.RunScript([(1 << (int)Button.A, 30), (0, 30)]).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(host.FramesRun - start >= 60);
        WaitFor(() => host.FramesRun > start + 130 && join.FramesRun > start + 130, 20_000); // past two hash checks
        Assert.True(Volatile.Read(ref hooked) >= 130, $"the hook ran {hooked} times; link: {hostLink.State} {hostLink.Error}");

        Assert.Equal(LinkState.Connected, hostLink.State);
        Assert.Equal(LinkState.Connected, joinLink.State);
        Assert.Equal(hostLink.InputDelay, joinLink.InputDelay);
        uint[] frame = [];
        Assert.True(host.CopyFrame(0, ref frame, out int width, out _) > 0);
        Assert.Equal(240, width);
        host.CopyFrame(1, ref frame, out width, out _);
        Assert.Equal(0, width); // the partner's console stays hidden
        Assert.True(((ILinkPort)hostSession.Emulator).TransferRequests > 130);

        host.Dispose();
        join.Dispose();
        // Neither the hidden copies nor anything else wrote a file (the test ROM has no save chip).
        Assert.Empty(Directory.GetFileSystemEntries(_folder));
    }

    [Fact]
    public void A_Reset_During_A_Mirrored_Link_Ends_It()
    {
        Directory.CreateDirectory(_folder);
        var hostSession = MirrorSession("host", sender: true);
        var joinSession = MirrorSession("join", sender: false);
        var (hostLink, joinLink) = MirrorLinks(hostSession, joinSession, TimeSpan.Zero);
        using var host = new EmulatorHost(hostSession) { SoundEnabled = false };
        using var join = new EmulatorHost(joinSession) { SoundEnabled = false };
        string? closed = null;
        host.LinkClosed += error => closed = error;
        host.AttachNetwork(hostLink);
        join.AttachNetwork(joinLink);
        host.Resume();
        join.Resume();
        WaitFor(() => hostLink.MirrorReady && joinLink.MirrorReady);

        host.Reset();
        WaitFor(() => closed is not null);
        Assert.Contains("reset", closed);
        Assert.Null(host.Network);
        long frames = host.FramesRun;
        WaitFor(() => host.FramesRun > frames + 3); // runs on alone
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
