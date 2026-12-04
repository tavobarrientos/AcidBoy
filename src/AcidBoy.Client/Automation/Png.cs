using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace AcidBoy.Client.Automation;

/// <summary>A minimal PNG writer (8-bit RGB, no filtering) for screen pictures, so the client needs no image package.</summary>
public static class Png
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>Encodes 0xAABBGGRR pixels (<see cref="Core.GameBoy.FrameBuffer"/>), each drawn as a <paramref name="scale"/>-pixel square.</summary>
    public static byte[] Encode(ReadOnlySpan<uint> pixels, int width, int height, int scale = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pixels.Length, width * height, nameof(pixels));
        ArgumentOutOfRangeException.ThrowIfLessThan(scale, 1);
        int outWidth = width * scale, outHeight = height * scale;

        var raw = new byte[outHeight * (1 + outWidth * 3)];
        int at = 0;
        for (int y = 0; y < outHeight; y++)
        {
            raw[at++] = 0; // filter: none
            var row = pixels.Slice(y / scale * width, width);
            for (int x = 0; x < outWidth; x++)
            {
                uint p = row[x / scale];
                raw[at++] = (byte)p;
                raw[at++] = (byte)(p >> 8);
                raw[at++] = (byte)(p >> 16);
            }
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true)) zlib.Write(raw);

        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, outWidth);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), outHeight);
        header[8] = 8; // bits per channel
        header[9] = 2; // RGB
        WriteChunk(png, "IHDR", header);
        WriteChunk(png, "IDAT", compressed.ToArray());
        WriteChunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void WriteChunk(Stream stream, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
        stream.Write(word);
        byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);
        uint crc = Crc(Crc(0xFFFFFFFF, typeBytes), data) ^ 0xFFFFFFFF;
        BinaryPrimitives.WriteUInt32BigEndian(word, crc);
        stream.Write(word);
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}
