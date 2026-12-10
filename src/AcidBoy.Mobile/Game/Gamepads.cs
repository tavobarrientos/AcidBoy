using AcidBoy.Client;
using Button = AcidBoy.Core.Button;

namespace AcidBoy.Mobile.Game;

/// <summary>
/// Where the platform controller code (Android key events, iOS GameController) sends button presses.
/// Buttons map by position, with the desktop's defaults: east = A, south and west = B, Start, and Select/Back. The
/// shoulders are L and R in games that have them (see <see cref="ShouldersAreButtons"/>).
/// <para>
/// Each controller is told apart by a device id. Alone, every controller plays player 1. With two games linked on
/// the phone, controllers take players 1 and 2 in the order they are first used.
/// </para>
/// </summary>
public static class Gamepads
{
    private static EmulatorHost? s_host;
    private static int s_connected;
    private static readonly Lock s_playersLock = new();
    private static readonly Dictionary<long, int> s_players = [];

    /// <summary>The console that receives the presses (the game being played), or null.</summary>
    public static EmulatorHost? Host
    {
        get => s_host;
        set
        {
            s_host?.ReleaseAll(InputSource.Gamepad);
            s_host = value;
            lock (s_shouldersLock) s_shoulders.Clear();
            FastForwardHeld = false;
            ResetPlayers();
        }
    }

    /// <summary>
    /// The game has L and R (a Game Boy Advance game): the shoulder buttons press them, and only the right trigger
    /// fast-forwards. Otherwise the left shoulder does nothing and the right shoulder fast-forwards, as it always has.
    /// <see cref="Pages.PlayPage"/> sets it from the running console (<see cref="AcidBoy.Core.Buttons.HasShoulders"/>).
    /// </summary>
    public static bool ShouldersAreButtons
    {
        get => s_shouldersAreButtons;
        set
        {
            lock (s_shouldersLock)
            {
                if (value == s_shouldersAreButtons) return;
                s_shouldersAreButtons = value;
                // Held shoulders change meaning at once: L/R let go (or go down), and fast-forward follows.
                foreach (var (device, state) in s_shoulders) ApplyShoulders(device, state);
                UpdateFastForward();
            }
        }
    }

    /// <summary>The menu/home button: pause or resume.</summary>
    public static event Action? MenuPressed;

    /// <summary>A controller was connected or disconnected.</summary>
    public static event Action? ConnectionChanged;

    public static bool AnyConnected => Volatile.Read(ref s_connected) > 0;

    /// <summary>How many controllers are connected.</summary>
    public static int ConnectedCount => Volatile.Read(ref s_connected);

    /// <summary>How far a stick or trigger must move to count as pressed, 0 to 1 (from <see cref="MobileSettings.StickThreshold"/>).</summary>
    public static float StickThreshold { get; set; } = 0.5f;

    /// <summary>
    /// A controller's fast-forward button is held: the right trigger, or the right shoulder while it isn't R (as on the
    /// desktop).
    /// </summary>
    public static bool FastForwardHeld { get; private set; }

    private static readonly Lock s_shouldersLock = new();
    private static readonly Dictionary<long, Shoulders> s_shoulders = [];
    private static bool s_shouldersAreButtons;

    /// <summary>What a controller's shoulders and right trigger are doing; their meaning depends on <see cref="ShouldersAreButtons"/>.</summary>
    private readonly record struct Shoulders(bool Left, bool Right, bool RightTrigger);

    /// <summary>Controller <paramref name="device"/>'s left shoulder (L1, LB): L in games that have it, else nothing.</summary>
    public static void SetLeftShoulder(long device, bool held) => UpdateShoulders(device, s => s with { Left = held });

    /// <summary>Controller <paramref name="device"/>'s right shoulder (R1, RB): R in games that have it, else fast-forward.</summary>
    public static void SetRightShoulder(long device, bool held) => UpdateShoulders(device, s => s with { Right = held });

    /// <summary>Controller <paramref name="device"/>'s right trigger (R2, RT): always fast-forward.</summary>
    public static void SetRightTrigger(long device, bool held) => UpdateShoulders(device, s => s with { RightTrigger = held });

    private static void UpdateShoulders(long device, Func<Shoulders, Shoulders> change)
    {
        lock (s_shouldersLock)
        {
            var before = s_shoulders.GetValueOrDefault(device);
            var after = change(before);
            if (after == before) return;
            s_shoulders[device] = after;
            if (s_shouldersAreButtons && (after.Left != before.Left || after.Right != before.Right)) ApplyShoulders(device, after);
            UpdateFastForward();
        }
    }

    /// <summary>Presses or releases L and R for a controller's shoulders. Call under <see cref="s_shouldersLock"/>.</summary>
    private static void ApplyShoulders(long device, Shoulders state)
    {
        Set(device, Button.L, s_shouldersAreButtons && state.Left);
        Set(device, Button.R, s_shouldersAreButtons && state.Right);
    }

    /// <summary>Call under <see cref="s_shouldersLock"/>.</summary>
    private static void UpdateFastForward() =>
        FastForwardHeld = s_shoulders.Values.Any(s => s.RightTrigger || (s.Right && !s_shouldersAreButtons));

    /// <summary>A press from the only (or an unknown) controller.</summary>
    public static void Set(Button button, bool pressed) => Set(0, button, pressed);

    /// <summary>A press from controller <paramref name="device"/>, for the player it is assigned to.</summary>
    public static void Set(long device, Button button, bool pressed)
    {
        if (s_host is not { } host) return;
        host.SetButton(PlayerFor(host, device), InputSource.Gamepad, button, pressed);
    }

    /// <summary>
    /// Forgets which controller plays which player (the link cable was plugged in or out) and releases their buttons.
    /// </summary>
    public static void ResetPlayers()
    {
        lock (s_playersLock) s_players.Clear();
        s_host?.ReleaseAll(InputSource.Gamepad);
    }

    private static int PlayerFor(EmulatorHost host, long device)
    {
        if (host.Partner is null) return 0;
        lock (s_playersLock)
        {
            if (!s_players.TryGetValue(device, out int player))
                s_players[device] = player = s_players.Count % EmulatorHost.MaxPlayers;
            return player;
        }
    }

    public static void Menu() => MainThread.BeginInvokeOnMainThread(() => MenuPressed?.Invoke());

    public static void SetConnectedCount(int count)
    {
        if (Interlocked.Exchange(ref s_connected, count) == count) return;
        if (count == 0)
        {
            s_host?.ReleaseAll(InputSource.Gamepad);
            lock (s_shouldersLock)
            {
                s_shoulders.Clear();
                UpdateFastForward();
            }
        }
        MainThread.BeginInvokeOnMainThread(() => ConnectionChanged?.Invoke());
    }
}
