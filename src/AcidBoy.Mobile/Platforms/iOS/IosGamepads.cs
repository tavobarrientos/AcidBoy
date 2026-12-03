using AcidBoy.Core;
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
        var pads = GCController.Controllers.Select(c => c.ExtendedGamepad).OfType<GCExtendedGamepad>().ToList();
        foreach (var pad in pads)
            pad.ValueChangedHandler = (gamepad, _) => Read(gamepad);
        Gamepads.SetConnectedCount(pads.Count);
    }

    private static bool s_menuWasDown;

    private static void Read(GCExtendedGamepad pad)
    {
        float threshold = Gamepads.StickThreshold;
        float x = pad.LeftThumbstick.XAxis.Value, y = pad.LeftThumbstick.YAxis.Value;
        Gamepads.Set(Button.Left, pad.DPad.Left.IsPressed || x < -threshold);
        Gamepads.Set(Button.Right, pad.DPad.Right.IsPressed || x > threshold);
        Gamepads.Set(Button.Up, pad.DPad.Up.IsPressed || y > threshold);
        Gamepads.Set(Button.Down, pad.DPad.Down.IsPressed || y < -threshold);
        // By position, like the desktop: east = A, south and west = B.
        Gamepads.Set(Button.A, pad.ButtonB.IsPressed);
        Gamepads.Set(Button.B, pad.ButtonA.IsPressed || pad.ButtonX.IsPressed);
        Gamepads.Set(Button.Start, pad.ButtonMenu.IsPressed);
        Gamepads.Set(Button.Select, pad.ButtonOptions?.IsPressed ?? false);

        // Fast-forward, as on the desktop: right shoulder or right trigger.
        Gamepads.SetFastForward(pad.RightShoulder.IsPressed || pad.RightTrigger.Value > threshold);

        bool menu = pad.ButtonHome?.IsPressed ?? false;
        if (menu && !s_menuWasDown) Gamepads.Menu();
        s_menuWasDown = menu;
    }
}
