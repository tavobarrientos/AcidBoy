using AcidBoy.Client;
using AcidBoy.Core;
using Button = AcidBoy.Core.Button;

namespace AcidBoy.Mobile.Game;

/// <summary>
/// Where the platform controller code (Android key events, iOS GameController) sends button presses.
/// Buttons map by position, with the desktop's defaults: east = A, south and west = B, Start, and Select/Back.
/// </summary>
public static class Gamepads
{
    private static EmulatorHost? s_host;
    private static int s_connected;

    /// <summary>The console that receives the presses (the game being played), or null.</summary>
    public static EmulatorHost? Host
    {
        get => s_host;
        set
        {
            s_host?.ReleaseAll(InputSource.Gamepad);
            s_host = value;
            FastForwardHeld = false;
        }
    }

    /// <summary>The menu/home button: pause or resume.</summary>
    public static event Action? MenuPressed;

    /// <summary>A controller was connected or disconnected.</summary>
    public static event Action? ConnectionChanged;

    public static bool AnyConnected => Volatile.Read(ref s_connected) > 0;

    /// <summary>How far a stick or trigger must move to count as pressed, 0 to 1 (from <see cref="MobileSettings.StickThreshold"/>).</summary>
    public static float StickThreshold { get; set; } = 0.5f;

    /// <summary>A controller's fast-forward button (right shoulder or trigger, as on the desktop) is held.</summary>
    public static bool FastForwardHeld { get; private set; }

    public static void SetFastForward(bool held) => FastForwardHeld = held;

    public static void Set(Button button, bool pressed) => s_host?.SetButton(InputSource.Gamepad, button, pressed);

    public static void Menu() => MainThread.BeginInvokeOnMainThread(() => MenuPressed?.Invoke());

    public static void SetConnectedCount(int count)
    {
        if (Interlocked.Exchange(ref s_connected, count) == count) return;
        if (count == 0) s_host?.ReleaseAll(InputSource.Gamepad);
        MainThread.BeginInvokeOnMainThread(() => ConnectionChanged?.Invoke());
    }
}
