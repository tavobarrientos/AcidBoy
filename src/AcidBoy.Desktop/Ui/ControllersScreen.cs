using AcidBoy.Desktop.Input;

namespace AcidBoy.Desktop.Ui;

/// <summary>
/// Connected controllers and the player each one drives, plus stick sensitivity, rumble and the
/// setup of controllers SDL does not recognize. Rebuilt whenever a controller is plugged in or out.
/// </summary>
internal sealed class ControllersScreen : MenuScreen
{
    private readonly Settings _settings;
    private readonly InputManager _input;
    private readonly Action<string> _showMessage;
    private readonly MenuSystem _menu;
    private int _builtVersion = -1;
    private int _builtDevices = -1;

    public ControllersScreen(Settings settings, InputManager input, MenuSystem menu, Action<string> showMessage) : base("Controllers")
    {
        _menu = menu;
        _settings = settings;
        _input = input;
        _showMessage = showMessage;
        Rebuild();
    }

    public override string? Subtitle => $"Keyboard is always player 1   Input: {_input.Backend.Name}";

    private SdlInput? Sdl => _input.Backend as SdlInput;

    public override void OnHide() => _settings.Save();

    protected override bool HandleInput(MenuSystem menu, UiInput input)
    {
        if (_builtVersion != _input.Version || _builtDevices != (Sdl?.DeviceVersion ?? 0)) Rebuild();
        return false;
    }

    private void Rebuild()
    {
        _builtVersion = _input.Version;
        _builtDevices = Sdl?.DeviceVersion ?? 0;
        int selected = Selected;
        Items.Clear();

        if (_input.Pads.Count == 0)
            Items.Add(new MenuItem { Label = "No controllers connected", Enabled = () => false });

        foreach (var pad in _input.Pads)
        {
            var p = pad;
            Items.Add(new MenuItem
            {
                Label = p.Pad.Name,
                Value = () => $"Player {p.Player + 1}",
                Hint = p.Pad.CanRumble
                    ? "Left/Right: change player   Enter: vibrate to identify this controller"
                    : "Left/Right: change player",
                Adjust = d => _input.Assign(p, p.Player + d),
                Activate = () =>
                {
                    p.Pad.Rumble(0.8f, 0.8f, 400);
                    _showMessage($"{p.Pad.Name}: player {p.Player + 1}");
                },
            });
        }

        if (Sdl is { } sdl)
        {
            foreach (var (id, name, isGamepad) in sdl.Joysticks().Where(j => !j.IsGamepad))
            {
                uint joystick = id;
                Items.Add(new MenuItem
                {
                    Label = $"{name} (not recognized)",
                    Value = () => "Set up...",
                    Hint = "Press each button when asked to make this controller work",
                    Activate = () => OpenWizard(joystick),
                });
            }
            Items.Add(new MenuItem
            {
                Label = "Remap a controller...",
                Hint = "Fix a controller whose buttons are recognized wrongly",
                Enabled = () => _input.Pads.Count > 0,
                Activate = () =>
                {
                    var pick = new MenuScreen("Remap which controller?");
                    foreach (var (id, name, _) in sdl.Joysticks())
                    {
                        uint joystick = id;
                        pick.Items.Add(new MenuItem { Label = name, Activate = () => OpenWizard(joystick) });
                    }
                    _menu.Push(pick);
                },
            });
        }

        Items.Add(new MenuItem
        {
            Label = "Stick sensitivity",
            Value = () => $"{_settings.StickThreshold}%",
            Hint = "How far a stick or trigger must move to count as pressed (lower = more sensitive)",
            Adjust = d => _settings.StickThreshold = Math.Clamp(_settings.StickThreshold + d * 10, 20, 90),
        });
        Items.Add(new MenuItem
        {
            Label = "Rumble",
            Value = () => _settings.Rumble ? "On" : "Off",
            Hint = Sdl is null ? "Rumble needs SDL3, which could not be loaded" : "Vibrate player 1's controller in rumble cartridges",
            Enabled = () => Sdl is not null,
            Adjust = _ =>
            {
                _settings.Rumble = !_settings.Rumble;
                if (!_settings.Rumble) _input.StopRumble();
            },
        });

        Selected = Math.Clamp(selected, 0, Items.Count - 1);
    }

    public override void OnShow() => Rebuild();

    private void OpenWizard(uint joystickId)
    {
        if (Sdl is not { } sdl) return;
        var joystick = SdlRawJoystick.Open(joystickId);
        if (joystick is null)
        {
            _showMessage("Could not open the controller");
            return;
        }
        _menu.Push(new MappingWizardScreen(joystick, sdl, _input, _showMessage));
    }
}
