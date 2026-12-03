using AcidBoy.Core.Hardware;

namespace AcidBoy.Client;

/// <summary>The hardware model setting: "auto" or a built-in model's short name, as both apps store it.</summary>
public static class HardwareModels
{
    public const string Auto = "auto";

    /// <summary>The choices offered in settings, in order.</summary>
    public static readonly string[] Choices = [Auto, "dmg", "mgb", "cgb", "agb", "sgb", "sgb2"];

    /// <summary>The model to emulate, or null for auto (picked from the cartridge header).</summary>
    public static HardwareModel? Parse(string? name) =>
        name is null || name.Equals(Auto, StringComparison.OrdinalIgnoreCase) ? null : HardwareModel.FromName(name);

    /// <summary>True for "auto" and every built-in model's short name.</summary>
    public static bool IsValid(string? name) =>
        name is not null && (name.Equals(Auto, StringComparison.OrdinalIgnoreCase) || HardwareModel.FromName(name) is not null);

    /// <summary>"CGB - Game Boy Color", or "Auto".</summary>
    public static string Describe(string? name) =>
        Parse(name) is { } model ? $"{model.ShortName} - {model.Name}" : "Auto";
}
