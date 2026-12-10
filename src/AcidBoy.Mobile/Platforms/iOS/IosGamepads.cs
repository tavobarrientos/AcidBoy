using Button = AcidBoy.Core.Button;
using AcidBoy.Mobile.Game;
using Foundation;
using GameController;

namespace AcidBoy.Mobile.Apple;

/// <summary>Reads MFi, Xbox, PlayStation and Switch controllers through the GameController framework.</summary>
public static class IosGamepads
{
    private static bool s_started;

    public static void Start()
    {
        if (s_started) return;
        s_started = true;
        GCController.Notifications.ObserveDidConnect((_, _) => Refresh());
        GCController.Notifications.ObserveDidDisconnect((_, _) => Refresh());
        Refresh();
    }

    private static void Refresh()
    {
        int count = 0;
        foreach (var controller in GCController.Controllers)
        {
            if (controller.ExtendedGamepad is not { } pad) continue;
            long device = ((IntPtr)controller.Handle).ToInt64(); // tells the controllers apart for two linked players
            pad.ValueChangedHandler = (gamepad, _) => Read(device, gamepad);
            count++;
        }
        Gamepads.SetConnectedCount(count);
    }

    private static readonly HashSet<long> s_menuDown = [];

    private static void Read(long device, GCExtendedGamepad pad)
    {
        float threshold = Gamepads.StickThreshold;
        float x = pad.LeftThumbstick.XAxis.Value, y = pad.LeftThumbstick.YAxis.Value;
        Gamepads.Set(device, Button.Left, pad.DPad.Left.IsPressed || x < -threshold);
        Gamepads.Set(device, Button.Right, pad.DPad.Right.IsPressed || x > threshold);
        Gamepads.Set(device, Button.Up, pad.DPad.Up.IsPressed || y > threshold);
        Gamepads.Set(device, Button.Down, pad.DPad.Down.IsPressed || y < -threshold);
        // By position, like the desktop: east = A, south and west = B.
        Gamepads.Set(device, Button.A, pad.ButtonB.IsPressed);
        Gamepads.Set(device, Button.B, pad.ButtonA.IsPressed || pad.ButtonX.IsPressed);
        Gamepads.Set(device, Button.Start, pad.ButtonMenu.IsPressed);
        Gamepads.Set(device, Button.Select, pad.ButtonOptions?.IsPressed ?? false);

        // The shoulders are L and R in games that have them, otherwise the right one fast-forwards, as on the desktop;
        // the right trigger always fast-forwards (see Gamepads.ShouldersAreButtons).
        Gamepads.SetLeftShoulder(device, pad.LeftShoulder.IsPressed);
        Gamepads.SetRightShoulder(device, pad.RightShoulder.IsPressed);
        Gamepads.SetRightTrigger(device, pad.RightTrigger.Value > threshold);

        bool menu = pad.ButtonHome?.IsPressed ?? false;
        lock (s_menuDown)
        {
            if (menu && s_menuDown.Add(device)) Gamepads.Menu();
            else if (!menu) s_menuDown.Remove(device);
        }
    }
}
