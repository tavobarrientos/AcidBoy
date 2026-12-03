using AcidBoy.Mobile.Apple;
using Foundation;
using UIKit;

namespace AcidBoy.Mobile;

[Register("AppDelegate")]
public class AppDelegate : MauiUIApplicationDelegate
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

    public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions)
    {
        bool started = base.FinishedLaunching(application, launchOptions);
        IosGamepads.Start();
        return started;
    }
}
