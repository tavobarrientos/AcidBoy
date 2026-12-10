using AcidBoy.Desktop.Input;
using Raylib_cs;

namespace AcidBoy.Desktop.Ui;

/// <summary>
/// Keyboard and gamepad remapping. Select an action, then press a key or a controller button:
/// a key replaces the action's keys, a controller button replaces its gamepad controls. A key or
/// button can only drive one game button and one hotkey, so taking it from another action of the same
/// kind removes it there (R and fast-forward may share the right shoulder: R wins in Game Boy Advance games).
/// Esc and F1 (and Guide/Home on controllers) are reserved for the menu.
/// </summary>
internal sealed class ControlsScreen : MenuScreen
{
    private static readonly (InputAction Action, string Label)[] Actions =
    [
        (InputAction.Up, "Up"),
        (InputAction.Down, "Down"),
        (InputAction.Left, "Left"),
        (InputAction.Right, "Right"),
        (InputAction.A, "A"),
        (InputAction.B, "B"),
        (InputAction.Start, "Start"),
        (InputAction.Select, "Select"),
        (InputAction.L, "L (GBA)"),
        (InputAction.R, "R (GBA)"),
        (InputAction.FastForward, "Fast forward (hold)"),
        (InputAction.Pause, "Pause"),
        (InputAction.Reset, "Reset"),
        (InputAction.ToggleBorder, "Toggle SGB border"),
        (InputAction.Fullscreen, "Fullscreen"),
        (InputAction.SwitchLinkSide, "Switch linked game"),
        (InputAction.Chat, "Online chat"),
        (InputAction.SaveState, "Save state"),
        (InputAction.LoadState, "Load state"),
        (InputAction.PreviousStateSlot, "Previous state slot"),
        (InputAction.NextStateSlot, "Next state slot"),
    ];

    private readonly Settings _settings;
    private readonly InputManager _input;
    private readonly Action<string> _showMessage;
    private InputAction? _capturing;

    public ControlsScreen(Settings settings, InputManager input, Action<string> showMessage) : base("Controls")
    {
        _settings = settings;
        _input = input;
        _showMessage = showMessage;

        foreach (var (action, label) in Actions)
        {
            var a = action;
            Items.Add(new MenuItem
            {
                Label = label,
                Value = () => _capturing == a ? "press a key or button..." : $"{DescribeKeys(a)}  |  {DescribePad(a)}",
                Hint = "Enter: rebind (press a key or a controller button)   Delete: clear",
                Activate = () => _capturing = a,
            });
        }

        Items.Add(new MenuItem
        {
            Label = "Swap gamepad A and B",
            Hint = "Switch between A on the right button (Game Boy / Nintendo) and A on the bottom button (Xbox / PlayStation)",
            Activate = () =>
            {
                var bindings = _settings.PadBindings;
                (bindings[InputAction.A], bindings[InputAction.B]) = (_settings.PadInputsFor(InputAction.B), _settings.PadInputsFor(InputAction.A));
                _settings.Save();
                _showMessage($"Game Boy A is now {DescribePad(InputAction.A)}");
            },
        });
        Items.Add(new MenuItem
        {
            Label = "Restore default controls",
            Activate = () =>
            {
                _settings.KeyBindings = Settings.DefaultKeyBindings();
                _settings.PadBindings = Settings.DefaultPadBindings();
                _settings.Save();
                _showMessage("Default controls restored");
            },
        });
    }

    public override string? Subtitle
    {
        get
        {
            var pad = _input.LastUsed ?? _input.Pads.FirstOrDefault();
            return pad is null
                ? "Keyboard  |  Gamepad (no controller connected)"
                : $"Keyboard  |  {pad.Pad.Name}";
        }
    }

    protected override string HelpText => _capturing is null
        ? "Enter: rebind   Delete: clear   Esc: back"
        : "Press the new key or button   Esc / Home: cancel";

    public override void OnHide() => _settings.Save();

    protected override bool HandleInput(MenuSystem menu, UiInput input)
    {
        if (_capturing is { } action)
        {
            if (_input.FirstPressed() is { } pad)
            {
                if (pad == PadInput.Guide) _capturing = null;
                else
                {
                    BindPad(action, pad);
                    _capturing = null;
                }
                return true;
            }

            var key = (KeyboardKey)Raylib.GetKeyPressed();
            if (key == KeyboardKey.Null) return true;
            if (key == KeyboardKey.Escape)
            {
                _capturing = null;
                return true;
            }
            if (key == KeyboardKey.F1)
            {
                _showMessage("F1 is reserved for the menu");
                return true;
            }
            BindKey(action, key);
            _capturing = null;
            return true;
        }

        if (Raylib.IsKeyPressed(KeyboardKey.Delete) && Selected < Actions.Length)
        {
            _settings.KeyBindings[Actions[Selected].Action] = [];
            _settings.PadBindings[Actions[Selected].Action] = [];
            _settings.Save();
            return true;
        }
        return false;
    }

    private void BindKey(InputAction action, KeyboardKey key)
    {
        foreach (var other in Bind(_settings.KeyBindings, action, key))
            _showMessage($"{key} moved from {other} to {action}");
        _settings.Save();
    }

    private void BindPad(InputAction action, PadInput input)
    {
        foreach (var other in Bind(_settings.PadBindings, action, input))
            _showMessage($"{_input.Describe(input)} moved from {other} to {action}");
        _settings.Save();
    }

    /// <summary>
    /// Makes <paramref name="control"/> the only binding of <paramref name="action"/> and takes it from the other
    /// actions of the same kind (game buttons, or hotkeys); returns those actions.
    /// </summary>
    internal static List<InputAction> Bind<T>(Dictionary<InputAction, T[]> bindings, InputAction action, T control)
    {
        var movedFrom = new List<InputAction>();
        foreach (var (other, controls) in bindings.ToList())
        {
            if (other == action || other.IsGameButton() != action.IsGameButton() || !controls.Contains(control)) continue;
            bindings[other] = controls.Where(c => !EqualityComparer<T>.Default.Equals(c, control)).ToArray();
            movedFrom.Add(other);
        }
        bindings[action] = [control];
        return movedFrom;
    }

    private string DescribeKeys(InputAction action)
    {
        var keys = _settings.KeysFor(action);
        return keys.Length == 0 ? "-" : string.Join(", ", keys.Select(k => k.ToString()));
    }

    private string DescribePad(InputAction action)
    {
        var inputs = _settings.PadInputsFor(action);
        return inputs.Length == 0 ? "-" : string.Join(", ", inputs.Select(_input.Describe));
    }
}
