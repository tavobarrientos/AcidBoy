using AcidBoy.Client.Input;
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
        int held = 0;
        void Add(PadControl control, bool down) => held |= down ? PadControls.Bit(control) : 0;
        Add(PadControl.DpadLeft, pad.DPad.Left.IsPressed);
        Add(PadControl.DpadRight, pad.DPad.Right.IsPressed);
        Add(PadControl.DpadUp, pad.DPad.Up.IsPressed);
        Add(PadControl.DpadDown, pad.DPad.Down.IsPressed);
        Add(PadControl.LeftStickLeft, x < -threshold);
        Add(PadControl.LeftStickRight, x > threshold);
        Add(PadControl.LeftStickUp, y > threshold);
        Add(PadControl.LeftStickDown, y < -threshold);
        // By position: GameController names the face buttons as on an Xbox controller.
        Add(PadControl.South, pad.ButtonA.IsPressed);
        Add(PadControl.East, pad.ButtonB.IsPressed);
        Add(PadControl.West, pad.ButtonX.IsPressed);
        Add(PadControl.North, pad.ButtonY.IsPressed);
        Add(PadControl.Start, pad.ButtonMenu.IsPressed);
        Add(PadControl.Select, pad.ButtonOptions?.IsPressed ?? false);
        Add(PadControl.LeftShoulder, pad.LeftShoulder.IsPressed);
        Add(PadControl.RightShoulder, pad.RightShoulder.IsPressed);
        Add(PadControl.LeftTrigger, pad.LeftTrigger.Value > threshold);
        Add(PadControl.RightTrigger, pad.RightTrigger.Value > threshold);
        Add(PadControl.LeftStick, pad.LeftThumbstickButton?.IsPressed ?? false);
        Add(PadControl.RightStick, pad.RightThumbstickButton?.IsPressed ?? false);
        Gamepads.SetAxes(device, held);

        bool menu = pad.ButtonHome?.IsPressed ?? false;
        lock (s_menuDown)
        {
            if (menu && s_menuDown.Add(device)) Gamepads.Menu();
            else if (!menu) s_menuDown.Remove(device);
        }
    }
}
