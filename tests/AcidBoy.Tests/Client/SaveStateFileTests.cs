using AcidBoy.Client;
using AcidBoy.Client.SaveStates;
using AcidBoy.Core;

namespace AcidBoy.Tests.Client;

public class SaveStateFileTests
{
    [Fact]
    public void Values_And_Arrays_Round_Trip_In_Nested_Chunks()
    {
        var w = new StateWriter(16);
        w.BeginChunk("TOP ", 2);
        w.Write(true);
        w.Write((byte)0xAB);
        w.Write((sbyte)-5);
        w.Write((ushort)0xBEEF);
        w.Write(-123456);
        w.Write(0xDEADBEEFu);
        w.Write(-9_000_000_000L);
        w.Write(1.5f);
        w.Write(Math.PI);
        w.Write("héllo");
        w.BeginChunk("IN  ", 1);
        w.Write(new uint[] { 1, 2, 3 });
        w.EndChunk();
        w.Write(new byte[300]);
        w.EndChunk();

        var r = new StateReader(w.ToArray());
        Assert.Equal(2, r.OpenChunk("TOP ", 2));
        Assert.True(r.ReadBool());
        Assert.Equal(0xAB, r.ReadByte());
        Assert.Equal(-5, r.ReadSByte());
        Assert.Equal(0xBEEF, r.ReadUInt16());
        Assert.Equal(-123456, r.ReadInt32());
        Assert.Equal(0xDEADBEEFu, r.ReadUInt32());
        Assert.Equal(-9_000_000_000L, r.ReadInt64());
        Assert.Equal(1.5f, r.ReadSingle());
        Assert.Equal(Math.PI, r.ReadDouble());
        Assert.Equal("héllo", r.ReadString());
        r.OpenChunk("IN  ", 1);
        var three = new uint[3];
        r.ReadInto<uint>(three);
        Assert.Equal([1u, 2u, 3u], three);
        r.EndChunk();
        Assert.Equal(300, r.ReadArray<byte>().Length);
        r.EndChunk();
        Assert.False(r.HasMore);
    }

    [Fact]
    public void A_Reader_Skips_Unknown_Chunks_And_Unread_Fields()
    {
        var w = new StateWriter();
        w.BeginChunk("NEW ", 1);
        w.Write(42);
        w.EndChunk();
        w.BeginChunk("CPU ", 1);
        w.Write(7);
        w.Write(99); // a field a newer build appended
        w.EndChunk();
        w.BeginChunk("PPU ", 1);
        w.Write(8);
        w.EndChunk();

        var r = new StateReader(w.ToArray());
        r.OpenChunk("CPU ", 1);
        Assert.Equal(7, r.ReadInt32());
        r.EndChunk();
        r.OpenChunk("PPU ", 1);
        Assert.Equal(8, r.ReadInt32());
        r.EndChunk();
    }

    [Fact]
    public void A_Newer_Chunk_Version_Is_Refused()
    {
        var w = new StateWriter();
        w.BeginChunk("CPU ", 3);
        w.EndChunk();
        var e = Assert.Throws<StateException>(() => new StateReader(w.ToArray()).OpenChunk("CPU ", 2));
        Assert.Contains("newer", e.Message);
    }

    [Fact]
    public void Missing_Chunks_Wrong_Sizes_And_Truncation_Are_Refused()
    {
        var w = new StateWriter();
        w.BeginChunk("RAM ", 1);
        w.Write(new byte[16]);
        w.EndChunk();
        byte[] data = w.ToArray();

        Assert.Throws<StateException>(() => new StateReader(data).OpenChunk("CPU ", 1));
        Assert.Null(new StateReader(data).TryOpenChunk("CPU ", 1));

        var r = new StateReader(data);
        r.OpenChunk("RAM ", 1);
        Assert.Throws<StateException>(() => r.ReadInto<byte>(new byte[32]));

        var cut = new StateReader(data[..^4]);
        Assert.Throws<StateException>(() => cut.OpenChunk("RAM ", 1));
    }

    [Fact]
    public void A_Read_Past_The_End_Of_A_Chunk_Is_Refused()
    {
        var w = new StateWriter();
        w.BeginChunk("A   ", 1);
        w.Write((byte)1);
        w.EndChunk();
        w.BeginChunk("B   ", 1);
        w.Write(0);
        w.EndChunk();

        var r = new StateReader(w.ToArray());
        r.OpenChunk("A   ", 1);
        Assert.Throws<StateException>(() => r.ReadInt32());
    }

    [Fact]
    public void A_File_Round_Trips_Its_Header_Thumbnail_And_State()
    {
        var factory = new EmulatorFactory(new FakeEmulatorCore());
        var session = new EmulatorSession(FakeEmulatorCore.Rom(), Path.Combine(Path.GetTempPath(), "acidboy-fake.sav"), new EmulatorOptions(), factory);
        IEmulator emulator = session.Emulator;
        for (int i = 0; i < 5; i++)
            emulator.RunFrame();

        var now = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        var (header, state) = SaveStateFile.Capture(emulator, session.RomSha1, now);
        var file = new MemoryStream();
        SaveStateFile.Write(file, header, state);

        file.Position = 0;
        SaveStateHeader quick = SaveStateFile.ReadHeader(file);
        Assert.Equal(ConsoleFamily.GameBoyAdvance, quick.Family);
        Assert.Equal(now, quick.SavedAt);
        Assert.True(quick.IsFor(session.RomSha1));
        Assert.Equal(SaveStateFile.AppVersion, quick.AppVersion);
        Assert.Equal((byte)0x89, quick.Thumbnail[0]); // PNG signature

        for (int i = 0; i < 3; i++)
            emulator.RunFrame();
        file.Position = 0;
        var (read, payload) = SaveStateFile.Read(file);
        SaveStateFile.Apply(emulator, read, payload, session.RomSha1);
        Assert.Equal(5, ((FakeEmulatorCore.Emulator)emulator).Frames);
        Assert.Equal(5u, emulator.FrameBuffer[0]);
    }

    [Fact]
    public void A_State_For_Another_Rom_Is_Refused()
    {
        var factory = new EmulatorFactory(new FakeEmulatorCore());
        var session = new EmulatorSession(FakeEmulatorCore.Rom(), Path.Combine(Path.GetTempPath(), "acidboy-fake.sav"), new EmulatorOptions(), factory);
        var (header, state) = SaveStateFile.Capture(session.Emulator, new byte[20], DateTimeOffset.UnixEpoch);
        var e = Assert.Throws<StateException>(() => SaveStateFile.Apply(session.Emulator, header, state, session.RomSha1));
        Assert.Contains("another game", e.Message);
    }

    [Fact]
    public void Files_That_Are_Not_States_Or_Are_Cut_Short_Are_Refused()
    {
        Assert.Throws<StateException>(() => SaveStateFile.ReadHeader(new MemoryStream("PNG?xxxxxxxx"u8.ToArray())));

        var factory = new EmulatorFactory(new FakeEmulatorCore());
        var session = new EmulatorSession(FakeEmulatorCore.Rom(), Path.Combine(Path.GetTempPath(), "acidboy-fake.sav"), new EmulatorOptions(), factory);
        var (header, state) = SaveStateFile.Capture(session.Emulator, session.RomSha1, DateTimeOffset.UnixEpoch);
        var file = new MemoryStream();
        SaveStateFile.Write(file, header, state);
        byte[] bytes = file.ToArray();
        Assert.Throws<StateException>(() => SaveStateFile.Read(new MemoryStream(bytes[..^40])));
        Assert.Throws<StateException>(() => SaveStateFile.ReadHeader(new MemoryStream(bytes[..20])));
    }
}
