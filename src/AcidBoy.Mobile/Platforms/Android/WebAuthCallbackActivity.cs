using Android.App;
using Android.Content;
using Android.Content.PM;
using AcidBoy.Online;

namespace AcidBoy.Mobile.Droid;

/// <summary>
/// Receives the end of a browser sign-in (<see cref="OnlineProtocol.AppRedirectUri"/>, acidboy://auth/callback) and hands
/// it to <see cref="WebAuthenticator"/>.
/// </summary>
[Activity(NoHistory = true, LaunchMode = LaunchMode.SingleTop, Exported = true)]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable],
    DataScheme = "acidboy", DataHost = "auth", DataPath = "/callback")]
public sealed class WebAuthCallbackActivity : WebAuthenticatorCallbackActivity;
