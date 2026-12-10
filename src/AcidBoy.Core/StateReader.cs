using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace AcidBoy.Core;

/// <summary>
/// Reads a state written by <see cref="StateWriter"/>. <see cref="OpenChunk"/> finds the next chunk with a tag among
/// the current chunk's children, skipping others, and refuses a version newer than the reader knows;
/// <see cref="EndChunk"/> skips whatever the chunk holds past what was read, so newer fields appended to a chunk
/// don't break older readers that accept its version. Every problem throws <see cref="StateException"/>.
/// </summary>
public sealed class StateReader
{
    private readonly byte[] _data;
    private int _position;
    private readonly Stack<int> _ends = new();

    /// <summary>Reads <paramref name="data"/>, which the reader keeps; don't change it while reading.</summary>
    public StateReader(byte[] data) => _data = data;

    private int Limit => _ends.Count == 0 ? _data.Length : _ends.Peek();

    /// <summary>
    /// Opens the next chunk tagged <paramref name="tag"/> at this level and gives its version.
    /// </summary>
    /// <exception cref="StateException">There is no such chunk, or its version is above <paramref name="maxVersion"/>.</exception>
    public ushort OpenChunk(string tag, ushort maxVersion)
    {
        ushort? version = TryOpenChunk(tag, maxVersion);
        return version ?? throw new StateException($"The state has no '{tag.TrimEnd()}' part; it may be damaged.");
    }

    /// <summary>Like <see cref="OpenChunk"/>, but gives null (and moves nowhere) when there's no such chunk.</summary>
    public ushort? TryOpenChunk(string tag, ushort maxVersion)
    {
        int at = _position, limit = Limit;
        while (at + 10 <= limit)
        {
            bool match = true;
            for (int i = 0; i < 4; i++)
                match &= _data[at + i] == tag[i];
            ushort version = BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(at + 4));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(at + 6));
            long end = at + 10L + length;
            if (end > limit)
                throw Damaged();
            if (match)
            {
                if (version > maxVersion)
                    throw new StateException("This state was made by a newer version of AcidBoy.");
                _position = at + 10;
                _ends.Push((int)end);
                return version;
            }
            at = (int)end;
        }
        return null;
    }

    /// <summary>Closes the chunk opened last, skipping anything in it that wasn't read.</summary>
    public void EndChunk()
    {
        if (_ends.Count == 0)
            throw new InvalidOperationException("No chunk is open.");
        _position = _ends.Pop();
    }

    /// <summary>True when the open chunk (or the state) has bytes left to read.</summary>
    public bool HasMore => _position < Limit;

    public bool ReadBool() => Take(1)[0] != 0;

    public byte ReadByte() => Take(1)[0];

    public sbyte ReadSByte() => (sbyte)Take(1)[0];

    public ushort ReadUInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));

    public short ReadInt16() => BinaryPrimitives.ReadInt16LittleEndian(Take(2));

    public int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));

    public uint ReadUInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));

    public long ReadInt64() => BinaryPrimitives.ReadInt64LittleEndian(Take(8));

    public ulong ReadUInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));

    public float ReadSingle() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));

    public double ReadDouble() => BinaryPrimitives.ReadDoubleLittleEndian(Take(8));

    public string ReadString()
    {
        int bytes = ReadInt32();
        if (bytes < 0)
            throw Damaged();
        return Encoding.UTF8.GetString(Take(bytes));
    }

    /// <summary>Reads an array written by <see cref="StateWriter.Write{T}(ReadOnlySpan{T})"/> into <paramref name="destination"/>, which must have the same length.</summary>
    public void ReadInto<T>(Span<T> destination) where T : unmanaged
    {
        int count = ReadInt32();
        if (count != destination.Length)
            throw new StateException($"The state's sizes don't match this console ({count} values where {destination.Length} were expected).");
        Span<byte> bytes = MemoryMarshal.AsBytes(destination);
        if (!BitConverter.IsLittleEndian)
            throw new PlatformNotSupportedException("Save states need a little-endian machine.");
        Take(bytes.Length).CopyTo(bytes);
    }

    /// <summary>Reads an array written by <see cref="StateWriter.Write{T}(ReadOnlySpan{T})"/>, whatever its length.</summary>
    public T[] ReadArray<T>() where T : unmanaged
    {
        int count = ReadInt32();
        int size = System.Runtime.CompilerServices.Unsafe.SizeOf<T>();
        if (count < 0 || (long)count * size > Limit - _position)
            throw Damaged();
        var values = new T[count];
        Take(count * size).CopyTo(MemoryMarshal.AsBytes(values.AsSpan()));
        return values;
    }

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count > Limit - _position)
            throw Damaged();
        ReadOnlySpan<byte> span = _data.AsSpan(_position, count);
        _position += count;
        return span;
    }

    private static StateException Damaged() => new("The state is damaged or incomplete.");
}

/// <summary>A save state that can't be loaded; the message is for the user.</summary>
public sealed class StateException(string message) : Exception(message);
