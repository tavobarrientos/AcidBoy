using AcidBoy.Client.Input;
using AcidBoy.Mobile.Game;
using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using DeviceInputManager = Android.Hardware.Input.InputManager;

namespace AcidBoy.Mobile;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout
        | ConfigChanges.SmallestScreenSize | ConfigChanges.Density | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation)]
public class MainActivity : MauiAppCompatActivity
{
    private DeviceListener? _listener;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        if (GetSystemService(InputService) is DeviceInputManager input)
        {
            _listener = new DeviceListener();
            input.RegisterInputDeviceListener(_listener, null);
        }
        DeviceListener.Count();
    }

    protected override void OnDestroy()
    {
        if (_listener is not null && GetSystemService(InputService) is DeviceInputManager input)
            input.UnregisterInputDeviceListener(_listener);
        base.OnDestroy();
    }

    private static bool FromGamepad(InputSourceType source) =>
        (source & InputSourceType.Gamepad) == InputSourceType.Gamepad
        || (source & InputSourceType.Joystick) == InputSourceType.Joystick;

    /// <summary>Keys by position: Android names the face buttons as on an Xbox controller. A controller's Back is its Select.</summary>
    private static PadControl? Map(Keycode key) => key switch
    {
        Keycode.DpadUp => PadControl.DpadUp,
        Keycode.DpadDown => PadControl.DpadDown,
        Keycode.DpadLeft => PadControl.DpadLeft,
        Keycode.DpadRight => PadControl.DpadRight,
        Keycode.ButtonA => PadControl.South,
        Keycode.ButtonB => PadControl.East,
        Keycode.ButtonX => PadControl.West,
        Keycode.ButtonY => PadControl.North,
        Keycode.ButtonStart => PadControl.Start,
        Keycode.ButtonSelect or Keycode.Back => PadControl.Select,
        Keycode.ButtonL1 => PadControl.LeftShoulder,
        Keycode.ButtonR1 => PadControl.RightShoulder,
        Keycode.ButtonL2 => PadControl.LeftTrigger,
        Keycode.ButtonR2 => PadControl.RightTrigger,
        Keycode.ButtonThumbl => PadControl.LeftStick,
        Keycode.ButtonThumbr => PadControl.RightStick,
        _ => null,
    };

    public override bool DispatchKeyEvent(KeyEvent? e)
    {
        if (e is not null && FromGamepad(e.Source))
        {
            bool down = e.Action == KeyEventActions.Down;
            if (e.KeyCode == Keycode.ButtonMode)
            {
                if (down && e.RepeatCount == 0) Gamepads.Menu();
                return true;
            }
            // Inputs the app has no use for are left to the system. A held key's repeats press nothing.
            if (Map(e.KeyCode) is { } control
                && (down && e.RepeatCount > 0 ? Gamepads.Uses(control) : Gamepads.SetKey(e.DeviceId, control, down)))
                return true;
        }
        return base.DispatchKeyEvent(e);
    }

    public override bool DispatchGenericMotionEvent(MotionEvent? e)
    {
        if (e is not null && (e.Source & InputSourceType.Joystick) == InputSourceType.Joystick && e.Action == MotionEventActions.Move)
        {
            // The hat (a d-pad reported as axes) is digital; the stick and triggers use the sensitivity setting.
            float hatX = e.GetAxisValue(Axis.HatX), hatY = e.GetAxisValue(Axis.HatY);
            float x = e.GetAxisValue(Axis.X), y = e.GetAxisValue(Axis.Y);
            float t = Gamepads.StickThreshold;
            int held = 0;
            void Add(PadControl control, bool down) => held |= down ? PadControls.Bit(control) : 0;
            Add(PadControl.DpadLeft, hatX < -0.5f);
            Add(PadControl.DpadRight, hatX > 0.5f);
            Add(PadControl.DpadUp, hatY < -0.5f);
            Add(PadControl.DpadDown, hatY > 0.5f);
            Add(PadControl.LeftStickLeft, x < -t);
            Add(PadControl.LeftStickRight, x > t);
            Add(PadControl.LeftStickUp, y < -t);
            Add(PadControl.LeftStickDown, y > t);
            Add(PadControl.LeftTrigger, Math.Max(e.GetAxisValue(Axis.Ltrigger), e.GetAxisValue(Axis.Brake)) > t);
            Add(PadControl.RightTrigger, Math.Max(e.GetAxisValue(Axis.Rtrigger), e.GetAxisValue(Axis.Gas)) > t);
            Gamepads.SetAxes(e.DeviceId, held);
            return true;
        }
        return base.DispatchGenericMotionEvent(e);
    }

    /// <summary>Counts connected controllers, so the touch controls can step aside.</summary>
    private sealed class DeviceListener : Java.Lang.Object, DeviceInputManager.IInputDeviceListener
    {
        public void OnInputDeviceAdded(int deviceId) => Count();
        public void OnInputDeviceChanged(int deviceId) => Count();
        public void OnInputDeviceRemoved(int deviceId) => Count();

        public static void Count()
        {
            int count = 0;
            foreach (int id in InputDevice.GetDeviceIds() ?? [])
                if (InputDevice.GetDevice(id) is { IsVirtual: false } device && FromGamepad(device.Sources))
                    count++;
            Gamepads.SetConnectedCount(count);
        }
    }
}
