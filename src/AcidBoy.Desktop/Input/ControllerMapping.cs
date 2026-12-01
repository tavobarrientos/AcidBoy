using System.Text;

namespace AcidBoy.Desktop.Input;

/// <summary>Where a gamepad control comes from on a raw joystick.</summary>
internal readonly record struct RawSource(RawSourceKind Kind, int Index, int Value = 0, bool Inverted = false)
{
    public static RawSource Button(int index) => new(RawSourceKind.Button, index);

    /// <summary>A hat (d-pad) direction; <paramref name="mask"/> is 1 up, 2 right, 4 down, 8 left.</summary>
    public static RawSource Hat(int index, int mask) => new(RawSourceKind.Hat, index, mask);

    /// <summary>One direction of an axis (+1 or -1), e.g. a d-pad reported as an axis.</summary>
    public static RawSource HalfAxis(int index, int sign) => new(RawSourceKind.HalfAxis, index, sign);

    /// <summary>A whole axis (sticks, or triggers that rest at one end).</summary>
    public static RawSource FullAxis(int index, bool inverted = false) => new(RawSourceKind.FullAxis, index, 0, inverted);

    /// <summary>The source in SDL mapping syntax: b3, h0.4, +a2, a1, a1~.</summary>
    public override string ToString() => Kind switch
    {
        RawSourceKind.Button => $"b{Index}",
        RawSourceKind.Hat => $"h{Index}.{Value}",
        RawSourceKind.HalfAxis => $"{(Value < 0 ? '-' : '+')}a{Index}",
        _ => $"a{Index}{(Inverted ? "~" : "")}",
    };
}

public enum RawSourceKind { Button, Hat, HalfAxis, FullAxis }

/// <summary>One step of the "press each button" controller setup.</summary>
internal sealed record MappingStep(string Field, string Prompt, bool Axis = false, bool Trigger = false);

/// <summary>
/// Builds SDL_GameControllerDB mapping lines and keeps the user's mapping file
/// (<c>gamecontrollerdb.txt</c> in the settings folder) up to date.
/// </summary>
internal static class ControllerMapping
{
    /// <summary>The setup steps, in order. Field names are SDL's (a = bottom face button, b = right, ...).</summary>
    public static readonly MappingStep[] Steps =
    [
        new("dpup", "D-pad Up"),
        new("dpdown", "D-pad Down"),
        new("dpleft", "D-pad Left"),
        new("dpright", "D-pad Right"),
        new("a", "Bottom face button"),
        new("b", "Right face button"),
        new("x", "Left face button"),
        new("y", "Top face button"),
        new("back", "Select / Back / Minus"),
        new("start", "Start / Plus"),
        new("leftshoulder", "Left shoulder (L / LB / L1)"),
        new("rightshoulder", "Right shoulder (R / RB / R1)"),
        new("lefttrigger", "Left trigger (ZL / LT / L2)", Trigger: true),
        new("righttrigger", "Right trigger (ZR / RT / R2)", Trigger: true),
        new("leftx", "Left stick: push LEFT", Axis: true),
        new("lefty", "Left stick: push UP", Axis: true),
        new("rightx", "Right stick: push LEFT", Axis: true),
        new("righty", "Right stick: push UP", Axis: true),
        new("leftstick", "Left stick press"),
        new("rightstick", "Right stick press"),
        new("guide", "Home / Guide"),
    ];

    public static string FilePath => Path.Combine(Path.GetDirectoryName(Settings.FilePath)!, "gamecontrollerdb.txt");

    public static string Platform =>
        OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "Mac OS X" : "Linux";

    /// <summary>Formats <c>guid,name,field:source,...,platform:X,</c>.</summary>
    public static string Build(string guid, string name, IReadOnlyDictionary<string, RawSource> sources, string platform)
    {
        var sb = new StringBuilder();
        sb.Append(guid).Append(',').Append(name.Replace(",", " ").Trim()).Append(',');
        foreach (var step in Steps)
            if (sources.TryGetValue(step.Field, out var source))
                sb.Append(step.Field).Append(':').Append(source).Append(',');
        sb.Append("platform:").Append(platform).Append(',');
        return sb.ToString();
    }

    /// <summary>
    /// Writes <paramref name="mapping"/> into the mapping file, replacing any earlier line for the
    /// same controller GUID and platform, and keeping every other line (comments included).
    /// </summary>
    public static void Save(string path, string mapping)
    {
        string guid = mapping[..mapping.IndexOf(',')];
        string platform = PlatformOf(mapping);
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : ["# AcidBoy controller mappings (SDL_GameControllerDB format)"];
        lines.RemoveAll(l => l.StartsWith(guid + ",", StringComparison.OrdinalIgnoreCase) && PlatformOf(l) == platform);
        lines.Add(mapping);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllLines(path, lines);
    }

    private static string PlatformOf(string line)
    {
        int at = line.IndexOf("platform:", StringComparison.Ordinal);
        if (at < 0) return "";
        int end = line.IndexOf(',', at);
        return end < 0 ? line[(at + 9)..] : line[(at + 9)..end];
    }
}
