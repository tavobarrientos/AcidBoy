using SDL;
using static SDL.SDL3;

namespace AcidBoy.Desktop.Input;

/// <summary>
/// Controller input through SDL3 (only its gamepad subsystem; Raylib still owns the window).
/// SDL ships its own drivers for PlayStation, Switch and Xbox controllers over USB and Bluetooth,
/// combines two Joy-Cons into one controller, supports rumble and player LEDs, and recognizes
/// thousands of other controllers (8BitDo, GameSir, ...) from its built-in mapping database.
/// </summary>
internal sealed unsafe class SdlInput : IInputBackend
{
    private readonly List<SdlGamepad> _gamepads = [];
    private bool _disposed;

    private SdlInput() { }

    public string Name => "SDL " + FormatVersion(SDL_GetVersion());

    public IReadOnlyList<IGamepad> Gamepads => _gamepads;

    /// <summary>Raised when joysticks are plugged in or removed (including unrecognized ones).</summary>
    public int DeviceVersion { get; private set; }

    /// <summary>Starts SDL's gamepad subsystem, or returns null if SDL is missing or fails.</summary>
    public static SdlInput? TryCreate()
    {
        try
        {
            SDL_SetHint("SDL_NO_SIGNAL_HANDLERS", "1");
            // The window belongs to Raylib, so SDL never sees focus; keep reading controllers.
            SDL_SetHint("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS", "1");
            SDL_SetHint("SDL_JOYSTICK_HIDAPI_COMBINE_JOY_CONS", "1");

            if (!SDL_Init(SDL_InitFlags.SDL_INIT_GAMEPAD))
            {
                Console.Error.WriteLine($"SDL gamepad support unavailable: {SDL_GetError()}");
                return null;
            }
            var input = new SdlInput();
            input.OpenConnected();
            return input;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Console.Error.WriteLine($"SDL3 could not be loaded ({ex.Message}); using basic gamepad support.");
            return null;
        }
    }

    public void LoadMappings(string path)
    {
        if (!File.Exists(path)) return;
        int added = SDL_AddGamepadMappingsFromFile(path);
        if (added < 0) Console.Error.WriteLine($"Could not read controller mappings '{path}': {SDL_GetError()}");
    }

    /// <summary>Adds or replaces one mapping. Returns false (with SDL's error) if it is invalid.</summary>
    public bool AddMapping(string mapping, out string error)
    {
        error = "";
        if (SDL_AddGamepadMapping(mapping) >= 0) return true;
        error = SDL_GetError() ?? "invalid mapping";
        return false;
    }

    public void Update()
    {
        SDL_Event e;
        while (SDL_PollEvent(&e))
        {
            switch ((SDL_EventType)e.type)
            {
                case SDL_EventType.SDL_EVENT_GAMEPAD_ADDED:
                    Open(e.gdevice.which);
                    break;
                case SDL_EventType.SDL_EVENT_GAMEPAD_REMOVED:
                    Close(e.gdevice.which);
                    break;
                case SDL_EventType.SDL_EVENT_JOYSTICK_ADDED:
                case SDL_EventType.SDL_EVENT_JOYSTICK_REMOVED:
                    DeviceVersion++;
                    break;
            }
        }
        SDL_UpdateGamepads();
    }

    /// <summary>Every connected joystick, recognized as a gamepad or not (for the mapping wizard).</summary>
    public List<(uint Id, string Name, bool IsGamepad)> Joysticks()
    {
        var list = new List<(uint, string, bool)>();
        using var ids = SDL_GetJoysticks();
        if (ids is null) return list;
        for (int i = 0; i < ids.Count; i++)
        {
            SDL_JoystickID id = ids[i];
            list.Add(((uint)id, SDL_GetJoystickNameForID(id) ?? "Unknown controller", SDL_IsGamepad(id)));
        }
        return list;
    }

    private void OpenConnected()
    {
        using var ids = SDL_GetGamepads();
        if (ids is null) return;
        for (int i = 0; i < ids.Count; i++) Open(ids[i]);
    }

    private void Open(SDL_JoystickID id)
    {
        if (_gamepads.Any(g => g.Id == (uint)id)) return;
        SDL_Gamepad* handle = SDL_OpenGamepad(id);
        if (handle is null)
        {
            Console.Error.WriteLine($"Could not open controller: {SDL_GetError()}");
            return;
        }
        _gamepads.Add(new SdlGamepad(handle, id));
        DeviceVersion++;
    }

    private void Close(SDL_JoystickID id)
    {
        int index = _gamepads.FindIndex(g => g.Id == (uint)id);
        if (index < 0) return;
        _gamepads[index].Close();
        _gamepads.RemoveAt(index);
        DeviceVersion++;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var pad in _gamepads) pad.Close();
        _gamepads.Clear();
        SDL_Quit();
    }

    internal static string GuidString(SDL_GUID guid)
    {
        byte* buffer = stackalloc byte[33];
        SDL_GUIDToString(guid, buffer, 33);
        return new string((sbyte*)buffer);
    }

    private static string FormatVersion(int v) => $"{v / 1000000}.{v / 1000 % 1000}.{v % 1000}";
}

internal sealed unsafe class SdlGamepad : IGamepad
{
    private SDL_Gamepad* _handle;

    public SdlGamepad(SDL_Gamepad* handle, SDL_JoystickID id)
    {
        _handle = handle;
        Id = (uint)id;
        Name = SDL_GetGamepadName(handle) ?? "Controller";
        Kind = KindOf(SDL_GetGamepadType(handle));
        string guid = SdlInput.GuidString(SDL_GetGamepadGUIDForID(id));
        string? serial = SDL_GetGamepadSerial(handle);
        Identity = string.IsNullOrEmpty(serial) ? guid : $"{guid}/{serial}";
    }

    public uint Id { get; }
    public string Name { get; }
    public GamepadKind Kind { get; }
    public string Identity { get; }
    public bool CanRumble => true; // SDL reports failure silently for controllers without motors

    public bool IsDown(PadInput input, float threshold)
    {
        if (_handle is null) return false;
        if (input.IsButton()) return SDL_GetGamepadButton(_handle, (SDL_GamepadButton)(int)input);

        float Axis(SDL_GamepadAxis axis) => SDL_GetGamepadAxis(_handle, axis) / 32767f;
        return input switch
        {
            PadInput.LeftStickUp => Axis(SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTY) < -threshold,
            PadInput.LeftStickDown => Axis(SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTY) > threshold,
            PadInput.LeftStickLeft => Axis(SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTX) < -threshold,
            PadInput.LeftStickRight => Axis(SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFTX) > threshold,
            PadInput.RightStickUp => Axis(SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHTY) < -threshold,
            PadInput.RightStickDown => Axis(SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHTY) > threshold,
            PadInput.RightStickLeft => Axis(SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHTX) < -threshold,
            PadInput.RightStickRight => Axis(SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHTX) > threshold,
            PadInput.LeftTrigger => Axis(SDL_GamepadAxis.SDL_GAMEPAD_AXIS_LEFT_TRIGGER) > threshold,
            PadInput.RightTrigger => Axis(SDL_GamepadAxis.SDL_GAMEPAD_AXIS_RIGHT_TRIGGER) > threshold,
            _ => false,
        };
    }

    public string Describe(PadInput input)
    {
        if (_handle is not null && input is PadInput.South or PadInput.East or PadInput.West or PadInput.North)
        {
            // SDL knows the printed label even for controllers we only classify as generic.
            string? label = SDL_GetGamepadButtonLabel(_handle, (SDL_GamepadButton)(int)input) switch
            {
                SDL_GamepadButtonLabel.SDL_GAMEPAD_BUTTON_LABEL_A => "A",
                SDL_GamepadButtonLabel.SDL_GAMEPAD_BUTTON_LABEL_B => "B",
                SDL_GamepadButtonLabel.SDL_GAMEPAD_BUTTON_LABEL_X => "X",
                SDL_GamepadButtonLabel.SDL_GAMEPAD_BUTTON_LABEL_Y => "Y",
                SDL_GamepadButtonLabel.SDL_GAMEPAD_BUTTON_LABEL_CROSS => "Cross",
                SDL_GamepadButtonLabel.SDL_GAMEPAD_BUTTON_LABEL_CIRCLE => "Circle",
                SDL_GamepadButtonLabel.SDL_GAMEPAD_BUTTON_LABEL_SQUARE => "Square",
                SDL_GamepadButtonLabel.SDL_GAMEPAD_BUTTON_LABEL_TRIANGLE => "Triangle",
                _ => null,
            };
            if (label is not null) return label;
        }
        return PadInputs.Describe(input, Kind);
    }

    public void Rumble(float low, float high, int durationMs)
    {
        if (_handle is null) return;
        SDL_RumbleGamepad(_handle, (ushort)(Math.Clamp(low, 0f, 1f) * 65535), (ushort)(Math.Clamp(high, 0f, 1f) * 65535), (uint)durationMs);
    }

    public void SetPlayer(int player)
    {
        if (_handle is not null) SDL_SetGamepadPlayerIndex(_handle, player);
    }

    public void Close()
    {
        if (_handle is null) return;
        SDL_CloseGamepad(_handle);
        _handle = null;
    }

    private static GamepadKind KindOf(SDL_GamepadType type) => type switch
    {
        SDL_GamepadType.SDL_GAMEPAD_TYPE_XBOX360 or SDL_GamepadType.SDL_GAMEPAD_TYPE_XBOXONE => GamepadKind.Xbox,
        SDL_GamepadType.SDL_GAMEPAD_TYPE_PS3 or SDL_GamepadType.SDL_GAMEPAD_TYPE_PS4 or SDL_GamepadType.SDL_GAMEPAD_TYPE_PS5 => GamepadKind.PlayStation,
        SDL_GamepadType.SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_PRO or SDL_GamepadType.SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_JOYCON_PAIR => GamepadKind.Nintendo,
        SDL_GamepadType.SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_JOYCON_LEFT or SDL_GamepadType.SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_JOYCON_RIGHT => GamepadKind.JoyCon,
        SDL_GamepadType.SDL_GAMEPAD_TYPE_GAMECUBE => GamepadKind.GameCube,
        SDL_GamepadType.SDL_GAMEPAD_TYPE_STEAM => GamepadKind.Steam,
        _ => GamepadKind.Generic,
    };
}

/// <summary>Raw access to a joystick's buttons, axes and hats, used to record a new mapping.</summary>
internal sealed unsafe class SdlRawJoystick : IRawJoystick, IDisposable
{
    private SDL_Joystick* _handle;
    private readonly short[] _rest;

    private SdlRawJoystick(SDL_Joystick* handle, SDL_JoystickID id)
    {
        _handle = handle;
        Name = SDL_GetJoystickName(handle) ?? "Controller";
        Guid = SdlInput.GuidString(SDL_GetJoystickGUIDForID(id));
        ButtonCount = SDL_GetNumJoystickButtons(handle);
        AxisCount = SDL_GetNumJoystickAxes(handle);
        HatCount = SDL_GetNumJoystickHats(handle);

        _rest = new short[Math.Max(0, AxisCount)];
        for (int i = 0; i < AxisCount; i++)
        {
            short initial;
            _rest[i] = SDL_GetJoystickAxisInitialState(handle, i, &initial) ? initial : SDL_GetJoystickAxis(handle, i);
        }
    }

    public string Name { get; }
    public string Guid { get; }
    public int ButtonCount { get; }
    public int AxisCount { get; }
    public int HatCount { get; }

    public static SdlRawJoystick? Open(uint id)
    {
        SDL_Joystick* handle = SDL_OpenJoystick((SDL_JoystickID)id);
        return handle is null ? null : new SdlRawJoystick(handle, (SDL_JoystickID)id);
    }

    public bool Button(int index) => _handle is not null && SDL_GetJoystickButton(_handle, index);

    public short Axis(int index) => _handle is null ? (short)0 : SDL_GetJoystickAxis(_handle, index);

    /// <summary>The axis value when untouched (triggers often rest at -32768).</summary>
    public short AxisRest(int index) => _rest[index];

    public int Hat(int index) => _handle is null ? 0 : SDL_GetJoystickHat(_handle, index);

    public void Dispose()
    {
        if (_handle is null) return;
        SDL_CloseJoystick(_handle);
        _handle = null;
    }
}
