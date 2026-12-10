namespace AcidBoy.Core;

/// <summary>An emulator whose monochrome games are drawn with a palette the frontend can choose.</summary>
public interface IHasMonochromePalette
{
    /// <summary>The four shades, lightest first, packed as 0xAABBGGRR.</summary>
    uint[] DmgPalette { get; set; }
}

/// <summary>An emulator that can draw a border around the game's picture (the Super Game Boy).</summary>
public interface IHasBorder
{
    /// <summary>Draw the border; ignored when <see cref="HasBorder"/> is false.</summary>
    bool BorderEnabled { get; set; }

    /// <summary>True when the emulated console can draw a border.</summary>
    bool HasBorder { get; }
}

/// <summary>An emulator whose memory can be read without side effects, for automation and result tracking.</summary>
public interface IMemoryInspector
{
    /// <summary>Reads a byte of memory without side effects; the core decides which addresses it allows.</summary>
    byte Peek(uint address);
}
