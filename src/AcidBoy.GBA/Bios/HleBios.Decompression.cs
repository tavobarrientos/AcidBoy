namespace AcidBoy.GBA.Bios;

/// <summary>
/// SWI 10h-18h (GBATEK "BIOS Decompression Functions"). The headers are a word: bits 0-3 the unit size (Huffman,
/// Diff), bits 4-7 the type and bits 8-31 the size after decompression. The "Wram" variants write bytes; the "Vram"
/// ones write halfwords, since byte writes to VRAM don't work. Like CpuSet, a source in the BIOS area does nothing.
/// </summary>
public sealed partial class HleBios
{
    private static bool InBios(uint source) => (source & 0x0E000000) == 0;

    /// <summary>Where decompressed bytes go: byte writes, or pairs of them as halfwords for VRAM.</summary>
    private struct ByteSink(GbaBus bus, uint destination, bool halfwords, uint pending = 0)
    {
        private uint _pending = pending;

        public uint Address { get; private set; } = destination;

        /// <summary>The even byte of a halfword not written yet.</summary>
        public readonly uint Pending => _pending;

        public void Put(byte value)
        {
            uint address = Address++;
            if (!halfwords) bus.Write8(address, value, Access.Sequential);
            else if ((address & 1) == 0) _pending = value;
            else bus.Write16(address & ~1u, (ushort)(_pending | (uint)value << 8), Access.Sequential);
        }
    }

    /// <summary>SWI 10h: widens each source unit (1, 2, 4 or 8 bits) to a destination unit (1-32 bits), adding the offset.</summary>
    private void BitUnPack(uint source, uint destination, uint info)
    {
        if (InBios(source)) return;
        int length = _bus.Read16(info, Access.NonSequential);
        int sourceWidth = _bus.Read8(info + 2, Access.Sequential);
        int destWidth = _bus.Read8(info + 3, Access.Sequential);
        uint offset = _bus.Read32(info + 4, Access.NonSequential);
        if (sourceWidth is not (1 or 2 or 4 or 8) || destWidth is not (1 or 2 or 4 or 8 or 16 or 32)) return;
        bool addToZero = (offset & 0x8000_0000) != 0;
        offset &= 0x7FFF_FFFF;

        destination &= ~3u;
        uint mask = (1u << sourceWidth) - 1;
        uint word = 0;
        int filled = 0;
        for (int i = 0; i < length; i++)
        {
            byte b = _bus.Read8(source + (uint)i, Access.Sequential);
            for (int bit = 0; bit < 8; bit += sourceWidth)
            {
                uint unit = (uint)(b >> bit) & mask;
                if (unit != 0 || addToZero) unit += offset;
                word |= unit << filled;
                filled += destWidth;
                if (filled < 32) continue;
                _bus.Write32(destination, word, Access.Sequential);
                destination += 4;
                word = 0;
                filled = 0;
            }
        }
    }

    /// <summary>
    /// SWI 11h/12h: LZ77, flag bytes (MSB first) for literals and (length 3-18, distance 1-4096) copies. It stops
    /// for an IRQ after a flag byte's group (<see cref="Suspended"/>).
    /// </summary>
    private void Lz77UnComp(uint source, uint destination, bool vram)
    {
        if (InBios(source)) return;
        byte function = vram ? (byte)0x12 : (byte)0x11;
        int size, written;
        ByteSink sink;
        if (TryResume(function, out var progress))
        {
            (size, written, source) = (progress.Size, progress.Done, progress.Source);
            sink = new ByteSink(_bus, progress.Destination, vram, progress.Value);
        }
        else
        {
            size = (int)(_bus.Read32(source & ~3u, Access.NonSequential) >> 8);
            source += 4;
            sink = new ByteSink(_bus, destination, vram);
            written = 0;
        }
        while (written < size)
        {
            if (written > 0 && IrqWaiting)
            {
                Suspend(function, new Suspended
                {
                    Source = source, Destination = sink.Address, Value = sink.Pending, Done = written, Size = size,
                });
                return;
            }
            byte flags = _bus.Read8(source++, Access.Sequential);
            for (int i = 7; i >= 0 && written < size; i--)
            {
                if ((flags & (1 << i)) == 0)
                {
                    sink.Put(_bus.Read8(source++, Access.Sequential));
                    written++;
                    continue;
                }
                byte high = _bus.Read8(source++, Access.Sequential);
                byte low = _bus.Read8(source++, Access.Sequential);
                int length = (high >> 4) + 3;
                uint distance = (uint)(((high & 0xF) << 8) | low) + 1;
                for (int j = 0; j < length && written < size; j++, written++)
                    sink.Put(_bus.Read8(sink.Address - distance, Access.Sequential)); // copies read back what was written
            }
        }
    }

    /// <summary>
    /// SWI 13h: Huffman. The tree follows the header (its size byte, then the root); the bitstream comes in words,
    /// bit 31 first, and the 4- or 8-bit data units are packed into words from the bottom up.
    /// </summary>
    private void HuffUnComp(uint source, uint destination)
    {
        if (InBios(source)) return;
        source &= ~3u;
        uint header = _bus.Read32(source, Access.NonSequential);
        int bits = (int)(header & 0xF);
        if (bits is not (1 or 2 or 4 or 8)) return;
        int size = (int)(header >> 8);
        uint treeSize = _bus.Read8(source + 4, Access.Sequential);
        uint root = source + 5;
        uint stream = source + 4 + (treeSize + 1) * 2;
        destination &= ~3u;

        uint node = root;
        byte value = _bus.Read8(root, Access.Sequential);
        uint word = 0;
        int filled = 0, written = 0;
        while (written < size)
        {
            uint input = _bus.Read32(stream, Access.Sequential);
            stream += 4;
            for (int i = 31; i >= 0 && written < size; i--)
            {
                // GBATEK: the children are at (address AND NOT 1) + offset * 2 + 2, node0 then node1.
                uint child = (node & ~1u) + (uint)(value & 0x3F) * 2 + 2;
                bool leaf;
                if ((input & (1u << i)) != 0)
                {
                    leaf = (value & 0x40) != 0;
                    child++;
                }
                else leaf = (value & 0x80) != 0;
                node = child;
                value = _bus.Read8(node, Access.Sequential);
                if (!leaf) continue;

                word |= (uint)(value & ((1 << bits) - 1)) << filled;
                filled += bits;
                node = root;
                value = _bus.Read8(root, Access.Sequential);
                if (filled < 32) continue;
                _bus.Write32(destination, word, Access.Sequential);
                destination += 4;
                written += 4;
                word = 0;
                filled = 0;
            }
        }
    }

    /// <summary>SWI 14h/15h: run-length, flag bytes with bit 7 set for a run of 3-130, clear for 1-128 literal bytes.</summary>
    private void RlUnComp(uint source, uint destination, bool vram)
    {
        if (InBios(source)) return;
        int size = (int)(_bus.Read32(source & ~3u, Access.NonSequential) >> 8);
        source += 4;
        var sink = new ByteSink(_bus, destination, vram);
        int written = 0;
        while (written < size)
        {
            byte flag = _bus.Read8(source++, Access.Sequential);
            if ((flag & 0x80) != 0)
            {
                int length = (flag & 0x7F) + 3;
                byte value = _bus.Read8(source++, Access.Sequential);
                for (int i = 0; i < length && written < size; i++, written++) sink.Put(value);
            }
            else
            {
                int length = (flag & 0x7F) + 1;
                for (int i = 0; i < length && written < size; i++, written++)
                    sink.Put(_bus.Read8(source++, Access.Sequential));
            }
        }
    }

    /// <summary>SWI 16h/17h: each byte after the first is the difference from the one before.</summary>
    private void Diff8UnFilter(uint source, uint destination, bool vram)
    {
        if (InBios(source)) return;
        int size = (int)(_bus.Read32(source & ~3u, Access.NonSequential) >> 8);
        source += 4;
        var sink = new ByteSink(_bus, destination, vram);
        byte value = 0;
        for (int i = 0; i < size; i++)
        {
            value += _bus.Read8(source + (uint)i, Access.Sequential);
            sink.Put(value);
        }
    }

    /// <summary>SWI 18h: Diff8 with halfwords; the size is in bytes.</summary>
    private void Diff16UnFilter(uint source, uint destination)
    {
        if (InBios(source)) return;
        source &= ~3u;
        int size = (int)(_bus.Read32(source, Access.NonSequential) >> 8);
        source += 4;
        destination &= ~1u;
        ushort value = 0;
        for (int i = 0; i < size / 2; i++)
        {
            value += _bus.Read16(source + (uint)i * 2, Access.Sequential);
            _bus.Write16(destination + (uint)i * 2, value, Access.Sequential);
        }
    }
}
