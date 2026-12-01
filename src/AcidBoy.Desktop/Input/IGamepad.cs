namespace AcidBoy.Desktop.Input;

/// <summary>One connected controller, already translated to the standard gamepad layout.</summary>
internal interface IGamepad
{
    /// <summary>Backend-specific instance id, unique while the controller stays connected.</summary>
    uint Id { get; }

    string Name { get; }

    GamepadKind Kind { get; }

    /// <summary>
    /// Stable id used to remember the player a controller belongs to across sessions: the
    /// controller model's GUID plus its serial number when the driver reports one.
    /// </summary>
    string Identity { get; }

    bool CanRumble { get; }

    /// <summary>True while a button is held, or a stick/trigger is pushed past <paramref name="threshold"/> (0..1).</summary>
    bool IsDown(PadInput input, float threshold);

    /// <summary>The name printed on a control of this controller.</summary>
    string Describe(PadInput input);

    /// <summary>Vibrates for <paramref name="durationMs"/>; intensities 0..1, zero stops.</summary>
    void Rumble(float low, float high, int durationMs);

    /// <summary>Shows the player number on the controller's LEDs (Switch, PS5); -1 clears it.</summary>
    void SetPlayer(int player);
}

/// <summary>A source of gamepads (SDL3, or Raylib as a fallback).</summary>
internal interface IInputBackend : IDisposable
{
    string Name { get; }

    /// <summary>Currently connected gamepads, refreshed by <see cref="Update"/>.</summary>
    IReadOnlyList<IGamepad> Gamepads { get; }

    /// <summary>Processes hot-plug events and refreshes controller state. Call once per frame.</summary>
    void Update();

    /// <summary>Adds controller mappings (SDL_GameControllerDB format) from a file, if it exists.</summary>
    void LoadMappings(string path);
}
