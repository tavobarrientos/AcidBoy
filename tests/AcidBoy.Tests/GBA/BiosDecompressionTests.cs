using System.Buffers.Binary;
using AcidBoy.GBA;
using AcidBoy.GBA.Bios;

namespace AcidBoy.Tests.GBA;

/// <summary>SWI 10h-18h against data compressed by hand from GBATEK "BIOS Decompression Functions".</summary>
public class BiosDecompressionTests
{
    private const uint Source = 0x02000000, Wram = 0x02001000, ObjVram = 0x06010000, Info = 0x02000F00;

    private readonly IoRegisters _io = new();
    private readonly InterruptController _interrupts = new();
    private readonly GbaBus _bus;
    private readonly HleBios _hle;
    private readonly Arm7Tdmi _cpu;

    public BiosDecompressionTests()
    {
        _interrupts.Attach(_io);
        _bus = new GbaBus(new Scheduler(), _io, _interrupts, CartridgeTests.Rom(), GbaBios.BuildHleImage());
        _hle = new HleBios(_bus, _interrupts, _io);
        _cpu = new Arm7Tdmi(_bus);
    }

    private void Swi(int function, params uint[] registers)
    {
        registers.CopyTo(_cpu.R, 0);
        Assert.True(_hle.HandleSwi(_cpu, function));
    }

    private void Put(uint address, params byte[] data) => data.CopyTo(_bus.Ewram, (int)(address - 0x02000000));

    private void PutWord(uint address, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(_bus.Ewram.AsSpan((int)(address - 0x02000000)), value);

    /// <summary>Bytes at <paramref name="address"/> in EWRAM or VRAM.</summary>
    private byte[] Bytes(uint address, int count) => address >= 0x06000000
        ? _bus.Vram.AsSpan((int)(address - 0x06000000), count).ToArray()
        : _bus.Ewram.AsSpan((int)(address - 0x02000000), count).ToArray();

    private uint Word(uint address) => BinaryPrimitives.ReadUInt32LittleEndian(Bytes(address, 4));

    private static byte[] Ascii(string text) => System.Text.Encoding.ASCII.GetBytes(text);

    // ---- BitUnPack ----

    private void UnpackInfo(ushort length, byte sourceWidth, byte destWidth, uint offset)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(_bus.Ewram.AsSpan(0xF00), length);
        Put(Info + 2, sourceWidth, destWidth);
        PutWord(Info + 4, offset);
    }

    [Theory]
    [InlineData(0x0000_0001u, 0x20220002u)] // 1, 0, 0, 0, 1, 1, 0, 1 (LSB first), +1 on the non-zero units
    [InlineData(0x8000_0001u, 0x21221112u)] // the zero flag adds the offset to every unit
    public void BitUnPack_Widens_1_Bit_Units_To_Nibbles(uint offset, uint expected)
    {
        Put(Source, 0b1011_0001);
        UnpackInfo(1, 1, 4, offset);

        Swi(0x10, Source, Wram, Info);

        Assert.Equal(expected, Word(Wram));
    }

    [Fact]
    public void BitUnPack_Widens_2_Bit_Units_To_Bytes_And_Writes_Words_To_Vram()
    {
        Put(Source, 0xE4, 0x1B); // units 0, 1, 2, 3 then 3, 2, 1, 0
        UnpackInfo(2, 2, 8, 0x10);

        Swi(0x10, Source, ObjVram, Info);

        Assert.Equal(0x13121100u, Word(ObjVram));
        Assert.Equal(0x00111213u, Word(ObjVram + 4));
    }

    // ---- LZ77 ----

    private void PutLz77()
    {
        PutWord(Source, 10 << 8 | 0x10);
        // Flags 0 0 0 1 0: "A", "B", "C", then 6 bytes from 3 back (overlapping), then "D".
        Put(Source + 4, 0x10, (byte)'A', (byte)'B', (byte)'C', 0x30, 0x02, (byte)'D');
    }

    [Fact]
    public void Lz77_To_Wram_Expands_Literals_And_Overlapping_Copies()
    {
        PutLz77();
        Swi(0x11, Source, Wram);
        Assert.Equal(Ascii("ABCABCABCD"), Bytes(Wram, 10));
        Assert.Equal(0, Bytes(Wram + 10, 1)[0]);
    }

    [Fact]
    public void Lz77_To_Vram_Writes_Halfwords_That_Obj_Vram_Accepts()
    {
        PutLz77();
        Swi(0x12, Source, ObjVram);
        Assert.Equal(Ascii("ABCABCABCD"), Bytes(ObjVram, 10));
    }

    [Fact]
    public void Decompression_From_The_Bios_Area_Does_Nothing()
    {
        Swi(0x11, 0x00000100, Wram);
        Swi(0x14, 0x00000100, Wram);
        Assert.All(Bytes(Wram, 16), b => Assert.Equal(0, b));
    }

    // ---- Huffman ----

    [Fact]
    public void Huffman_Decodes_Huff_From_The_Gbatek_Example()
    {
        // GBATEK's example: root.0 is "f", root.1 a node whose children are "H" and "u"; "Huff" is 10 11 0 0.
        PutWord(Source, 4 << 8 | 0x20 | 8);
        Put(Source + 4,
            3,              // tree size: (8 bytes / 2) - 1, so the bitstream starts at source + 12
            0x80,           // root (source + 5): children at source + 6/7, node0 is data
            (byte)'f',      // source + 6
            0xC0,           // source + 7: children at source + 8/9, both data
            (byte)'H', (byte)'u',
            0, 0);          // padding up to the bitstream
        PutWord(Source + 12, 0b101100u << 26);

        Swi(0x13, Source, Wram);

        Assert.Equal(Ascii("Huff"), Bytes(Wram, 4));
    }

    [Fact]
    public void Huffman_Packs_4_Bit_Units_From_The_Bottom()
    {
        // A root with two data children: 1 and 2. Eight codes make one word.
        PutWord(Source, 4 << 8 | 0x20 | 4);
        Put(Source + 4, 1, 0xC0, 1, 2);
        PutWord(Source + 8, 0b0101_1100u << 24); // 0 1 0 1 1 1 0 0: 1 2 1 2 2 2 1 1

        Swi(0x13, Source, Wram);

        Assert.Equal(0x11222121u, Word(Wram));
    }

    // ---- Run-length ----

    [Fact]
    public void RunLength_To_Wram_Expands_Runs_And_Literals()
    {
        PutWord(Source, 7 << 8 | 0x30);
        Put(Source + 4, 0x82, (byte)'A', 0x01, (byte)'B', (byte)'C'); // a run of 5, then 2 literals

        Swi(0x14, Source, Wram);

        Assert.Equal(Ascii("AAAAABC"), Bytes(Wram, 7));
    }

    [Fact]
    public void RunLength_To_Vram_Writes_Halfwords()
    {
        PutWord(Source, 8 << 8 | 0x30);
        Put(Source + 4, 0x82, (byte)'A', 0x02, (byte)'B', (byte)'C', (byte)'D');

        Swi(0x15, Source, ObjVram);

        Assert.Equal(Ascii("AAAAABCD"), Bytes(ObjVram, 8));
    }

    // ---- Diff filters ----

    [Theory]
    [InlineData(0x16, Wram)]
    [InlineData(0x17, ObjVram)]
    public void Diff8_Adds_Each_Difference_To_The_Byte_Before(int function, uint destination)
    {
        PutWord(Source, 4 << 8 | 0x81);
        Put(Source + 4, 10, 1, 1, 0xFF);

        Swi(function, Source, destination);

        Assert.Equal(new byte[] { 10, 11, 12, 11 }, Bytes(destination, 4));
    }

    [Fact]
    public void Diff16_Adds_Each_Difference_To_The_Halfword_Before()
    {
        PutWord(Source, 6 << 8 | 0x82);
        Put(Source + 4, 0x00, 0x10, 0x01, 0x00, 0xFF, 0xFF);

        Swi(0x18, Source, ObjVram);

        Assert.Equal(new byte[] { 0x00, 0x10, 0x01, 0x10, 0x00, 0x10 }, Bytes(ObjVram, 6));
    }
}
