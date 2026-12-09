using System.Text;
using AcidBoy.Core;
using AcidBoy.GB;
using Raylib_cs;

namespace AcidBoy.Desktop;

internal static unsafe class Program
{
    private const int SampleRate = AudioOutput.SampleRate;

    private static int Main(string[] args)
    {
        Options options;
        try
        {
            options = Options.Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine();
            Console.Error.WriteLine(Options.Usage);
            return 2;
        }

        if (options.ShowHelp)
        {
            Console.WriteLine(Options.Usage);
            return 0;
        }

        if (options.RamDiff is { } diff)
        {
            try
            {
                return Online.Games.RamDump.RunDiff(diff.First, diff.Second, Console.Out);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }

        return options.Headless ? RunHeadless(options) : new DesktopApp(options).Run();
    }

    // ------------------------------------------------------------------ headless mode

    /// <summary>
    /// Runs a ROM without a window. Serial output is echoed to stdout, which is how most test ROMs
    /// (e.g. Blargg's cpu_instrs) report results. Optionally saves the final frame as an image.
    /// </summary>
    private static int RunHeadless(Options options)
    {
        if (options.RomPath is null)
        {
            Console.Error.WriteLine("--headless requires a ROM path.");
            return 2;
        }

        IEmulator emulator;
        try
        {
            var (core, media) = Emulators.Default.Load(options.RomPath);
            emulator = core.Create(media, options.ToEmulatorOptions(SampleRate));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }

        // Test ROM reporting (Blargg's serial text, Mooneye's register signature) is Game Boy only.
        var gb = emulator as GameBoy;
        if (gb is not null && options.GrayPalette) gb.Ppu.DmgPalette = Ppu.GrayPalette;

        var serial = new StringBuilder();
        if (gb is not null)
        {
            gb.Serial.ByteTransferred += b =>
            {
                serial.Append((char)b);
                Console.Write((char)b);
            };
        }

        int totalFrames = (int)(options.Seconds * emulator.FramesPerSecond);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        int frame;
        for (frame = 0; frame < totalFrames; frame++)
        {
            emulator.RunFrame();
            emulator.Audio.DiscardSamples();
            if (gb is null) continue;

            string text = serial.ToString();
            if (text.Contains("Passed") || text.Contains("Failed"))
            {
                gb.RunDots(Ppu.DotsPerFrame * 10L); // let the ROM finish printing / drawing
                break;
            }
            if (gb.Cpu is { B: 3, C: 5, D: 8, E: 13, H: 21, L: 34 })
            {
                Console.WriteLine("Mooneye test signature: PASS");
                break;
            }
        }
        stopwatch.Stop();

        Console.WriteLine();
        double emulated = frame / emulator.FramesPerSecond;
        Console.WriteLine($"[headless] emulated {emulated:F1}s in {stopwatch.Elapsed.TotalSeconds:F2}s " +
                          $"({emulated / Math.Max(stopwatch.Elapsed.TotalSeconds, 1e-9):F1}x realtime)");

        if (options.ScreenshotPath is not null)
            SaveScreenshot(emulator, options.ScreenshotPath);

        return 0;
    }

    private static void SaveScreenshot(IEmulator emulator, string path)
    {
        uint[] pixels = emulator.FrameBuffer.ToArray();
        fixed (uint* data = pixels)
        {
            var image = new Image
            {
                Data = data,
                Width = emulator.FrameWidth,
                Height = emulator.FrameHeight,
                Mipmaps = 1,
                Format = PixelFormat.UncompressedR8G8B8A8,
            };
            Raylib.ExportImage(image, path);
        }
        Console.WriteLine($"[headless] screenshot saved to {path}");
    }
}
