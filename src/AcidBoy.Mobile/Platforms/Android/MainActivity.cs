using AcidBoy.Mobile.Game;
using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Button = AcidBoy.Core.Button;
using DeviceInputManager = Android.Hardware.Input.InputManager;

namespace AcidBoy.Mobile;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout
        | ConfigChanges.SmallestScreenSize | ConfigChanges.Density | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Navigation)]
public class MainActivity : MauiAppCompatActivity
{
    private DeviceListener? _listener;
    private bool _shoulderHeld, _triggerHeld; // fast-forward, as on the desktop: right shoulder or right trigger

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

    /// <summary>Buttons by position, like the desktop: east (B on Android) = A, south (A) and west (X) = B.</summary>
    private static Button? Map(Keycode key) => key switch
    {
        Keycode.DpadUp => Button.Up,
        Keycode.DpadDown => Button.Down,
        Keycode.DpadLeft => Button.Left,
        Keycode.DpadRight => Button.Right,
        Keycode.ButtonB => Button.A,
        Keycode.ButtonA or Keycode.ButtonX => Button.B,
        Keycode.ButtonStart => Button.Start,
        Keycode.ButtonSelect or Keycode.Back => Button.Select,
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
            if (e.KeyCode is Keycode.ButtonR1 or Keycode.ButtonR2)
            {
                _shoulderHeld = down;
                Gamepads.SetFastForward(_shoulderHeld || _triggerHeld);
                return true;
            }
            if (Map(e.KeyCode) is { } button)
            {
                if (!down || e.RepeatCount == 0) Gamepads.Set(e.DeviceId, button, down);
                return true;
            }
        }
        return base.DispatchKeyEvent(e);
    }

    public override bool DispatchGenericMotionEvent(MotionEvent? e)
    {
        if (e is not null && (e.Source & InputSourceType.Joystick) == InputSourceType.Joystick && e.Action == MotionEventActions.Move)
        {
            // The hat (a d-pad reported as axes) is digital; the stick and trigger use the sensitivity setting.
            float hatX = e.GetAxisValue(Axis.HatX), hatY = e.GetAxisValue(Axis.HatY);
            float x = e.GetAxisValue(Axis.X), y = e.GetAxisValue(Axis.Y);
            float t = Gamepads.StickThreshold;
            int device = e.DeviceId;
            Gamepads.Set(device, Button.Left, hatX < -0.5f || x < -t);
            Gamepads.Set(device, Button.Right, hatX > 0.5f || x > t);
            Gamepads.Set(device, Button.Up, hatY < -0.5f || y < -t);
            Gamepads.Set(device, Button.Down, hatY > 0.5f || y > t);
            _triggerHeld = Math.Max(e.GetAxisValue(Axis.Rtrigger), e.GetAxisValue(Axis.Gas)) > t;
            Gamepads.SetFastForward(_shoulderHeld || _triggerHeld);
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
