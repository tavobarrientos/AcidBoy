using AcidBoy.Client;
using AcidBoy.Client.SaveStates;
using AcidBoy.Core;

namespace AcidBoy.Tests.Client;

public sealed class SaveStateStoreTests : IDisposable
{
    private static readonly byte[] Sha1 = [.. Enumerable.Range(1, 20).Select(i => (byte)i)];
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "acidboy-states-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private SaveStateStore Store(byte[]? sha1 = null, string? sav = null) =>
        new(Path.Combine(_folder, "game"), sha1 ?? Sha1, sav);

    private static SaveStateHeader Header(DateTimeOffset at, byte[]? sha1 = null) =>
        new(ConsoleFamily.GameBoyAdvance, sha1 ?? Sha1, at, "test", [1, 2, 3]);

    private static readonly DateTimeOffset At = new(2026, 12, 10, 12, 31, 0, TimeSpan.Zero);

    [Fact]
    public void Slots_Are_Named_By_Number_And_The_Folder_Is_Made_On_The_First_Write()
    {
        var store = Store();
        Assert.Equal(Path.Combine(store.Folder, "auto.state"), store.PathFor(SaveStateStore.AutoSlot));
        Assert.Equal(Path.Combine(store.Folder, "3.state"), store.PathFor(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.PathFor(10));
        Assert.False(Directory.Exists(store.Folder));

        store.Write(3, Header(At), [9, 8, 7]);
        Assert.True(store.Exists(3));
        Assert.False(store.Exists(4));
    }

    [Fact]
    public void The_List_Has_Auto_Then_Nine_Slots_With_Headers_For_Filled_Ones()
    {
        var store = Store();
        Assert.All(store.List(), slot => Assert.True(slot.IsEmpty));

        store.Write(SaveStateStore.AutoSlot, Header(At), [1]);
        store.Write(9, Header(At.AddMinutes(1)), [2]);
        var slots = store.List();
        Assert.Equal(Enumerable.Range(0, 10), slots.Select(s => s.Slot));
        Assert.Equal(At, slots[0].Header!.SavedAt);
        Assert.Equal(At.AddMinutes(1), slots[9].Header!.SavedAt);
        Assert.All(slots.Skip(1).Take(8), slot => Assert.Null(slot.Header));
    }

    [Fact]
    public void Writing_Replaces_A_Slot_Whole_And_Leaves_No_Temporary_File()
    {
        var store = Store();
        store.Write(1, Header(At), [1, 1, 1]);
        store.Write(1, Header(At.AddHours(1)), [2, 2]);

        var (header, state) = store.Read(1);
        Assert.Equal(At.AddHours(1), header.SavedAt);
        Assert.Equal([2, 2], state);
        Assert.Equal(["1.state"], Directory.GetFiles(store.Folder).Select(Path.GetFileName));
    }

    [Fact]
    public void A_Damaged_File_Lists_As_Empty_And_Refuses_To_Load()
    {
        var store = Store();
        store.Write(2, Header(At), new byte[1000]);
        byte[] bytes = File.ReadAllBytes(store.PathFor(2));
        File.WriteAllBytes(store.PathFor(2), bytes[..(bytes.Length / 2)]);
        File.WriteAllBytes(store.PathFor(3), "not a state"u8.ToArray());

        Assert.Null(store.List()[3].Header);
        Assert.Throws<StateException>(() => store.Read(2));
        Assert.Throws<StateException>(() => store.Read(3));
    }

    [Fact]
    public void An_Empty_Slot_Refuses_To_Load()
    {
        var e = Assert.Throws<StateException>(() => Store().Read(5));
        Assert.Contains("5", e.Message);
    }

    [Fact]
    public void A_State_Of_Another_Rom_Is_Refused()
    {
        var store = Store();
        byte[] other = new byte[20];
        store.Write(4, Header(At, other), [1]);

        Assert.Null(store.List()[4].Header);
        var e = Assert.Throws<StateException>(() => store.Read(4));
        Assert.Contains("another game", e.Message);
    }

    [Fact]
    public void Delete_Empties_A_Slot()
    {
        var store = Store();
        store.Write(6, Header(At), [1]);
        store.Delete(6);
        Assert.False(store.Exists(6));
        store.Delete(6); // already gone: nothing happens
    }

    [Fact]
    public void The_Battery_Save_Is_Backed_Up_Once_Per_Store()
    {
        Directory.CreateDirectory(_folder);
        string sav = Path.Combine(_folder, "game.sav");
        File.WriteAllBytes(sav, [1]);
        var store = Store(sav: sav);

        store.BackupBatterySaveOnce();
        Assert.Equal([1], File.ReadAllBytes(sav + ".bak"));

        File.WriteAllBytes(sav, [2]);
        store.BackupBatterySaveOnce();
        Assert.Equal([1], File.ReadAllBytes(sav + ".bak")); // the first copy stays

        Store(sav: sav).BackupBatterySaveOnce(); // a new store (the game opened again) backs up again
        Assert.Equal([2], File.ReadAllBytes(sav + ".bak"));
    }

    [Fact]
    public void Without_A_Battery_Save_Nothing_Is_Backed_Up()
    {
        string sav = Path.Combine(_folder, "none.sav");
        Store(sav: sav).BackupBatterySaveOnce();
        Store(sav: null).BackupBatterySaveOnce();
        Assert.False(File.Exists(sav + ".bak"));
    }

    [Fact]
    public void A_Games_Folder_Is_Its_Sha1_In_Lower_Case_Hex()
    {
        var session = new EmulatorSession(FakeEmulatorCore.Rom(), Path.Combine(_folder, "fake.sav"), new EmulatorOptions(),
            new EmulatorFactory(new FakeEmulatorCore()));
        var store = SaveStateStore.For(Path.Combine(_folder, "states"), session);
        Assert.Equal(Path.Combine(_folder, "states", Convert.ToHexString(session.RomSha1).ToLowerInvariant()), store.Folder);
    }

    [Fact]
    public void A_State_The_Core_Refuses_Puts_The_Game_Back_As_It_Was()
    {
        var session = new EmulatorSession(FakeEmulatorCore.Rom(), Path.Combine(_folder, "fake.sav"), new EmulatorOptions(),
            new EmulatorFactory(new FakeEmulatorCore()));
        var fake = (FakeEmulatorCore.Emulator)session.Emulator;
        for (int i = 0; i < 5; i++) fake.RunFrame();
        var header = new SaveStateHeader(ConsoleFamily.GameBoyAdvance, session.RomSha1, At, "test", []);
        var writer = new StateWriter();
        writer.BeginChunk("FAKE", 1);
        writer.Write(99); // the frame count, then no picture: the core fails partway
        writer.EndChunk();
        bool reset = false;

        Assert.Throws<StateException>(() => SaveStateStore.Apply(session, header, writer.ToArray(), () => reset = true));
        Assert.Equal(5, fake.Frames);
        Assert.False(reset);

        var other = header with { RomSha1 = new byte[20] };
        Assert.Throws<StateException>(() => SaveStateStore.Apply(session, other, writer.ToArray(), () => reset = true));
        Assert.False(reset);
    }
}
