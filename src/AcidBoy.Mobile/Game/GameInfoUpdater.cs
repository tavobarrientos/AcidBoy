using AcidBoy.Client;
using SkiaSharp;

namespace AcidBoy.Mobile.Game;

/// <summary>
/// Finds names and box art for the library's games in the background (see <see cref="GameDatabase"/>), one game at a
/// time, and raises <see cref="Changed"/> on the main thread after each. Offline or on an error it stops, and the
/// games it didn't reach are tried the next time the library opens.
/// </summary>
internal static class GameInfoUpdater
{
    private static readonly HttpClient Http = CreateClient();
    private static GameDatabase? s_database;
    private static bool s_running;

    public static event Action? Changed;

    /// <summary>Looks up every game not looked up yet. Call from the main thread; does nothing if a run is going.</summary>
    public static async Task RunAsync()
    {
        if (s_running || !MobileSettings.FindGameInfo) return;
        s_running = true;
        try
        {
            var database = s_database ??= new GameDatabase(Http, App.Library.CacheDirectory);
            foreach (var game in App.Library.Games.Where(g => !g.InfoChecked).ToList())
            {
                // Parsing the databases takes a moment, so it stays off the main thread.
                var info = await Task.Run(() => database.LookUpAsync(game.Sha1));
                // Not listed (another dump or revision): a No-Intro style file name can still find the box art.
                var art = info ?? await Task.Run(() => database.LookUpByFileNameAsync(game.FileName));
                if (art is not null && await database.DownloadCoverAsync(art) is { } cover)
                {
                    string path = App.Library.CoverPath(game);
                    await Task.Run(() => SaveCover(cover, path));
                }
                if (App.Library.Find(game.Sha1) is null) continue; // removed meanwhile
                App.Library.SetInfo(game, info);
                Changed?.Invoke();
            }
        }
        catch (Exception ex)
        {
            // Offline, a server error or a bad file: the games not reached are tried next time. Console reaches logcat.
            Console.WriteLine($"AcidBoy: game info lookup stopped: {ex}");
        }
        finally
        {
            s_running = false;
        }
    }

    /// <summary>
    /// Stores the box art as downloaded, if it is a PNG or JPEG; the image view scales it. (SkiaSharp's Android build
    /// doesn't decode these PNGs, so the app doesn't re-encode them.)
    /// </summary>
    private static void SaveCover(byte[] data, string path)
    {
        bool png = data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G']);
        bool jpeg = data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]);
        if (!png && !jpeg) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path + ".tmp", data);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    /// <summary>Saves the picture of a game when you leave it; SGB frames are cut to the game area.</summary>
    public static void SaveScreenshot(uint[] frame, int width, int height, string path)
    {
        if (frame.Length < width * height || width == 0) return;
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var full = SKImage.FromPixelCopy(info, System.Runtime.InteropServices.MemoryMarshal.AsBytes(frame.AsSpan(0, width * height)), width * sizeof(uint));
        bool sgbBorder = width == 256 && height == 224;
        using var game = sgbBorder ? full.Subset(SKRectI.Create(48, 40, 160, 144)) : null;
        using var png = (game ?? full).Encode(SKEncodedImageFormat.Png, 100);
        WritePng(png, path);
    }

    private static void WritePng(SKData? png, string path)
    {
        if (png is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var file = File.Create(path + ".tmp")) png.SaveTo(file);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AcidBoy/" + AppInfo.Current.VersionString);
        return http;
    }
}
