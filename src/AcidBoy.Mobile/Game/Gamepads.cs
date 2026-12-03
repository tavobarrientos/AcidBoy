using AcidBoy.Client;
using AcidBoy.Core;
using Button = AcidBoy.Core.Button;

namespace AcidBoy.Mobile.Game;

/// <summary>
/// Where the platform controller code (Android key events, iOS GameController) sends button presses.
/// Buttons map by position, with the desktop's defaults: east = A, south and west = B, Start, and Select/Back.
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
            FastForwardHeld = false;
            ResetPlayers();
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

    /// <summary>A controller's fast-forward button (right shoulder or trigger, as on the desktop) is held.</summary>
    public static bool FastForwardHeld { get; private set; }

    public static void SetFastForward(bool held) => FastForwardHeld = held;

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
        if (count == 0) s_host?.ReleaseAll(InputSource.Gamepad);
        MainThread.BeginInvokeOnMainThread(() => ConnectionChanged?.Invoke());
    }
}
