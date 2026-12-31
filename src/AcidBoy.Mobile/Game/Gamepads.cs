using AcidBoy.Client;
using AcidBoy.Client.Input;

namespace AcidBoy.Mobile.Game;

/// <summary>
/// Where the platform controller code (Android key and motion events, iOS GameController) reports what is held, by
/// position. <see cref="GamepadMapper"/> turns it into the game's buttons and fast-forward with the player's bindings
/// (<see cref="MobileSettings.PadBindings"/>); the menu/home button is fixed.
/// </summary>
public static class Gamepads
{
    private static readonly GamepadMapper s_mapper = new();
    private static int s_connected;

    /// <summary>The console that receives the presses (the game being played), or null.</summary>
    public static EmulatorHost? Host
    {
        get => s_mapper.Host;
        set => s_mapper.Host = value;
    }

    public static PadBindings Bindings
    {
        get => s_mapper.Bindings;
        set => s_mapper.Bindings = value;
    }

    /// <summary>
    /// The game has L and R (a Game Boy Advance game): inputs bound to them press them and don't fast-forward.
    /// <see cref="Pages.PlayPage"/> sets it from the running console (<see cref="AcidBoy.Core.Buttons.HasShoulders"/>).
    /// </summary>
    public static bool ShouldersAreButtons
    {
        get => s_mapper.ShouldersAreButtons;
        set => s_mapper.ShouldersAreButtons = value;
    }

    /// <summary>The menu/home button: pause or resume.</summary>
    public static event Action? MenuPressed;

    /// <summary>A controller was connected or disconnected.</summary>
    public static event Action? ConnectionChanged;

    /// <summary>How many controllers are connected.</summary>
    public static int ConnectedCount => Volatile.Read(ref s_connected);

    public static bool AnyConnected => ConnectedCount > 0;

    /// <summary>How far a stick or trigger must move to count as pressed, 0 to 1 (from <see cref="MobileSettings.StickThreshold"/>).</summary>
    public static float StickThreshold { get; set; } = 0.5f;

    /// <summary>A controller input bound to fast-forward is held.</summary>
    public static bool FastForwardHeld => s_mapper.FastForwardHeld;

    /// <summary>A press or release of one input; false leaves it to the system (see <see cref="GamepadMapper.SetKey"/>).</summary>
    public static bool SetKey(long device, PadControl control, bool held) => s_mapper.SetKey(device, control, held);

    /// <summary>Whether the app has a use for an input, for the repeats of a held key.</summary>
    public static bool Uses(PadControl control) => s_mapper.Uses(control);

    /// <summary>The inputs a controller reports as a state, all at once (see <see cref="GamepadMapper.SetAxes"/>).</summary>
    public static void SetAxes(long device, int held) => s_mapper.SetAxes(device, held);

    /// <summary>
    /// Gives the next input pressed to <paramref name="captured"/>, on the main thread, instead of to the game; null
    /// stops waiting.
    /// </summary>
    public static void CaptureNext(Action<PadControl>? captured) => s_mapper.CaptureNext(captured is null
        ? null
        : control => MainThread.BeginInvokeOnMainThread(() => captured(control)));

    /// <summary>
    /// Forgets which controller plays which player (the link cable was plugged in or out) and releases their buttons.
    /// </summary>
    public static void ResetPlayers() => s_mapper.ResetPlayers();

    public static void Menu() => MainThread.BeginInvokeOnMainThread(() => MenuPressed?.Invoke());

    public static void SetConnectedCount(int count)
    {
        if (Interlocked.Exchange(ref s_connected, count) == count) return;
        if (count == 0) s_mapper.ReleaseAll();
        MainThread.BeginInvokeOnMainThread(() => ConnectionChanged?.Invoke());
    }
}
