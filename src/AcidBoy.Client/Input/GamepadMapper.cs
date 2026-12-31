using AcidBoy.Core;

namespace AcidBoy.Client.Input;

/// <summary>
/// Turns what controllers hold (<see cref="PadControl"/>s, by device id) into a console's buttons and fast-forward,
/// through <see cref="PadBindings"/>. A button stays down while any input bound to it, on any of the player's
/// controllers, is held.
/// <para>
/// Alone, every controller plays player 1. With two games linked on the device, controllers take players 1 and 2 in the
/// order they are first used.
/// </para>
/// Reports can come from any thread. One lock guards the state; no callback runs under it.
/// </summary>
public sealed class GamepadMapper
{
    private sealed class Pad
    {
        // Kept apart: a D-pad or trigger can report as keys and as axes, and letting go of one isn't letting go of the other.
        public int Keys, Axes;
        public int? Player;
        public int Held => Keys | Axes;
    }

    private readonly Lock _lock = new();
    private readonly Dictionary<long, Pad> _pads = [];
    private EmulatorHost? _host;
    private PadBindings _bindings = PadBindings.Default;
    private bool _shouldersAreButtons;
    private bool _fastForwardHeld;
    private Action<PadControl>? _capture;

    /// <summary>The console that receives the presses, or null. Changing it forgets everything held.</summary>
    public EmulatorHost? Host
    {
        get => Volatile.Read(ref _host);
        set
        {
            lock (_lock)
            {
                ForgetPads();
                _host = value;
            }
        }
    }

    /// <summary>Changing the bindings lets go of everything held.</summary>
    public PadBindings Bindings
    {
        get => Volatile.Read(ref _bindings);
        set
        {
            lock (_lock)
            {
                if (value.Equals(_bindings)) return;
                ForgetPads();
                _bindings = value;
            }
        }
    }

    /// <summary>
    /// The game has L and R: inputs bound to them press them and trigger no hotkey. Otherwise those inputs only do their
    /// hotkey, if any. Held inputs change meaning at once.
    /// </summary>
    public bool ShouldersAreButtons
    {
        get => Volatile.Read(ref _shouldersAreButtons);
        set
        {
            lock (_lock)
            {
                if (value == _shouldersAreButtons) return;
                _shouldersAreButtons = value;
                foreach (var pad in _pads.Values)
                    if ((pad.Held & (_bindings.MaskOf(PadAction.L) | _bindings.MaskOf(PadAction.R))) != 0) Assign(pad);
                Apply();
            }
        }
    }

    /// <summary>An input bound to fast-forward is held on any controller.</summary>
    public bool FastForwardHeld => Volatile.Read(ref _fastForwardHeld);

    /// <summary>
    /// A digital input of controller <paramref name="device"/> went down or up. Returns true if the app has a use for
    /// it, so the system shouldn't see it.
    /// </summary>
    public bool SetKey(long device, PadControl control, bool held)
    {
        int bit = PadControls.Bit(control);
        bool used;
        Action<PadControl>? captured;
        lock (_lock)
        {
            var pad = PadFor(device);
            int before = pad.Held;
            pad.Keys = held ? pad.Keys | bit : pad.Keys & ~bit;
            used = _capture is not null || IsUsed(bit);
            captured = Changed(pad, before, plays: (ButtonInputs() & bit) != 0);
        }
        captured?.Invoke(control);
        return used;
    }

    /// <summary>What <see cref="SetKey"/> would return, for a key that repeats while held: nothing changes.</summary>
    public bool Uses(PadControl control)
    {
        lock (_lock) return _capture is not null || IsUsed(PadControls.Bit(control));
    }

    /// <summary>
    /// Everything controller <paramref name="device"/> reports as a state rather than as presses (sticks, triggers, a hat;
    /// on iOS every input): the inputs held, one bit each. Those from <see cref="SetKey"/> stay as they are.
    /// </summary>
    public void SetAxes(long device, int held)
    {
        Action<PadControl>? captured;
        int pressed;
        lock (_lock)
        {
            var pad = PadFor(device);
            int before = pad.Held;
            pad.Axes = held;
            pressed = pad.Held & ~before;
            captured = Changed(pad, before, plays: true);
        }
        captured?.Invoke((PadControl)System.Numerics.BitOperations.TrailingZeroCount(pressed));
    }

    /// <summary>
    /// Gives the next input pressed to <paramref name="captured"/>, once, instead of to the game (the settings'
    /// "press a button"); inputs already held don't count. Called on the reporting thread. Null stops waiting.
    /// </summary>
    public void CaptureNext(Action<PadControl>? captured)
    {
        lock (_lock) _capture = captured;
    }

    /// <summary>
    /// Forgets which controller plays which player (the link cable was plugged in or out) and lets go of their buttons,
    /// until each controller reports again.
    /// </summary>
    public void ResetPlayers()
    {
        lock (_lock)
        {
            foreach (var pad in _pads.Values) pad.Player = null;
            _host?.ReleaseAll(InputSource.Gamepad);
        }
    }

    /// <summary>The last controller went away: nothing is held any more. Players keep their controllers.</summary>
    public void ReleaseAll()
    {
        lock (_lock)
        {
            foreach (var pad in _pads.Values) pad.Keys = pad.Axes = 0;
            _host?.ReleaseAll(InputSource.Gamepad);
            Volatile.Write(ref _fastForwardHeld, false);
        }
    }

    // ------------------------------------------------------------------ under the lock

    private void ForgetPads()
    {
        _pads.Clear();
        _host?.ReleaseAll(InputSource.Gamepad);
        Volatile.Write(ref _fastForwardHeld, false);
    }

    private Pad PadFor(long device)
    {
        if (!_pads.TryGetValue(device, out var pad)) _pads[device] = pad = new Pad();
        return pad;
    }

    /// <summary>After a report: the capture callback to run, or null once the console has the new buttons.</summary>
    private Action<PadControl>? Changed(Pad pad, int before, bool plays)
    {
        if (_capture is { } capture && (pad.Held & ~before) != 0)
        {
            _capture = null;
            return capture;
        }
        if (plays) Assign(pad);
        Apply();
        return null;
    }

    private void Assign(Pad pad)
    {
        if (_host?.Partner is null) return; // everyone is player 1
        pad.Player ??= _pads.Values.Count(p => p.Player is not null) % EmulatorHost.MaxPlayers;
    }

    /// <summary>The inputs that press a button of the running game.</summary>
    private int ButtonInputs()
    {
        int inputs = 0;
        for (int b = 0; b < ButtonCount; b++) inputs |= _bindings.MaskOf((PadAction)b);
        return inputs;
    }

    private int ButtonCount => _shouldersAreButtons ? Buttons.Count : Buttons.GameBoyCount;

    private int FastForwardInputs()
    {
        int inputs = _bindings.MaskOf(PadAction.FastForward);
        return _shouldersAreButtons ? inputs & ~(_bindings.MaskOf(PadAction.L) | _bindings.MaskOf(PadAction.R)) : inputs;
    }

    /// <summary>Bound now, or bound by default: an input the player unbound does nothing, rather than leave the game (Back).</summary>
    private bool IsUsed(int bit)
    {
        if (((ButtonInputs() | FastForwardInputs()) & bit) != 0) return true;
        for (int action = 0; action < PadBindings.ActionCount; action++)
            if (action != (int)PadAction.L && (PadBindings.Default.MaskOf((PadAction)action) & bit) != 0) return true;
        return false;
    }

    /// <summary>Writes every player's buttons and fast-forward from what is held.</summary>
    private void Apply()
    {
        int fastForward = FastForwardInputs();
        bool held = false;
        foreach (var pad in _pads.Values) held |= (pad.Held & fastForward) != 0;
        Volatile.Write(ref _fastForwardHeld, held);

        if (_host is not { } host) return;
        bool alone = host.Partner is null;
        for (int player = 0; player < EmulatorHost.MaxPlayers; player++)
        {
            int inputs = 0;
            foreach (var pad in _pads.Values)
                if ((alone ? 0 : pad.Player) == player) inputs |= pad.Held;
            for (int b = 0; b < Buttons.Count; b++)
                host.SetButton(player, InputSource.Gamepad, (Button)b, b < ButtonCount && (inputs & _bindings.MaskOf((PadAction)b)) != 0);
        }
    }
}
