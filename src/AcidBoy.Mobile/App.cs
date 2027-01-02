using AcidBoy.Client;
using AcidBoy.Mobile.Game.Online;
using AcidBoy.Mobile.Pages;

namespace AcidBoy.Mobile;

public sealed class App : Application
{
    private static GameLibrary? s_library;
    private static OnlineService? s_online;

    /// <summary>The games added to the app, kept in its own storage (see <see cref="GameLibrary"/>).</summary>
    public static GameLibrary Library => s_library ??= new GameLibrary(FileSystem.AppDataDirectory);

    /// <summary>
    /// AcidBoy Online, started the first time a game or the server list opens (signing in again with the saved
    /// sign-in), so the app doesn't go online before the player plays.
    /// </summary>
    internal static OnlineService Online => s_online ??= new OnlineService(Current!.Dispatcher);

    /// <summary>The app went to the background (another app, the home screen, the screen turned off).</summary>
    public static event Action? Backgrounded;

    /// <summary>The app is back from the background.</summary>
    public static event Action? Foregrounded;

    protected override Window CreateWindow(IActivationState? activationState)
    {
#if ACIDBOY_AUTOMATION
        Game.AutomationHub.Start();
#endif
        var navigation = new NavigationPage(new LibraryPage());
        navigation.SetAppThemeColor(NavigationPage.BarBackgroundColorProperty, Theme.Light.Background, Theme.Dark.Background);
        navigation.SetAppThemeColor(NavigationPage.BarTextColorProperty, Theme.Light.Ink, Theme.Dark.Ink);
        Theme.Background(navigation);

        var window = new Window(navigation) { Title = "AcidBoy" };
        window.Stopped += (_, _) => Backgrounded?.Invoke();
        window.Resumed += (_, _) =>
        {
            Foregrounded?.Invoke();
            s_online?.OnResumed();
        };
        return window;
    }
}
