using Android.App;
using Android.Runtime;

namespace AcidBoy.Mobile;

#if ACIDBOY_CLEARTEXT
[Application(UsesCleartextTraffic = true)] // -p:AcidBoyCleartext=true: plain http to a development server
#else
[Application]
#endif
public class MainApplication(IntPtr handle, JniHandleOwnership ownership) : MauiApplication(handle, ownership)
{
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
