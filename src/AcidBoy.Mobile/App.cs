using AcidBoy.Client;
using AcidBoy.Mobile.Pages;

namespace AcidBoy.Mobile;

public sealed class App : Application
{
    private static GameLibrary? s_library;

    /// <summary>The games added to the app, kept in its own storage (see <see cref="GameLibrary"/>).</summary>
    public static GameLibrary Library => s_library ??= new GameLibrary(FileSystem.AppDataDirectory);

    /// <summary>The app went to the background (another app, the home screen, the screen turned off).</summary>
    public static event Action? Backgrounded;

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var navigation = new NavigationPage(new LibraryPage());
        navigation.SetAppThemeColor(NavigationPage.BarBackgroundColorProperty, Theme.Light.Background, Theme.Dark.Background);
        navigation.SetAppThemeColor(NavigationPage.BarTextColorProperty, Theme.Light.Ink, Theme.Dark.Ink);
        Theme.Background(navigation);

        var window = new Window(navigation) { Title = "AcidBoy" };
        window.Stopped += (_, _) => Backgrounded?.Invoke();
        return window;
    }
}
