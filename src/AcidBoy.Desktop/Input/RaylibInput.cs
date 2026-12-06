using Raylib_cs;

namespace AcidBoy.Desktop.Input;

/// <summary>
/// Fallback used when SDL3 cannot be loaded: Raylib's GLFW gamepads. No rumble, no LEDs, and
/// only controllers in GLFW's built-in database (or added mapping files) are recognized.
/// </summary>
internal sealed class RaylibInput : IInputBackend
{
    private const int MaxPads = 4;
    private readonly RaylibGamepad?[] _slots = new RaylibGamepad?[MaxPads];
    private readonly List<IGamepad> _gamepads = [];

    public string Name => "Raylib (basic)";
    public IReadOnlyList<IGamepad> Gamepads => _gamepads;

    public void LoadMappings(string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            Raylib.SetGamepadMappings(File.ReadAllText(path));
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"Could not read controller mappings '{path}': {ex.Message}");
        }
    }

    public void Update()
    {
        bool changed = false;
        for (int i = 0; i < MaxPads; i++)
        {
            bool available = Raylib.IsGamepadAvailable(i);
            if (available && _slots[i] is null) { _slots[i] = new RaylibGamepad(i); changed = true; }
            else if (!available && _slots[i] is not null) { _slots[i] = null; changed = true; }
        }
        if (!changed) return;
        _gamepads.Clear();
        foreach (var pad in _slots)
            if (pad is not null) _gamepads.Add(pad);
    }

    public void Dispose() { }
}

internal sealed class RaylibGamepad(int index) : IGamepad
{
    public uint Id { get; } = (uint)index;
    public string Name { get; } = Raylib.GetGamepadName_(index) is { Length: > 0 } n ? n : $"Gamepad {index + 1}";
    public GamepadKind Kind => KindFromName(Name);
    public string Identity => Name;
    public bool CanRumble => false;

    public bool IsDown(PadInput input, float threshold)
    {
        float Axis(GamepadAxis a) => Raylib.GetGamepadAxisMovement(index, a);
        bool Btn(GamepadButton b) => Raylib.IsGamepadButtonDown(index, b);
        return input switch
        {
            PadInput.South => Btn(GamepadButton.RightFaceDown),
            PadInput.East => Btn(GamepadButton.RightFaceRight),
            PadInput.West => Btn(GamepadButton.RightFaceLeft),
            PadInput.North => Btn(GamepadButton.RightFaceUp),
            PadInput.Back => Btn(GamepadButton.MiddleLeft),
            PadInput.Guide => Btn(GamepadButton.Middle),
            PadInput.Start => Btn(GamepadButton.MiddleRight),
            PadInput.LeftStick => Btn(GamepadButton.LeftThumb),
            PadInput.RightStick => Btn(GamepadButton.RightThumb),
            PadInput.LeftShoulder => Btn(GamepadButton.LeftTrigger1),
            PadInput.RightShoulder => Btn(GamepadButton.RightTrigger1),
            PadInput.DpadUp => Btn(GamepadButton.LeftFaceUp),
            PadInput.DpadDown => Btn(GamepadButton.LeftFaceDown),
            PadInput.DpadLeft => Btn(GamepadButton.LeftFaceLeft),
            PadInput.DpadRight => Btn(GamepadButton.LeftFaceRight),
            PadInput.LeftStickUp => Axis(GamepadAxis.LeftY) < -threshold,
            PadInput.LeftStickDown => Axis(GamepadAxis.LeftY) > threshold,
            PadInput.LeftStickLeft => Axis(GamepadAxis.LeftX) < -threshold,
            PadInput.LeftStickRight => Axis(GamepadAxis.LeftX) > threshold,
            PadInput.RightStickUp => Axis(GamepadAxis.RightY) < -threshold,
            PadInput.RightStickDown => Axis(GamepadAxis.RightY) > threshold,
            PadInput.RightStickLeft => Axis(GamepadAxis.RightX) < -threshold,
            PadInput.RightStickRight => Axis(GamepadAxis.RightX) > threshold,
            // GLFW triggers rest at -1 and reach +1 when fully pressed.
            PadInput.LeftTrigger => Btn(GamepadButton.LeftTrigger2) || (Axis(GamepadAxis.LeftTrigger) + 1) / 2 > threshold,
            PadInput.RightTrigger => Btn(GamepadButton.RightTrigger2) || (Axis(GamepadAxis.RightTrigger) + 1) / 2 > threshold,
            _ => false,
        };
    }

    public string Describe(PadInput input) => PadInputs.Describe(input, Kind);
    public void Rumble(float low, float high, int durationMs) { }
    public void SetPlayer(int player) { }

    internal static GamepadKind KindFromName(string name)
    {
        string n = name.ToLowerInvariant();
        if (n.Contains("steam")) return GamepadKind.Steam; // Steam Deck, Steam Controller, Steam Input's virtual pads
        if (n.Contains("xbox") || n.Contains("xinput")) return GamepadKind.Xbox;
        if (n.Contains("ps3") || n.Contains("ps4") || n.Contains("ps5") || n.Contains("dualshock")
            || n.Contains("dualsense") || n.Contains("playstation")) return GamepadKind.PlayStation;
        if (n.Contains("joy-con (l)") || n.Contains("joy-con (r)")) return GamepadKind.JoyCon;
        if (n.Contains("switch") || n.Contains("joy-con") || n.Contains("nintendo")) return GamepadKind.Nintendo;
        return GamepadKind.Generic;
    }
}
