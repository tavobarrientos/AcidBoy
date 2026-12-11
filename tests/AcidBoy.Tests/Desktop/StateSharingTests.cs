using AcidBoy.Client.SaveStates;
using AcidBoy.Core;
using AcidBoy.Desktop;
using AcidBoy.Desktop.Ui;
using AcidBoy.Tests.Client;

namespace AcidBoy.Tests.Desktop;

/// <summary>Exporting and importing state files on the desktop: <see cref="DesktopStates"/>, the folder picker, the setting.</summary>
public sealed class StateSharingTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 10, 12, 31, 0, TimeSpan.Zero);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "acidboy-desktop-sharing-" + Guid.NewGuid().ToString("N"));

    public StateSharingTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private Settings NewSettings(string device = "pc") => new() { StatesFolder = Path.Combine(_dir, device, "states") };

    private EmulatorSession FakeSession() =>
        new(FakeEmulatorCore.Rom(), Path.Combine(_dir, "fake.sav"), new EmulatorOptions(), new EmulatorFactory(new FakeEmulatorCore()));

    private (DesktopStates States, EmulatorSession Session) Open(Settings settings)
    {
        var states = new DesktopStates(settings, new FixedTime(Noon));
        var session = FakeSession();
        states.Open(session);
        return (states, session);
    }

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_dir, name)).FullName;

    [Fact]
    public void An_Exported_State_Imports_On_Another_Computer_And_Loads()
    {
        var settings = NewSettings();
        var (pc, session) = Open(settings);
        for (int i = 0; i < 4; i++) session.Emulator.RunFrame();
        pc.Save(3, linked: false);

        string usb = Folder("usb");
        var (exported, message) = pc.Export(3, usb);
        Assert.True(exported, message);
        string file = Path.Combine(usb, SaveStateStore.SuggestedName(3, session.DisplayName, Noon));
        Assert.Equal($"Exported to {file}", message);
        Assert.Equal(File.ReadAllBytes(pc.Store!.PathFor(3)), File.ReadAllBytes(file));
        Assert.Equal(usb, settings.StatesExportFolder); // remembered
        Assert.Single(Directory.GetFiles(usb)); // no temporary file left

        var (laptop, other) = Open(NewSettings("laptop"));
        Assert.Equal(Noon, laptop.CheckImport(file, linked: false).Header!.SavedAt);
        Assert.Equal((true, $"Imported {Path.GetFileName(file)} into slot 6"), laptop.Import(file, 6, linked: false));
        Assert.True(laptop.Load(6, linked: false, reset: () => Assert.Fail("no reset")).Applied);
        Assert.Equal(4, ((FakeEmulatorCore.Emulator)other.Emulator).Frames);
    }

    [Fact]
    public void Export_Works_While_Linked_But_Import_Does_Not()
    {
        var (states, _) = Open(NewSettings());
        states.Save(1, linked: false);
        string usb = Folder("usb");
        Assert.True(states.Export(1, usb).Exported);
        string file = Directory.GetFiles(usb).Single();

        Assert.Equal((null, DesktopStates.LinkedMessage), states.CheckImport(file, linked: true));
        Assert.Equal((false, DesktopStates.LinkedMessage), states.Import(file, 2, linked: true));
        Assert.False(states.Store!.Exists(2));
    }

    [Fact]
    public void An_Empty_Slot_Or_No_Game_Exports_Nothing()
    {
        var (states, _) = Open(NewSettings());
        string usb = Folder("usb");
        Assert.Equal((false, "State slot 2 is empty."), states.Export(2, usb));
        Assert.Empty(Directory.GetFiles(usb));
        Assert.False(new DesktopStates(NewSettings()).Export(1, usb).Exported);
    }

    [Fact]
    public void Another_Games_State_Or_A_Damaged_File_Is_Refused_Before_The_Slot_Is_Chosen()
    {
        var (states, _) = Open(NewSettings());
        string other = Path.Combine(_dir, "other.state");
        File.WriteAllBytes(other, SaveStateSharingTests.StateBytes(new byte[20]));
        Assert.Equal((null, "This state is for another game."), states.CheckImport(other, linked: false));
        Assert.Equal((false, "This state is for another game."), states.Import(other, 1, linked: false));

        string junk = Path.Combine(_dir, "junk.state");
        File.WriteAllText(junk, "hello");
        Assert.Equal("This file isn't an AcidBoy save state.", states.CheckImport(junk, linked: false).Message);
        Assert.False(states.Import(Path.Combine(_dir, "missing.state"), 1, linked: false).Imported);
        Assert.False(states.Store!.Exists(1));
    }

    [Fact]
    public void The_Export_Folder_Is_The_Last_Used_While_It_Exists()
    {
        var settings = NewSettings();
        var states = new DesktopStates(settings);
        string documents = states.ExportFolder();
        Assert.True(Directory.Exists(documents));

        settings.StatesExportFolder = Folder("exports");
        Assert.Equal(settings.StatesExportFolder, states.ExportFolder());
        settings.StatesExportFolder = Path.Combine(_dir, "gone");
        Assert.Equal(documents, states.ExportFolder());
    }

    [Fact]
    public void The_Export_Folder_Setting_Is_Trimmed_Kept_And_Restored()
    {
        string path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, """{ "StatesExportFolder": "  D:\\exports  " }""");
        Assert.Equal("D:\\exports", Settings.Load(path).StatesExportFolder);

        File.WriteAllText(path, """{ "StatesExportFolder": null }""");
        Assert.Equal("", Settings.Load(path).StatesExportFolder);

        var settings = new Settings { StatesExportFolder = Folder("exports") };
        settings.Save(path);
        Assert.Equal(settings.StatesExportFolder, Settings.Load(path).StatesExportFolder);
        settings.RestoreDefaults();
        Assert.Equal("", settings.StatesExportFolder);
    }

    [Fact]
    public void The_Folder_Picker_Lists_Folders_Only_With_Use_This_Folder_First()
    {
        string root = Folder("pick");
        Directory.CreateDirectory(Path.Combine(root, "b"));
        Directory.CreateDirectory(Path.Combine(root, "a"));
        File.WriteAllText(Path.Combine(root, "game.gb"), "");
        File.WriteAllText(Path.Combine(root, "x.state"), "");
        string? chosen = null;

        var picker = FileBrowserScreen.ChooseFolder(root, folder => chosen = folder, "Export to");
        picker.OnShow();
        Assert.Equal([FileBrowserScreen.UseFolderLabel, "..", "a/", "b/"], picker.Items.Select(i => i.Label));
        Assert.Equal(0, picker.Selected);

        picker.Items[2].Activate!(); // into a/
        Assert.Equal([FileBrowserScreen.UseFolderLabel, "..", "(no folders here)"], picker.Items.Select(i => i.Label));
        Assert.False(picker.Items[2].IsEnabled);
        picker.Items[0].Activate!();
        Assert.Equal(Path.Combine(root, "a"), chosen);
    }

    [Fact]
    public void The_Import_Browser_Lists_Only_State_Files()
    {
        string root = Folder("pick");
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        File.WriteAllText(Path.Combine(root, "game.gb"), "");
        File.WriteAllText(Path.Combine(root, "Tetris - slot 1.STATE"), "");
        string? chosen = null;

        var browser = new FileBrowserScreen(root, file => chosen = file, "Import state", [".state"], "(no states or folders here)");
        browser.OnShow();
        Assert.Equal(["..", "sub/", "Tetris - slot 1.STATE"], browser.Items.Select(i => i.Label));
        browser.Items[2].Activate!();
        Assert.Equal(Path.Combine(root, "Tetris - slot 1.STATE"), chosen);

        browser.Items[1].Activate!();
        Assert.Equal(["..", "(no states or folders here)"], browser.Items.Select(i => i.Label));
        Assert.Equal(0, browser.Selected); // on the way back up, not on the placeholder
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
