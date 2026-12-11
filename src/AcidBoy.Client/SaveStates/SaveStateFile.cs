using System.IO.Compression;
using System.Reflection;
using System.Text;
using AcidBoy.Client.Automation;
using AcidBoy.Core;

namespace AcidBoy.Client.SaveStates;

/// <summary>What a state file says about itself, readable without decompressing the state.</summary>
/// <param name="Family">The console the state is for.</param>
/// <param name="RomSha1">The SHA-1 of the ROM it was made with (<see cref="EmulatorSession.RomSha1"/>).</param>
/// <param name="SavedAt">When it was made.</param>
/// <param name="AppVersion">The AcidBoy version that made it.</param>
/// <param name="Thumbnail">A PNG of the game's picture at the time, at the console's own size.</param>
public sealed record SaveStateHeader(
    ConsoleFamily Family, byte[] RomSha1, DateTimeOffset SavedAt, string AppVersion, byte[] Thumbnail)
{
    /// <summary>True when the state was made with the ROM whose SHA-1 is <paramref name="romSha1"/>.</summary>
    public bool IsFor(ReadOnlySpan<byte> romSha1) => romSha1.SequenceEqual(RomSha1);
}

/// <summary>
/// The file both apps keep a save state in: the magic "ACBS", a container version, a <see cref="SaveStateHeader"/>,
/// then the core's state (<see cref="ISaveStates"/>) compressed with Brotli. All numbers are little-endian.
/// </summary>
public static class SaveStateFile
{
    /// <summary>The container version this build writes and the newest it reads.</summary>
    public const ushort Version = 1;

    private static ReadOnlySpan<byte> Magic => "ACBS"u8;

    /// <summary>The version of AcidBoy written into new states.</summary>
    public static string AppVersion { get; } =
        typeof(SaveStateFile).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+')[0] ?? "unknown";

    /// <summary>
    /// Saves <paramref name="emulator"/>'s state with a thumbnail of its picture; call it between frames, on the
    /// thread that runs the emulator. Gives the header and the (uncompressed) state for <see cref="Write"/>.
    /// </summary>
    /// <exception cref="NotSupportedException">The emulator can't save states.</exception>
    public static (SaveStateHeader Header, byte[] State) Capture(IEmulator emulator, byte[] romSha1, DateTimeOffset now)
    {
        if (emulator is not ISaveStates states)
            throw new NotSupportedException("This console can't save states.");
        var writer = new StateWriter(1 << 20);
        states.SaveState(writer);
        var header = new SaveStateHeader(emulator.Family, romSha1, now, AppVersion, Thumbnail(emulator));
        return (header, writer.ToArray());
    }

    /// <summary>A PNG of the game's picture (<see cref="IEmulator.ScreenArea"/>, without a border).</summary>
    public static byte[] Thumbnail(IEmulator emulator)
    {
        ScreenArea area = emulator.ScreenArea;
        ReadOnlySpan<uint> frame = emulator.FrameBuffer;
        var pixels = new uint[area.Width * area.Height];
        for (int y = 0; y < area.Height; y++)
            frame.Slice((area.Y + y) * emulator.FrameWidth + area.X, area.Width).CopyTo(pixels.AsSpan(y * area.Width));
        return Png.Encode(pixels, area.Width, area.Height);
    }

    /// <summary>Loads a state <see cref="Read"/> gave into <paramref name="emulator"/>, between frames.</summary>
    /// <exception cref="StateException">The state is for another console or game, or the core refuses it.</exception>
    public static void Apply(IEmulator emulator, SaveStateHeader header, byte[] state, ReadOnlySpan<byte> romSha1)
    {
        if (emulator is not ISaveStates states)
            throw new StateException("This console can't load states.");
        if (header.Family != emulator.Family || !header.IsFor(romSha1))
            throw new StateException("This state is for another game.");
        states.LoadState(new StateReader(state));
    }

    /// <summary>Writes a state file.</summary>
    public static void Write(Stream stream, SaveStateHeader header, ReadOnlySpan<byte> state)
    {
        var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        w.Write(Magic);
        w.Write(Version);
        w.Write((byte)header.Family);
        w.Write((byte)header.RomSha1.Length);
        w.Write(header.RomSha1);
        w.Write(header.SavedAt.ToUnixTimeMilliseconds());
        w.Write(header.AppVersion);
        w.Write(header.Thumbnail.Length);
        w.Write(header.Thumbnail);
        w.Write(state.Length);
        w.Flush();
        using (var brotli = new BrotliStream(stream, CompressionLevel.Fastest, leaveOpen: true))
            brotli.Write(state);
        stream.Flush();
    }

    /// <summary>Reads only the header (for a slot list); the stream is left after the thumbnail.</summary>
    /// <exception cref="StateException">The file isn't a state, or comes from a newer AcidBoy.</exception>
    public static SaveStateHeader ReadHeader(Stream stream) => ReadHeader(new BinaryReader(stream, Encoding.UTF8, leaveOpen: true));

    /// <summary>Reads the header and the uncompressed state.</summary>
    /// <exception cref="StateException">The file isn't a state, is damaged, or comes from a newer AcidBoy.</exception>
    public static (SaveStateHeader Header, byte[] State) Read(Stream stream)
    {
        var r = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        SaveStateHeader header = ReadHeader(r);
        try
        {
            int length = r.ReadInt32();
            if (length is < 0 or > 64 << 20)
                throw Damaged();
            var state = new byte[length];
            using var brotli = new BrotliStream(stream, CompressionMode.Decompress, leaveOpen: true);
            brotli.ReadExactly(state);
            Span<byte> more = stackalloc byte[1];
            if (brotli.Read(more) != 0)
                throw Damaged(); // the length doesn't match the payload
            return (header, state);
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException or IOException or InvalidOperationException)
        {
            throw Damaged(); // InvalidOperationException: "Decoder ran into invalid data" from Brotli
        }
    }

    private static SaveStateHeader ReadHeader(BinaryReader r)
    {
        try
        {
            Span<byte> magic = stackalloc byte[4];
            r.BaseStream.ReadExactly(magic);
            if (!magic.SequenceEqual(Magic))
                throw new StateException("This file isn't an AcidBoy save state.");
            ushort version = r.ReadUInt16();
            if (version > Version)
                throw new StateException("This state was made by a newer version of AcidBoy.");
            var family = (ConsoleFamily)r.ReadByte();
            byte[] sha1 = r.ReadBytes(r.ReadByte());
            var savedAt = DateTimeOffset.FromUnixTimeMilliseconds(r.ReadInt64());
            string app = r.ReadString();
            int thumbnailLength = r.ReadInt32();
            if (thumbnailLength is < 0 or > 4 << 20)
                throw Damaged();
            byte[] thumbnail = r.ReadBytes(thumbnailLength);
            if (thumbnail.Length != thumbnailLength)
                throw Damaged();
            return new SaveStateHeader(family, sha1, savedAt, app, thumbnail);
        }
        catch (Exception e) when (e is EndOfStreamException or ArgumentOutOfRangeException or FormatException)
        {
            throw Damaged(); // FormatException: a garbled length before the app version
        }
    }

    private static StateException Damaged() => new("The state file is damaged or incomplete.");
}
