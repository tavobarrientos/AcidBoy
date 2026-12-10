using AcidBoy.GB.Hardware;

namespace AcidBoy.Client;

/// <summary>The hardware model setting: "auto" or a built-in model's short name, as both apps store it.</summary>
public static class HardwareModels
{
    public const string Auto = HardwareModel.AutoName;

    /// <summary>The choices offered in settings, in order.</summary>
    public static readonly string[] Choices = [Auto, "dmg", "mgb", "cgb", "agb", "sgb", "sgb2"];

    /// <summary>The model to emulate, or null for auto (picked from the cartridge header).</summary>
    public static HardwareModel? Parse(string? name) => HardwareModel.Parse(name);

    /// <summary>True for "auto" and every built-in model's short name.</summary>
    public static bool IsValid(string? name) =>
        name is not null && (name.Equals(Auto, StringComparison.OrdinalIgnoreCase) || HardwareModel.FromName(name) is not null);

    /// <summary>"CGB - Game Boy Color", or "Auto". The AGB says it runs Game Boy Color games: it isn't GBA emulation.</summary>
    public static string Describe(string? name) => Parse(name) switch
    {
        null => "Auto",
        { } model when model == HardwareModel.Agb => $"{model.ShortName} - Game Boy Color games on a GBA",
        { } model => $"{model.ShortName} - {model.Name}",
    };
}
