using Raylib_cs;

namespace AcidBoy.Desktop.Input;

/// <summary>A connected controller and the player it drives.</summary>
internal sealed class ConnectedPad(IGamepad pad, int player)
{
    private ulong _down, _previous;

    public IGamepad Pad { get; } = pad;

    /// <summary>Player index 0-3.</summary>
    public int Player { get; internal set; } = player;

    public bool IsDown(PadInput input) => (_down & Bit(input)) != 0;
    public bool Pressed(PadInput input) => (_down & ~_previous & Bit(input)) != 0;
    public bool AnyDown => _down != 0;

    /// <summary>The first control pressed this frame, if any.</summary>
    public PadInput? FirstPressed()
    {
        ulong pressed = _down & ~_previous;
        if (pressed == 0) return null;
        return (PadInput)System.Numerics.BitOperations.TrailingZeroCount(pressed);
    }

    internal void Sample(float threshold)
    {
        _previous = _down;
        ulong down = 0;
        foreach (var input in PadInputs.All)
            if (Pad.IsDown(input, threshold)) down |= Bit(input);
        _down = down;
    }

    private static ulong Bit(PadInput input) => 1UL << (int)input;
}

/// <summary>
/// Combines the keyboard and every connected controller into per-player actions. Controllers are
/// assigned to players automatically (remembering each controller's last player) and can be
/// reassigned in the Controllers screen. The keyboard always drives player 1.
/// </summary>
internal sealed class InputManager : IDisposable
{
    public const int MaxPlayers = 4;

    private readonly Settings _settings;
    private readonly IInputBackend _backend;
    private readonly List<ConnectedPad> _pads = [];
    private readonly bool[] _rumbling = new bool[MaxPlayers];

    public InputManager(Settings settings, IInputBackend backend)
    {
        _settings = settings;
        _backend = backend;
        _backend.LoadMappings(ControllerMapping.FilePath);
    }

    /// <summary>Uses SDL3 when it loads, otherwise Raylib's basic gamepad support.</summary>
    public static InputManager Create(Settings settings) =>
        new(settings, (IInputBackend?)SdlInput.TryCreate() ?? new RaylibInput());

    public IInputBackend Backend => _backend;
    public IReadOnlyList<ConnectedPad> Pads => _pads;

    /// <summary>Changes whenever a controller is connected, removed or reassigned.</summary>
    public int Version { get; private set; }

    /// <summary>Connection messages ("DualSense connected: player 2").</summary>
    public event Action<string>? Message;

    /// <summary>The controller that pressed something most recently (for button names in menus).</summary>
    public ConnectedPad? LastUsed { get; private set; }

    private float Threshold => _settings.StickThreshold / 100f;

    public void Update()
    {
        _backend.Update();
        Synchronize();
        foreach (var pad in _pads)
        {
            pad.Sample(Threshold);
            if (pad.FirstPressed() is not null) LastUsed = pad;
        }
    }

    private void Synchronize()
    {
        var current = _backend.Gamepads;
        for (int i = _pads.Count - 1; i >= 0; i--)
        {
            if (current.Contains(_pads[i].Pad)) continue;
            var gone = _pads[i];
            _pads.RemoveAt(i);
            if (LastUsed == gone) LastUsed = null;
            Version++;
            Message?.Invoke($"{gone.Pad.Name} disconnected");
        }

        foreach (var pad in current)
        {
            if (_pads.Any(p => p.Pad == pad)) continue;
            var connected = new ConnectedPad(pad, ChoosePlayer(pad));
            _pads.Add(connected);
            pad.SetPlayer(connected.Player);
            Version++;
            Message?.Invoke($"{pad.Name} connected: player {connected.Player + 1}");
        }
    }

    /// <summary>The remembered player if no other controller has it, otherwise the first free one.</summary>
    private int ChoosePlayer(IGamepad pad)
    {
        bool Taken(int player) => _pads.Any(p => p.Player == player);
        if (_settings.ControllerPlayers.TryGetValue(pad.Identity, out int remembered)
            && remembered is >= 0 and < MaxPlayers && !Taken(remembered))
            return remembered;
        for (int player = 0; player < MaxPlayers; player++)
            if (!Taken(player)) return player;
        return 0;
    }

    /// <summary>Assigns a controller to a player, swapping with the controller that had that player.</summary>
    public void Assign(ConnectedPad pad, int player)
    {
        player = (player % MaxPlayers + MaxPlayers) % MaxPlayers;
        if (pad.Player == player) return;
        foreach (var other in _pads.Where(p => p != pad && p.Player == player))
        {
            other.Player = pad.Player;
            other.Pad.SetPlayer(other.Player);
            _settings.ControllerPlayers[other.Pad.Identity] = other.Player;
        }
        pad.Player = player;
        pad.Pad.SetPlayer(player);
        _settings.ControllerPlayers[pad.Pad.Identity] = player;
        Version++;
    }

    // ------------------------------------------------------------------ actions

    /// <summary>True while any key or controller button bound to the action is held by the player.</summary>
    public bool ActionDown(InputAction action, int player = 0) => ActionDown(action, player, includeKeyboard: player == 0);

    /// <summary>
    /// True while the running game has the L and R buttons (Game Boy Advance games). Their keys and controls then
    /// drive only L and R, not the hotkeys they share (by default the right shoulder also fast-forwards).
    /// </summary>
    public bool ShouldersAreButtons { get; set; }

    /// <summary>Like <see cref="ActionDown(InputAction, int)"/>, choosing whether the keyboard counts.</summary>
    public bool ActionDown(InputAction action, int player, bool includeKeyboard)
    {
        if (includeKeyboard)
            foreach (var key in _settings.KeysFor(action))
                if (Raylib.IsKeyDown(key) && !TakenByShoulders(action, key)) return true;

        var inputs = _settings.PadInputsFor(action);
        if (inputs.Length == 0) return false;
        foreach (var pad in _pads)
        {
            if (pad.Player != player) continue;
            foreach (var input in inputs)
                if (pad.IsDown(input) && !TakenByShoulders(action, input)) return true;
        }
        return false;
    }

    /// <summary>True on the frame a key or controller button bound to the action is pressed.</summary>
    public bool ActionPressed(InputAction action, int player = 0)
    {
        if (player == 0)
            foreach (var key in _settings.KeysFor(action))
                if (Raylib.IsKeyPressed(key) && !TakenByShoulders(action, key)) return true;

        var inputs = _settings.PadInputsFor(action);
        foreach (var pad in _pads)
        {
            if (pad.Player != player) continue;
            foreach (var input in inputs)
                if (pad.Pressed(input) && !TakenByShoulders(action, input)) return true;
        }
        return false;
    }

    /// <summary>True when a hotkey's key is also L's or R's while the game uses them (see <see cref="ShouldersAreButtons"/>).</summary>
    private bool TakenByShoulders(InputAction action, KeyboardKey key) =>
        ShouldersAreButtons && !action.IsGameButton()
        && (_settings.KeysFor(InputAction.L).Contains(key) || _settings.KeysFor(InputAction.R).Contains(key));

    private bool TakenByShoulders(InputAction action, PadInput input) =>
        ShouldersAreButtons && !action.IsGameButton()
        && (_settings.PadInputsFor(InputAction.L).Contains(input) || _settings.PadInputsFor(InputAction.R).Contains(input));

    /// <summary>True if any player is using a controller (players 2-4 only matter in SGB games).</summary>
    public bool HasPlayer(int player) => player == 0 || _pads.Any(p => p.Player == player);

    /// <summary>Guide/Home, or Select+Start together, on any controller.</summary>
    public bool MenuRequested() => _pads.Any(p =>
        p.Pressed(PadInput.Guide)
        || (p.IsDown(PadInput.Back) && p.IsDown(PadInput.Start) && (p.Pressed(PadInput.Back) || p.Pressed(PadInput.Start))));

    public bool AnyDown(PadInput input) => _pads.Any(p => p.IsDown(input));
    public bool AnyPressed(PadInput input) => _pads.Any(p => p.Pressed(input));

    /// <summary>Menu confirm: the bottom button, or the right one (A) on Nintendo controllers.</summary>
    public bool ConfirmPressed() => _pads.Any(p => p.Pressed(PadInputs.ConfirmButton(p.Pad.Kind)));
    public bool CancelPressed() => _pads.Any(p => p.Pressed(PadInputs.CancelButton(p.Pad.Kind)));

    /// <summary>The first control pressed on any controller this frame (for rebinding).</summary>
    public PadInput? FirstPressed()
    {
        foreach (var pad in _pads)
            if (pad.FirstPressed() is { } input) return input;
        return null;
    }

    /// <summary>Names a control for the controller in use (or generically when none is connected).</summary>
    public string Describe(PadInput input) =>
        (LastUsed ?? _pads.FirstOrDefault())?.Pad.Describe(input) ?? PadInputs.Describe(input, GamepadKind.Generic);

    // ------------------------------------------------------------------ rumble

    /// <summary>Drives the rumble motor of the player's controllers (MBC5 rumble cartridges).</summary>
    public void SetRumble(int player, bool active)
    {
        active &= _settings.Rumble;
        if (!active && !_rumbling[player]) return;
        foreach (var pad in _pads)
        {
            if (pad.Player != player) continue;
            // Re-armed every frame while on, so it stops by itself if the emulator stalls.
            if (active) pad.Pad.Rumble(0.6f, 0.6f, 120);
            else pad.Pad.Rumble(0, 0, 0);
        }
        _rumbling[player] = active;
    }

    public void StopRumble()
    {
        for (int player = 0; player < MaxPlayers; player++) SetRumble(player, false);
    }

    public void Dispose()
    {
        StopRumble();
        _backend.Dispose();
    }
}
