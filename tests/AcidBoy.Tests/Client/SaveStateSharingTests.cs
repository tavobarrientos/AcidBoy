using AcidBoy.Client.SaveStates;
using AcidBoy.Core;

namespace AcidBoy.Tests.Client;

/// <summary>Moving states between devices: <see cref="SaveStateStore.Export"/>, <see cref="SaveStateStore.Import"/> and file names.</summary>
public sealed class SaveStateSharingTests : IDisposable
{
    private static readonly byte[] Sha1 = [.. Enumerable.Range(1, 20).Select(i => (byte)i)];
    private static readonly DateTimeOffset At = new(2026, 12, 10, 12, 31, 0, TimeSpan.Zero);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "acidboy-sharing-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private SaveStateStore Store(string device, byte[]? sha1 = null) => new(Path.Combine(_folder, device), sha1 ?? Sha1, null);

    private static SaveStateHeader Header(DateTimeOffset at, byte[]? sha1 = null) =>
        new(ConsoleFamily.GameBoyAdvance, sha1 ?? Sha1, at, "test", [1, 2, 3]);

    private static byte[] Exported(SaveStateStore store, int slot)
    {
        using var memory = new MemoryStream();
        store.Export(slot, memory);
        return memory.ToArray();
    }

    internal static byte[] StateBytes(byte[]? sha1 = null, int size = 4000)
    {
        using var memory = new MemoryStream();
        SaveStateFile.Write(memory, Header(At, sha1), Enumerable.Range(0, size).Select(i => (byte)(i * 7)).ToArray());
        return memory.ToArray();
    }

    /// <summary>A stream that reads a few bytes at a time and can't seek, like a phone's file picker.</summary>
    private sealed class TrickleStream(byte[] bytes) : Stream
    {
        private int _position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = Math.Min(Math.Min(count, 7), bytes.Length - _position);
            Array.Copy(bytes, _position, buffer, offset, n);
            _position += n;
            return n;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void An_Exported_State_Imports_On_Another_Device_Byte_For_Byte()
    {
        var desktop = Store("desktop");
        desktop.Write(3, Header(At), [9, 8, 7, 6]);
        byte[] file = Exported(desktop, 3);
        Assert.Equal(File.ReadAllBytes(desktop.PathFor(3)), file);

        var phone = Store("phone");
        var header = phone.Import(new TrickleStream(file), 5);
        Assert.Equal(At, header.SavedAt);
        Assert.Equal(file, File.ReadAllBytes(phone.PathFor(5)));
        var (read, state) = phone.Read(5);
        Assert.Equal(At, read.SavedAt);
        Assert.Equal([9, 8, 7, 6], state);
        Assert.Equal(["5.state"], Directory.GetFiles(phone.Folder).Select(Path.GetFileName));
    }

    [Fact]
    public void Exporting_An_Empty_Slot_Says_So()
    {
        var e = Assert.Throws<StateException>(() => Exported(Store("desktop"), 4));
        Assert.Equal("State slot 4 is empty.", e.Message);
        Assert.Throws<StateException>(() => Exported(Store("desktop"), SaveStateStore.AutoSlot));
    }

    [Fact]
    public void A_State_Of_Another_Game_Is_Refused_And_Nothing_Is_Written()
    {
        var phone = Store("phone");
        var e = Assert.Throws<StateException>(() => phone.Import(new MemoryStream(StateBytes(new byte[20])), 2));
        Assert.Equal("This state is for another game.", e.Message);
        Assert.False(phone.Exists(2));
    }

    [Fact]
    public void A_Damaged_File_Is_Refused_And_The_Slot_Kept()
    {
        var phone = Store("phone");
        phone.Write(2, Header(At), [1, 2]);
        byte[] good = StateBytes();

        byte[] truncated = good[..(good.Length - 40)];
        Assert.Contains("damaged", Assert.Throws<StateException>(() => phone.Import(new MemoryStream(truncated), 2)).Message);

        // Magic 4, version 2, family 1, SHA-1 1 + 20, date 8, "test" 1 + 4, thumbnail 4 + 3, state length 4: then Brotli.
        const int payload = 52;
        byte[] shorter = (byte[])good.Clone();
        shorter[payload - 4] ^= 0x01; // the uncompressed length, one byte off: the payload has more
        Assert.Contains("damaged", Assert.Throws<StateException>(() => phone.Import(new MemoryStream(shorter), 2)).Message);

        byte[] flipped = (byte[])good.Clone();
        for (int i = payload; i < payload + 4; i++) flipped[i] ^= 0x5A; // the Brotli stream's own header
        Assert.Contains("damaged", Assert.Throws<StateException>(() => phone.Import(new MemoryStream(flipped), 2)).Message);

        // A garbled length in front of the app version.
        byte[] garbledHeader = [.. "ACBS"u8, 1, 0, 2, 20, .. Sha1, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];
        Assert.Contains("damaged", Assert.Throws<StateException>(() => phone.Import(new MemoryStream(garbledHeader), 2)).Message);

        Assert.Equal([1, 2], phone.Read(2).State);
        Assert.Equal(["2.state"], Directory.GetFiles(phone.Folder).Select(Path.GetFileName));
    }

    [Fact]
    public void A_File_That_Is_Not_A_State_Is_Refused()
    {
        var phone = Store("phone");
        var e = Assert.Throws<StateException>(() => phone.Import(new MemoryStream("PNG and more bytes"u8.ToArray()), 1));
        Assert.Equal("This file isn't an AcidBoy save state.", e.Message);
        Assert.Throws<StateException>(() => phone.Import(new MemoryStream([]), 1));
        Assert.False(phone.Exists(1));
    }

    [Fact]
    public void A_State_From_A_Newer_Version_Is_Refused()
    {
        byte[] newer = StateBytes();
        newer[4] = 99;
        var e = Assert.Throws<StateException>(() => Store("phone").Import(new MemoryStream(newer), 1));
        Assert.Contains("newer version", e.Message);
    }

    [Fact]
    public void Importing_Replaces_A_Filled_Slot()
    {
        var phone = Store("phone");
        phone.Write(7, Header(At.AddDays(-1)), [1]);
        phone.Import(new MemoryStream(StateBytes()), 7);
        Assert.Equal(At, phone.Header(7)!.SavedAt);
        Assert.Equal(4000, phone.Read(7).State.Length);
    }

    [Fact]
    public void The_Auto_Slot_Exports_And_Imports()
    {
        var desktop = Store("desktop");
        desktop.Write(SaveStateStore.AutoSlot, Header(At), [5]);
        var phone = Store("phone");
        phone.Import(new MemoryStream(Exported(desktop, SaveStateStore.AutoSlot)), SaveStateStore.AutoSlot);
        Assert.Equal([5], phone.Read(SaveStateStore.AutoSlot).State);
        Assert.Throws<ArgumentOutOfRangeException>(() => phone.Import(new MemoryStream(StateBytes()), 10));
    }

    [Fact]
    public void Check_Reads_A_File_Without_Writing_It()
    {
        Directory.CreateDirectory(_folder);
        string path = Path.Combine(_folder, "x.state");
        File.WriteAllBytes(path, StateBytes());
        var phone = Store("phone");
        Assert.Equal(At, phone.Check(path).SavedAt);
        Assert.False(Directory.Exists(phone.Folder));
        Assert.Throws<StateException>(() => Store("other", new byte[20]).Check(path));
        Assert.Throws<StateException>(() => phone.Check(Path.Combine(_folder, "missing.state")));
    }

    [Theory]
    [InlineData(3, "Pokemon Emerald", "Pokemon Emerald - slot 3 - 2026-12-10 12.31.state")]
    [InlineData(0, "TETRIS", "TETRIS - auto - 2026-12-10 12.31.state")]
    [InlineData(1, "Zelda: Link's \"Awakening\" DX?", "Zelda Link's Awakening DX - slot 1 - 2026-12-10 12.31.state")]
    [InlineData(9, "a/b\\c|d*e<f>g", "a b c d e f g - slot 9 - 2026-12-10 12.31.state")]
    [InlineData(2, "  ...  ", "AcidBoy - slot 2 - 2026-12-10 12.31.state")]
    [InlineData(2, "", "AcidBoy - slot 2 - 2026-12-10 12.31.state")]
    [InlineData(4, "Tab\there\u0001", "Tab here - slot 4 - 2026-12-10 12.31.state")]
    [InlineData(5, "Pokémon Ruby.", "Pokémon Ruby - slot 5 - 2026-12-10 12.31.state")]
    public void Suggested_Names_Are_Safe_On_Every_System(int slot, string title, string expected)
    {
        Assert.Equal(expected, SaveStateStore.SuggestedName(slot, title, At));
    }

    [Fact]
    public void Suggested_Names_Use_The_Time_Given_And_Stay_Short()
    {
        var local = new DateTimeOffset(2026, 1, 2, 3, 4, 59, TimeSpan.FromHours(-6));
        Assert.Equal("G - slot 1 - 2026-01-02 03.04.state", SaveStateStore.SuggestedName(1, "G", local));
        string name = SaveStateStore.SuggestedName(1, new string('x', 300), At);
        Assert.True(name.Length < 120);
        Assert.Equal(-1, name.IndexOfAny(['<', '>', ':', '"', '/', '\\', '|', '?', '*']));
    }
}
