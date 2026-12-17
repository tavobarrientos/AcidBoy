using AcidBoy.GB.Hardware;
using AcidBoy.Desktop;
using AcidBoy.Desktop.Input;
using Raylib_cs;

namespace AcidBoy.Tests.Desktop;

public sealed class SettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "acidboy-tests-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_dir, "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Missing_File_Gives_Defaults()
    {
        var settings = Settings.Load(FilePath);
        Assert.Equal("auto", settings.Model);
        Assert.Null(settings.GetModel());
        Assert.Equal([KeyboardKey.X], settings.KeysFor(InputAction.A));
        Assert.Empty(settings.RecentRoms);
        Assert.Null(settings.GbaBiosPath);
    }

    [Fact]
    public void Settings_Round_Trip_Through_Json()
    {
        var settings = new Settings
        {
            Model = "sgb",
            DmgPalette = "Pocket",
            SgbBorder = false,
            WindowScale = 3,
            Volume = 40,
            FastForwardSpeed = 8,
        };
        settings.KeyBindings[InputAction.A] = [KeyboardKey.K];
        settings.PadBindings[InputAction.A] = [PadInput.South];
        settings.ControllerPlayers["0300abcd/serial"] = 2;
        settings.StickThreshold = 30;
        settings.Rumble = false;
        settings.AddRecentRom(Path.Combine(_dir, "game.gb"));
        settings.Save(FilePath);

        string json = File.ReadAllText(FilePath);
        Assert.Contains("\"K\"", json); // enums are stored by name, so the file is hand-editable

        var loaded = Settings.Load(FilePath);
        Assert.Same(HardwareModel.Sgb, loaded.GetModel());
        Assert.Equal("Pocket", loaded.DmgPalette);
        Assert.False(loaded.SgbBorder);
        Assert.Equal(3, loaded.WindowScale);
        Assert.Equal(40, loaded.Volume);
        Assert.Equal(8, loaded.FastForwardSpeed);
        Assert.Equal([KeyboardKey.K], loaded.KeysFor(InputAction.A));
        Assert.Equal([PadInput.South], loaded.PadInputsFor(InputAction.A));
        Assert.Equal(2, loaded.ControllerPlayers["0300abcd/serial"]);
        Assert.Equal(30, loaded.StickThreshold);
        Assert.False(loaded.Rumble);
        Assert.Equal(Path.Combine(_dir, "game.gb"), Assert.Single(loaded.RecentRoms));
        Assert.Equal(_dir, loaded.LastRomDirectory);
    }

    [Fact]
    public void Corrupt_File_Falls_Back_To_Defaults()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{ this is not json");
        var settings = Settings.Load(FilePath);
        Assert.Equal(100, settings.Volume);
    }

    [Fact]
    public void Old_Or_Edited_Files_Are_Normalized()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, """
            {
              "Model": "virtualboy",
              "WindowScale": 99,
              "Volume": -5,
              "FastForwardSpeed": 1,
              "KeyBindings": { "A": [ "K" ] },
              "PadBindings": { "B": [ "North" ] },
              "StickThreshold": 5
            }
            """);

        var settings = Settings.Load(FilePath);
        Assert.Equal("auto", settings.Model);
        Assert.Equal(10, settings.WindowScale);
        Assert.Equal(0, settings.Volume);
        Assert.Equal(2, settings.FastForwardSpeed);
        Assert.Equal([KeyboardKey.K], settings.KeysFor(InputAction.A));
        Assert.Equal([KeyboardKey.Enter], settings.KeysFor(InputAction.Start)); // missing binding restored
        Assert.Equal([PadInput.North], settings.PadInputsFor(InputAction.B));
        Assert.Equal([PadInput.East], settings.PadInputsFor(InputAction.A));
        Assert.Equal(20, settings.StickThreshold);
    }

    [Fact]
    public void Files_From_Before_L_And_R_Get_Their_Default_Bindings()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, """
            {
              "KeyBindings": { "FastForward": [ "Tab" ] },
              "PadBindings": { "FastForward": [ "RightShoulder", "RightTrigger" ] }
            }
            """);

        var settings = Settings.Load(FilePath);
        Assert.Equal([KeyboardKey.A], settings.KeysFor(InputAction.L));
        Assert.Equal([KeyboardKey.S], settings.KeysFor(InputAction.R));
        Assert.Equal([PadInput.LeftShoulder], settings.PadInputsFor(InputAction.L));
        Assert.Equal([PadInput.RightShoulder], settings.PadInputsFor(InputAction.R));
        Assert.Equal([PadInput.RightShoulder, PadInput.RightTrigger], settings.PadInputsFor(InputAction.FastForward));
        Assert.Equal([KeyboardKey.Tab], settings.KeysFor(InputAction.FastForward));
    }

    [Fact]
    public void The_Gba_Bios_Path_Round_Trips_And_Blank_Means_Built_In()
    {
        var bios = Path.Combine(_dir, "gba_bios.bin");
        new Settings { GbaBiosPath = bios }.Save(FilePath);
        Assert.Equal(bios, Settings.Load(FilePath).GbaBiosPath);

        File.WriteAllText(FilePath, """{ "GbaBiosPath": "  " }""");
        Assert.Null(Settings.Load(FilePath).GbaBiosPath);
    }

    [Fact]
    public void The_Fast_Network_Link_Is_On_Unless_Turned_Off()
    {
        Assert.True(new Settings().FastNetworkLink);

        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, """
            { "Volume": 50 }
            """);
        Assert.True(Settings.Load(FilePath).FastNetworkLink); // files from before the setting offer it

        new Settings { FastNetworkLink = false }.Save(FilePath);
        var loaded = Settings.Load(FilePath);
        Assert.False(loaded.FastNetworkLink);

        loaded.RestoreDefaults();
        Assert.True(loaded.FastNetworkLink);
    }

    [Fact]
    public void Restore_Defaults_Goes_Back_To_The_Built_In_Bios()
    {
        var settings = new Settings { GbaBiosPath = Path.Combine(_dir, "gba_bios.bin") };

        settings.RestoreDefaults();

        Assert.Null(settings.GbaBiosPath);
    }

    [Fact]
    public void Recent_Roms_Are_Deduplicated_Most_Recent_First_And_Capped()
    {
        var settings = new Settings();
        for (int i = 0; i < 12; i++) settings.AddRecentRom(Path.Combine(_dir, $"rom{i}.gb"));
        settings.AddRecentRom(Path.Combine(_dir, "rom5.gb"));

        Assert.Equal(Settings.MaxRecentRoms, settings.RecentRoms.Count);
        Assert.Equal(Path.Combine(_dir, "rom5.gb"), settings.RecentRoms[0]);
        Assert.Single(settings.RecentRoms, p => p.EndsWith("rom5.gb"));
        Assert.DoesNotContain(settings.RecentRoms, p => p.EndsWith("rom0.gb")); // oldest dropped
    }

    [Fact]
    public void Restore_Defaults_Keeps_Recent_Roms()
    {
        var settings = new Settings { Volume = 10, Model = "dmg" };
        settings.KeyBindings[InputAction.B] = [KeyboardKey.L];
        settings.AddRecentRom(Path.Combine(_dir, "keep.gb"));

        settings.RestoreDefaults();

        Assert.Equal(100, settings.Volume);
        Assert.Equal("auto", settings.Model);
        Assert.Equal([KeyboardKey.Z], settings.KeysFor(InputAction.B));
        Assert.Single(settings.RecentRoms);
    }

    [Fact]
    public void Every_Named_Palette_Resolves()
    {
        foreach (var (name, colors) in DmgPalettes.All)
            Assert.Same(colors, DmgPalettes.Get(name.ToLowerInvariant()));
        Assert.Same(AcidBoy.GB.Ppu.GreenPalette, DmgPalettes.Get("unknown"));
    }
}
