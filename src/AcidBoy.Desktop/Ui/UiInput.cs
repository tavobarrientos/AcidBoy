using System.Numerics;
using AcidBoy.Desktop.Input;
using Raylib_cs;

namespace AcidBoy.Desktop.Ui;

/// <summary>
/// Menu navigation input for one frame, merged from the keyboard, every controller and the mouse.
/// Held directions auto-repeat so long lists can be scrolled.
/// </summary>
internal sealed class UiInput
{
    private const double RepeatDelay = 0.35;
    private const double RepeatInterval = 0.07;

    private readonly Dictionary<string, double> _heldSince = [];
    private readonly Dictionary<string, double> _lastRepeat = [];
    private Vector2 _lastMouse;

    public bool Up { get; private set; }
    public bool Down { get; private set; }
    public bool Left { get; private set; }
    public bool Right { get; private set; }
    public bool PageUp { get; private set; }
    public bool PageDown { get; private set; }
    public bool Home { get; private set; }
    public bool End { get; private set; }
    public bool Confirm { get; private set; }
    public bool Back { get; private set; }

    /// <summary>Backspace: "go up one level" in the file browser.</summary>
    public bool Parent { get; private set; }

    /// <summary>A printable character typed this frame (type-to-jump in lists).</summary>
    public char? Typed { get; private set; }

    /// <summary>Every printable ASCII character typed this frame (text entry).</summary>
    public string TypedText { get; private set; } = "";

    /// <summary>Every printable character typed this frame, including accents and other scripts.</summary>
    public string TypedUnicode { get; private set; } = "";

    public Vector2 Mouse { get; private set; }
    public bool MouseMoved { get; private set; }
    public float Wheel { get; private set; }
    public bool Click { get; private set; }
    public bool RightClick { get; private set; }

    /// <summary>The top face button (Y on Xbox layouts) was pressed: Shift on the on-screen keyboard, places in the file browser.</summary>
    public bool PadNorth { get; private set; }

    /// <summary>Start was pressed on a controller: OK on the on-screen keyboard.</summary>
    public bool PadStart { get; private set; }

    /// <summary>
    /// The most recent menu input came from a controller rather than the keyboard or mouse. Screens
    /// use it to show the on-screen keyboard and controller button names.
    /// </summary>
    public bool LastInputWasPad { get; private set; }

    private InputManager? _pads;

    /// <summary>Names a controller button for the controller in use ("A", "Cross", ...).</summary>
    public string PadName(PadInput input) => _pads?.Describe(input) ?? PadInputs.Describe(input, GamepadKind.Generic);

    /// <summary>The controller's menu confirm and cancel buttons, named for the controller in use.</summary>
    public string PadConfirmName => PadName(PadInputs.ConfirmButton(PadKind));
    public string PadCancelName => PadName(PadInputs.CancelButton(PadKind));

    private GamepadKind PadKind => _pads?.LastUsed?.Pad.Kind ?? GamepadKind.Generic;

    public void Poll(InputManager pads)
    {
        _pads = pads;
        bool PadDown(params PadInput[] inputs) => inputs.Any(pads.AnyDown);

        Up = Repeat("up", Raylib.IsKeyDown(KeyboardKey.Up) || PadDown(PadInput.DpadUp, PadInput.LeftStickUp));
        Down = Repeat("down", Raylib.IsKeyDown(KeyboardKey.Down) || PadDown(PadInput.DpadDown, PadInput.LeftStickDown));
        Left = Repeat("left", Raylib.IsKeyDown(KeyboardKey.Left) || PadDown(PadInput.DpadLeft, PadInput.LeftStickLeft));
        Right = Repeat("right", Raylib.IsKeyDown(KeyboardKey.Right) || PadDown(PadInput.DpadRight, PadInput.LeftStickRight));
        PageUp = Repeat("pgup", Raylib.IsKeyDown(KeyboardKey.PageUp) || PadDown(PadInput.LeftShoulder));
        PageDown = Repeat("pgdn", Raylib.IsKeyDown(KeyboardKey.PageDown) || PadDown(PadInput.RightShoulder));
        Home = Raylib.IsKeyPressed(KeyboardKey.Home);
        End = Raylib.IsKeyPressed(KeyboardKey.End);

        // Confirm/cancel follow each controller's convention (A confirms on Nintendo pads).
        Confirm = Raylib.IsKeyPressed(KeyboardKey.Enter) || Raylib.IsKeyPressed(KeyboardKey.KpEnter) || pads.ConfirmPressed();
        Back = Raylib.IsKeyPressed(KeyboardKey.Escape) || pads.CancelPressed();
        Parent = Raylib.IsKeyPressedRepeat(KeyboardKey.Backspace) || Raylib.IsKeyPressed(KeyboardKey.Backspace)
                 || pads.AnyPressed(PadInput.West);

        var typed = new System.Text.StringBuilder();
        var unicode = new System.Text.StringBuilder();
        for (int c = Raylib.GetCharPressed(); c != 0; c = Raylib.GetCharPressed())
        {
            if (c is >= 32 and < 127) typed.Append((char)c);
            if (c >= 32 && c != 127 && c <= 0x10FFFF && c is < 0xD800 or > 0xDFFF) unicode.Append(char.ConvertFromUtf32(c));
        }
        TypedText = typed.ToString();
        TypedUnicode = unicode.ToString();
        Typed = TypedText.Length > 0 ? TypedText[0] : null;

        Mouse = Raylib.GetMousePosition();
        MouseMoved = Vector2.DistanceSquared(Mouse, _lastMouse) > 0.5f;
        _lastMouse = Mouse;
        Wheel = Raylib.GetMouseWheelMove();
        Click = Raylib.IsMouseButtonPressed(MouseButton.Left);
        RightClick = Raylib.IsMouseButtonPressed(MouseButton.Right);

        PadNorth = pads.AnyPressed(PadInput.North);
        PadStart = pads.AnyPressed(PadInput.Start);
        if (pads.FirstPressed() is not null) LastInputWasPad = true;
        if (KeyboardOrMouseUsed()) LastInputWasPad = false;
    }

    private bool KeyboardOrMouseUsed()
    {
        if (TypedUnicode.Length > 0 || Click || RightClick || Wheel != 0) return true;
        foreach (var key in NavigationKeys)
            if (Raylib.IsKeyPressed(key)) return true;
        return false;
    }

    private static readonly KeyboardKey[] NavigationKeys =
    [
        KeyboardKey.Up, KeyboardKey.Down, KeyboardKey.Left, KeyboardKey.Right, KeyboardKey.Enter, KeyboardKey.KpEnter,
        KeyboardKey.Escape, KeyboardKey.Backspace, KeyboardKey.Delete, KeyboardKey.Tab, KeyboardKey.PageUp, KeyboardKey.PageDown,
    ];

    /// <summary>True on the first frame a control is held, then repeatedly after a delay.</summary>
    private bool Repeat(string id, bool held)
    {
        double now = Raylib.GetTime();
        if (!held)
        {
            _heldSince.Remove(id);
            return false;
        }
        if (!_heldSince.TryGetValue(id, out double since))
        {
            _heldSince[id] = now;
            _lastRepeat[id] = now;
            return true;
        }
        if (now - since < RepeatDelay || now - _lastRepeat[id] < RepeatInterval) return false;
        _lastRepeat[id] = now;
        return true;
    }
}
