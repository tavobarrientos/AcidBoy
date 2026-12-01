namespace AcidBoy.Desktop.Input;

/// <summary>
/// A bindable gamepad control. Buttons are named by <b>position</b> (South = bottom face button),
/// so a binding means the same physical button on Xbox, PlayStation and Nintendo layouts.
/// The first 21 values match SDL's <c>SDL_GamepadButton</c> numbering; the rest are stick
/// directions and triggers treated as buttons.
/// </summary>
public enum PadInput
{
    South, East, West, North,
    Back, Guide, Start,
    LeftStick, RightStick,
    LeftShoulder, RightShoulder,
    DpadUp, DpadDown, DpadLeft, DpadRight,
    Misc1,
    RightPaddle1, LeftPaddle1, RightPaddle2, LeftPaddle2,
    Touchpad,

    LeftStickUp, LeftStickDown, LeftStickLeft, LeftStickRight,
    RightStickUp, RightStickDown, RightStickLeft, RightStickRight,
    LeftTrigger, RightTrigger,
}

/// <summary>Controller family, used for button names and the menu confirm button.</summary>
public enum GamepadKind
{
    Generic,
    Xbox,
    PlayStation,
    /// <summary>Switch Pro Controller, a Joy-Con pair, or a controller using Nintendo's layout.</summary>
    Nintendo,
    /// <summary>A single Joy-Con held sideways.</summary>
    JoyCon,
    GameCube,
    Steam,
}

internal static class PadInputs
{
    /// <summary>Number of real buttons (values below this are buttons; the rest are axes).</summary>
    public const int ButtonCount = (int)PadInput.Touchpad + 1;

    public static readonly PadInput[] All = Enum.GetValues<PadInput>();

    public static bool IsButton(this PadInput input) => (int)input < ButtonCount;

    /// <summary>
    /// The button that confirms in menus. Nintendo controllers put "A" on the right and use it to
    /// confirm, everyone else confirms with the bottom button.
    /// </summary>
    public static PadInput ConfirmButton(GamepadKind kind) =>
        kind is GamepadKind.Nintendo or GamepadKind.GameCube ? PadInput.East : PadInput.South;

    public static PadInput CancelButton(GamepadKind kind) =>
        kind is GamepadKind.Nintendo or GamepadKind.GameCube ? PadInput.South : PadInput.East;

    /// <summary>The name printed on (or used for) a control of the given controller family.</summary>
    public static string Describe(PadInput input, GamepadKind kind) => input switch
    {
        PadInput.South => Face(kind, "A", "Cross", "B", "Bottom button"),
        PadInput.East => Face(kind, "B", "Circle", "A", "Right button"),
        PadInput.West => Face(kind, "X", "Square", "Y", "Left button"),
        PadInput.North => Face(kind, "Y", "Triangle", "X", "Top button"),
        PadInput.Back => Face(kind, "View", "Share", "-", "Select"),
        PadInput.Start => Face(kind, "Menu", "Options", "+", "Start"),
        PadInput.Guide => Face(kind, "Xbox", "PS", "Home", "Guide"),
        PadInput.LeftShoulder => Face(kind, "LB", "L1", "L", "Left shoulder"),
        PadInput.RightShoulder => Face(kind, "RB", "R1", "R", "Right shoulder"),
        PadInput.LeftTrigger => Face(kind, "LT", "L2", "ZL", "Left trigger"),
        PadInput.RightTrigger => Face(kind, "RT", "R2", "ZR", "Right trigger"),
        PadInput.LeftStick => Face(kind, "LS", "L3", "L stick press", "Left stick press"),
        PadInput.RightStick => Face(kind, "RS", "R3", "R stick press", "Right stick press"),
        PadInput.Misc1 => Face(kind, "Share", "Mic", "Capture", "Misc"),
        PadInput.DpadUp => "D-pad Up",
        PadInput.DpadDown => "D-pad Down",
        PadInput.DpadLeft => "D-pad Left",
        PadInput.DpadRight => "D-pad Right",
        PadInput.LeftStickUp => "L stick Up",
        PadInput.LeftStickDown => "L stick Down",
        PadInput.LeftStickLeft => "L stick Left",
        PadInput.LeftStickRight => "L stick Right",
        PadInput.RightStickUp => "R stick Up",
        PadInput.RightStickDown => "R stick Down",
        PadInput.RightStickLeft => "R stick Left",
        PadInput.RightStickRight => "R stick Right",
        PadInput.RightPaddle1 => "Paddle R1",
        PadInput.LeftPaddle1 => "Paddle L1",
        PadInput.RightPaddle2 => "Paddle R2",
        PadInput.LeftPaddle2 => "Paddle L2",
        PadInput.Touchpad => "Touchpad",
        _ => input.ToString(),
    };

    private static string Face(GamepadKind kind, string xbox, string playStation, string nintendo, string generic) => kind switch
    {
        GamepadKind.Xbox or GamepadKind.Steam => xbox,
        GamepadKind.PlayStation => playStation,
        GamepadKind.Nintendo or GamepadKind.GameCube => nintendo,
        _ => generic,
    };
}
