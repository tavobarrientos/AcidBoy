using AcidBoy.Client;
using AcidBoy.Core;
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
                // The game's console picks the database (a GBA game reads only the GBA one). Parsing the databases takes a moment, so it stays off the main thread.
                var info = await Task.Run(() => database.LookUpAsync(game.Sha1, game.Platform));
                // Not listed (another dump or revision): a No-Intro style file name can still find the box art.
                var art = info ?? await Task.Run(() => database.LookUpByFileNameAsync(game.FileName, game.Platform));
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

    /// <summary>
    /// Saves the picture of a game when you leave it, cut to <paramref name="area"/>, the game's part of the frame (an
    /// SGB frame has a border around it); null or an area outside the frame keeps the whole frame.
    /// </summary>
    public static void SaveScreenshot(uint[] frame, int width, int height, ScreenArea? area, string path)
    {
        if (frame.Length < width * height || width == 0) return;
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var full = SKImage.FromPixelCopy(info, System.Runtime.InteropServices.MemoryMarshal.AsBytes(frame.AsSpan(0, width * height)), width * sizeof(uint));
        using var game = area is { Width: > 0, Height: > 0 } a && (a.Width, a.Height) != (width, height)
            && a.X >= 0 && a.Y >= 0 && a.X + a.Width <= width && a.Y + a.Height <= height
            ? full.Subset(SKRectI.Create(a.X, a.Y, a.Width, a.Height))
            : null;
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
