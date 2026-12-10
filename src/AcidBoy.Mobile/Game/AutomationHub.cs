#if ACIDBOY_AUTOMATION
using AcidBoy.Client;
using AcidBoy.Client.Automation;
using AcidBoy.Client.SaveStates;
using AcidBoy.Mobile.Pages;

namespace AcidBoy.Mobile.Game;

/// <summary>
/// The automation port of a build made with <c>-p:AcidBoyAutomation=true</c>: one <see cref="AutomationServer"/> for
/// the app's life, driving the game being played, plus <c>load PATH</c>, which adds a game file to the library
/// (a path the app reads without permissions, such as its own <c>Android/data/&lt;app id&gt;/files</c>, which it
/// creates at start and where <c>adb push</c> can write) and plays it in place of any game open.
/// </summary>
internal static class AutomationHub
{
    private const long MaxRomSize = 32 * 1024 * 1024;
    private static AutomationServer? s_server;
    private static PlayPage? s_page; // main thread
    private static volatile EmulatorHost? s_host;
    private static volatile SaveStateStore? s_store; // the open game's states, for savestate and loadstate

    public static void Start()
    {
        if (s_server is not null) return;
#if ANDROID
        // Creates Android/data/<app id>/files as the app's own; one made first by adb's shell user can't be read here.
        Android.App.Application.Context.GetExternalFilesDir(null);
#endif
        try { s_server = new AutomationServer(() => s_host, LoadAsync) { States = () => s_store }; }
        catch (System.Net.Sockets.SocketException e) { System.Diagnostics.Debug.WriteLine($"AcidBoy: automation port unavailable: {e.Message}"); }
    }

    /// <summary>A play page opened (main thread).</summary>
    public static void Register(PlayPage page, EmulatorHost host, SaveStateStore states)
    {
        s_page = page;
        s_store = states;
        s_host = host;
    }

    /// <summary>A play page closed (main thread).</summary>
    public static void Unregister(PlayPage page)
    {
        if (!ReferenceEquals(s_page, page)) return;
        s_page = null;
        s_host = null;
        s_store = null;
    }

    private static Task<string> LoadAsync(string path) => MainThread.InvokeOnMainThreadAsync(async () =>
    {
        if (new FileInfo(path).Length > MaxRomSize) throw new InvalidDataException("This file is larger than any supported ROM.");
        byte[] rom = await File.ReadAllBytesAsync(path);
        var game = App.Library.Add(rom, Path.GetFileName(path));
        var navigation = Application.Current!.Windows[0].Page!.Navigation;
        if (s_page is { } open)
        {
            // Pages opened over the game (Settings, the link page) go first: quitting pops the page on top.
            while (navigation.NavigationStack.Contains(open) && !ReferenceEquals(navigation.NavigationStack[^1], open))
                await navigation.PopAsync(animated: false);
            await open.CloseAsync();
        }
        var session = App.Library.Open(game, MobileSettings.EmulatorOptions(AudioSinks.SampleRate));
        App.Library.MarkPlayed(game);
        await navigation.PushAsync(new PlayPage(game, session));
        return $"loaded {game.Sha1} {game.DisplayName}";
    });
}
#endif
