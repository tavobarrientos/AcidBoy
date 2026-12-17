using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace AcidBoy.Core;

/// <summary>
/// Writes a save state: little-endian values grouped in chunks. A chunk is a 4-character tag, a 16-bit version and a
/// 32-bit length, so <see cref="StateReader"/> can check each component's version and skip what it doesn't read.
/// Chunks nest. Each component writes its own chunk and its own fields; nothing is written by reflection.
/// </summary>
public sealed class StateWriter
{
    private byte[] _buffer;
    private int _length;
    private readonly Stack<int> _open = new();

    /// <summary>Starts an empty state.</summary>
    public StateWriter(int capacity = 64 * 1024) => _buffer = new byte[Math.Max(capacity, 16)];

    /// <summary>
    /// Set by <see cref="StateHash"/>: components then leave out what belongs to the host's sound output rather than
    /// to the game (a resampler's phase, output filters), which depends on the host's sample rate and differs between
    /// two devices running the same game. A state written this way is for hashing only, never for loading.
    /// </summary>
    public bool ForHash { get; init; }

    /// <summary>The bytes written so far.</summary>
    public ReadOnlySpan<byte> Written => _buffer.AsSpan(0, _length);

    /// <summary>The finished state; every chunk must be closed.</summary>
    public byte[] ToArray()
    {
        if (_open.Count != 0)
            throw new InvalidOperationException($"{_open.Count} chunk(s) still open.");
        return Written.ToArray();
    }

    /// <summary>Opens a chunk. <paramref name="tag"/> is exactly 4 ASCII characters, such as "CPU ".</summary>
    public void BeginChunk(string tag, ushort version)
    {
        WriteTag(tag);
        Write(version);
        _open.Push(_length);
        Write(0u); // length, patched by EndChunk
    }

    /// <summary>Closes the chunk opened last.</summary>
    public void EndChunk()
    {
        if (_open.Count == 0)
            throw new InvalidOperationException("No chunk is open.");
        int at = _open.Pop();
        BinaryPrimitives.WriteUInt32LittleEndian(_buffer.AsSpan(at), (uint)(_length - at - 4));
    }

    public void Write(bool value) => Write(value ? (byte)1 : (byte)0);

    public void Write(byte value) => Reserve(1)[0] = value;

    public void Write(sbyte value) => Reserve(1)[0] = (byte)value;

    public void Write(ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(Reserve(2), value);

    public void Write(short value) => BinaryPrimitives.WriteInt16LittleEndian(Reserve(2), value);

    public void Write(int value) => BinaryPrimitives.WriteInt32LittleEndian(Reserve(4), value);

    public void Write(uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Reserve(4), value);

    public void Write(long value) => BinaryPrimitives.WriteInt64LittleEndian(Reserve(8), value);

    public void Write(ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(Reserve(8), value);

    public void Write(float value) => BinaryPrimitives.WriteSingleLittleEndian(Reserve(4), value);

    public void Write(double value) => BinaryPrimitives.WriteDoubleLittleEndian(Reserve(8), value);

    /// <summary>Writes a short string (UTF-8, length first).</summary>
    public void Write(string value)
    {
        int bytes = Encoding.UTF8.GetByteCount(value);
        Write(bytes);
        Encoding.UTF8.GetBytes(value, Reserve(bytes));
    }

    /// <summary>
    /// Writes an array of plain values (bytes, ushorts, uints, bools...), its element count first. Read it back with
    /// <see cref="StateReader.ReadInto{T}"/> into an array of the same length.
    /// </summary>
    public void Write<T>(ReadOnlySpan<T> values) where T : unmanaged
    {
        Write(values.Length);
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(values);
        if (BitConverter.IsLittleEndian)
            bytes.CopyTo(Reserve(bytes.Length));
        else
            throw new PlatformNotSupportedException("Save states need a little-endian machine.");
    }

    /// <inheritdoc cref="Write{T}(ReadOnlySpan{T})"/>
    public void Write<T>(T[] values) where T : unmanaged => Write((ReadOnlySpan<T>)values);

    private void WriteTag(string tag)
    {
        if (tag.Length != 4)
            throw new ArgumentException("A chunk tag is 4 characters.", nameof(tag));
        Span<byte> span = Reserve(4);
        for (int i = 0; i < 4; i++)
            span[i] = tag[i] < 128 ? (byte)tag[i] : throw new ArgumentException("A chunk tag is ASCII.", nameof(tag));
    }

    private Span<byte> Reserve(int count)
    {
        if (_length + count > _buffer.Length)
            Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _length + count));
        Span<byte> span = _buffer.AsSpan(_length, count);
        _length += count;
        return span;
    }
}
