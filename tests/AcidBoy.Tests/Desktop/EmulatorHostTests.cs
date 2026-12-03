using AcidBoy.Core;
using AcidBoy.Core.Hardware;

namespace AcidBoy.Tests.Desktop;

public sealed class EmulatorHostTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "acidboy-host-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    // JR -2: loops forever, so frames keep coming.
    private EmulatorSession Session(byte type = 0x00, byte ramSizeCode = 0) =>
        new(TestRoms.Create(type, romBanks: 2, ramSizeCode: ramSizeCode, program: [0x18, 0xFE]),
            Path.Combine(_folder, "game.sav"), new GameBoyOptions());

    private EmulatorSession SgbSession(bool border) =>
        new(TestRoms.Create(0x00, romBanks: 2, program: [0x18, 0xFE], sgb: true),
            Path.Combine(_folder, "game.sav"), new GameBoyOptions { Model = HardwareModel.Sgb, SgbBorder = border });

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
        Assert.True(host.Session.GameBoy.Joypad.AnyPressed);

        host.SetButton(InputSource.Touch, Button.A, false);
        host.ReleaseAll(InputSource.Gamepad);
        Assert.Equal(0, host.Buttons);
    }

    [Fact]
    public void Pausing_And_Closing_Write_The_Battery_Save()
    {
        var host = new EmulatorHost(Session(type: 0x03, ramSizeCode: 0x02));
        var cartridge = host.Session.Cartridge;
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
        var before = host.Session.GameBoy;
        host.Reset();
        Assert.NotSame(before, host.Session.GameBoy);
        Assert.Same(Ppu.GrayPalette, host.Session.GameBoy.Ppu.DmgPalette);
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
        Assert.False(host.Session.GameBoy.Sgb!.BorderEnabled);
    }

    [Fact]
    public void Reset_With_Options_Changes_The_Hardware_Model()
    {
        using var host = new EmulatorHost(Session()) { SoundEnabled = false };
        Assert.Same(HardwareModel.Dmg, host.Session.GameBoy.Model);
        host.Reset(new GameBoyOptions { Model = HardwareModel.Cgb });
        Assert.Same(HardwareModel.Cgb, host.Session.GameBoy.Model);
        host.Reset(); // keeps the new options
        Assert.Same(HardwareModel.Cgb, host.Session.GameBoy.Model);
    }

    [Fact]
    public void Fast_Forward_Runs_Several_Frames_Per_Normal_Frame()
    {
        using var host = new EmulatorHost(Session()) { SoundEnabled = false, FastForward = 4 };
        host.Resume();
        WaitFor(() => host.FrameVersion >= 10);
        host.Pause();
        // Frames shown keep the normal pace; each one stands for four the console ran.
        long cycles = host.Session.GameBoy.Bus.ElapsedDots;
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
}
