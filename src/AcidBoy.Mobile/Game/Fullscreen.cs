namespace AcidBoy.Mobile.Game;

/// <summary>Hides the status and navigation bars while playing (they come back with a swipe).</summary>
public static class Fullscreen
{
    public static void Set(bool on)
    {
#if ANDROID
        if (Platform.CurrentActivity?.Window is not { } window) return;
        if (AndroidX.Core.View.WindowCompat.GetInsetsController(window, window.DecorView) is not { } controller) return;
        int bars = AndroidX.Core.View.WindowInsetsCompat.Type.SystemBars();
        if (on)
        {
            controller.SystemBarsBehavior = AndroidX.Core.View.WindowInsetsControllerCompat.BehaviorShowTransientBarsBySwipe;
            controller.Hide(bars);
        }
        else
        {
            controller.Show(bars);
        }
#endif
    }
}
