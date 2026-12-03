namespace AcidBoy.Mobile.Game.Link;

/// <summary>Platform pieces of Wi-Fi linking.</summary>
public static class LinkPlatform
{
    /// <summary>
    /// Lets the Wi-Fi chip pass broadcast packets up to the app while LAN discovery runs (Android filters them to save
    /// power otherwise). Dispose to give it back.
    /// </summary>
    public static IDisposable AcquireMulticast()
    {
#if ANDROID
        try
        {
            if (Android.App.Application.Context.GetSystemService(Android.Content.Context.WifiService) is Android.Net.Wifi.WifiManager wifi
                && wifi.CreateMulticastLock("acidboy-link") is { } multicastLock)
            {
                multicastLock.SetReferenceCounted(false);
                multicastLock.Acquire();
                return new Release(() =>
                {
                    if (multicastLock.IsHeld) multicastLock.Release();
                });
            }
        }
        catch (Java.Lang.SecurityException) { } // the permission is missing: discovery may still work
#endif
        return new Release(() => { });
    }

    private sealed class Release(Action release) : IDisposable
    {
        private Action? _release = release;
        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
