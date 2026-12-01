using AcidBoy.Desktop.Input;
using Raylib_cs;

namespace AcidBoy.Desktop.Ui;

/// <summary>
/// "Press each button" setup for a controller SDL does not recognize (or maps wrongly). The result
/// is an SDL mapping line, applied immediately and saved to <c>gamecontrollerdb.txt</c> in the
/// settings folder so it is loaded on every start.
/// </summary>
internal sealed class MappingWizardScreen : MenuScreen
{
    private readonly SdlRawJoystick _joystick;
    private readonly SdlInput _sdl;
    private readonly Action<string> _showMessage;
    private readonly MappingRecorder _recorder;

    public MappingWizardScreen(SdlRawJoystick joystick, SdlInput sdl, InputManager input, Action<string> showMessage)
        : base($"Set up {joystick.Name}")
    {
        _joystick = joystick;
        _sdl = sdl;
        _showMessage = showMessage;
        _recorder = new MappingRecorder(joystick);

        for (int i = 0; i < ControllerMapping.Steps.Length; i++)
        {
            var step = ControllerMapping.Steps[i];
            int index = i;
            Items.Add(new MenuItem
            {
                Label = step.Prompt,
                Value = () => _recorder.Sources.TryGetValue(step.Field, out var source) ? source.ToString()
                    : index == _recorder.Step ? "press now..."
                    : index < _recorder.Step ? "skipped" : "",
            });
        }
    }

    public override string? Subtitle =>
        $"{_joystick.ButtonCount} buttons, {_joystick.AxisCount} axes, {_joystick.HatCount} hats   (missing controls can be skipped)";

    protected override string HelpText => "Space: skip   Backspace: previous   Esc: cancel";

    public override void OnHide() => _joystick.Dispose();

    protected override bool HandleInput(MenuSystem menu, UiInput input)
    {
        // Controller buttons are being recorded, so only the keyboard controls this screen.
        if (Raylib.IsKeyPressed(KeyboardKey.Escape))
        {
            menu.Pop();
            return true;
        }
        if (Raylib.IsKeyPressed(KeyboardKey.Space) || Raylib.IsKeyPressed(KeyboardKey.Tab)) _recorder.Skip();
        else if (Raylib.IsKeyPressed(KeyboardKey.Backspace)) _recorder.Back();
        else _recorder.Update();

        if (_recorder.Done)
        {
            Finish();
            menu.Pop();
            return true;
        }
        Selected = _recorder.Step;
        EnsureVisible();
        return true;
    }

    private void Finish()
    {
        if (_recorder.Sources.Count == 0)
        {
            _showMessage("Nothing was recorded; mapping not changed");
            return;
        }
        string mapping = ControllerMapping.Build(_joystick.Guid, _joystick.Name, _recorder.Sources, ControllerMapping.Platform);
        if (!_sdl.AddMapping(mapping, out string error))
        {
            _showMessage($"Mapping rejected: {error}");
            return;
        }
        try
        {
            ControllerMapping.Save(ControllerMapping.FilePath, mapping);
            _showMessage($"{_joystick.Name} is set up");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _showMessage($"Mapping works but could not be saved: {ex.Message}");
        }
    }
}
