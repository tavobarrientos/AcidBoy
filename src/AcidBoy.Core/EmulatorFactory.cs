namespace AcidBoy.Core;

/// <summary>Picks the core for a ROM among the cores it was given, in order.</summary>
public sealed class EmulatorFactory(params IEmulatorCore[] cores)
{
    /// <summary>The cores tried, in order.</summary>
    public IReadOnlyList<IEmulatorCore> Cores { get; } = [.. cores];

    /// <summary>The first core that recognizes <paramref name="rom"/>, or null.</summary>
    public IEmulatorCore? Detect(ReadOnlySpan<byte> rom)
    {
        foreach (var core in Cores)
            if (core.Recognizes(rom)) return core;
        return null;
    }

    /// <summary>Loads a ROM with the first core that recognizes it.</summary>
    /// <param name="time">Wall clock for real-time-clock cartridges (defaults to the system clock).</param>
    /// <exception cref="NotSupportedException">No core recognizes the ROM.</exception>
    public (IEmulatorCore Core, IGameMedia Media) Load(byte[] rom, TimeProvider? time = null)
    {
        var core = Detect(rom) ?? throw new NotSupportedException($"Not a {string.Join(" or ", Cores.Select(c => Name(c.Family)).Distinct())} ROM");
        return (core, core.Load(rom, time));
    }

    private static string Name(ConsoleFamily family) => family switch
    {
        ConsoleFamily.GameBoyAdvance => "Game Boy Advance",
        _ => "Game Boy",
    };

    /// <summary>Reads a ROM file and loads it with the first core that recognizes it.</summary>
    /// <exception cref="NotSupportedException">No core recognizes the ROM.</exception>
    public (IEmulatorCore Core, IGameMedia Media) Load(string path, TimeProvider? time = null) =>
        Load(File.ReadAllBytes(path), time);
}
