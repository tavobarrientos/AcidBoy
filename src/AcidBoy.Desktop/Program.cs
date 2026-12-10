using System.Text;
using AcidBoy.Client.SaveStates;
using AcidBoy.Core;
using AcidBoy.GB;
using AcidBoy.GBA;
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

        foreach (string note in options.Notes)
            Console.Error.WriteLine(note);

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
    /// Runs a ROM without a window. Serial output is echoed to stdout, which is how most Game Boy test ROMs
    /// (e.g. Blargg's cpu_instrs) report results; jsmolka's GBA tests are recognized by their final loop.
    /// Optionally saves the final frame as an image and reports the emulation speed.
    /// </summary>
    private static int RunHeadless(Options options)
    {
        if (options.RomPath is null)
        {
            Console.Error.WriteLine("--headless requires a ROM path.");
            return 2;
        }

        if (options.GbaBiosPath is { } bios && GbaBiosFile.Validate(bios) is { } biosError)
        {
            Console.Error.WriteLine($"GBA BIOS: {biosError}");
            return 1;
        }

        IEmulator emulator;
        byte[] romSha1;
        try
        {
            byte[] rom = File.ReadAllBytes(options.RomPath);
            romSha1 = System.Security.Cryptography.SHA1.HashData(rom);
            var (core, media) = Emulators.Default.Load(rom);
            emulator = core.Create(media, options.ToEmulatorOptions(SampleRate));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }

        // Test ROM reporting (Blargg's serial text, Mooneye's register signature) is Game Boy only.
        var gb = emulator as GameBoy;
        if (gb is not null && options.GrayPalette) gb.Ppu.DmgPalette = Ppu.GrayPalette;

        if (!LoadHeadlessState(options, emulator, romSha1)) return 1;

        var serial = new StringBuilder();
        if (gb is not null)
        {
            gb.Serial.ByteTransferred += b =>
            {
                serial.Append((char)b);
                Console.Write((char)b);
            };
        }

        // jsmolka's gba-tests end on a branch to self with the failed test's number in a register (r12 or r7).
        var gba = emulator as GameBoyAdvance;
        var jsmolka = gba is not null ? new JsmolkaCheck() : null;
        int resultRegister = gba is not null ? JsmolkaCheck.FindResultRegister(gba.Cartridge.Rom) : 0;

        WavWriter? wavFile = null;
        try
        {
            if (options.WavPath is { } wavPath) wavFile = new WavWriter(wavPath, emulator.Audio.SampleRate);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
        using var wav = wavFile;
        var audioScratch = new float[8192];

        int totalFrames = (int)(options.Seconds * emulator.FramesPerSecond);
        int gcBefore = GC.CollectionCount(0);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        int frame;
        for (frame = 0; frame < totalFrames; frame++)
        {
            emulator.RunFrame();
            DrainAudio(emulator.Audio, wav, audioScratch);

            if (gba is not null && jsmolka is not null && jsmolka.Observe(gba, gba.Cpu.ExecutingAddress, gba.Cpu.Thumb, IrqWillBeTaken(gba)))
            {
                Console.WriteLine(JsmolkaCheck.Report(gba.Cpu.R[resultRegister]));
                if (options.Benchmark) // a benchmark runs its whole time; the ROM's final loop still runs the system
                {
                    jsmolka = null;
                    continue;
                }
                for (int i = 0; i < 10; i++, frame++) // let the ROM finish drawing its result
                {
                    emulator.RunFrame();
                    DrainAudio(emulator.Audio, wav, audioScratch);
                }
                frame++;
                break;
            }
            if (gb is null) continue;

            string text = serial.ToString();
            if (text.Contains("Passed") || text.Contains("Failed"))
            {
                gb.RunDots(Ppu.DotsPerFrame * 10L); // let the ROM finish printing / drawing
                DrainAudio(emulator.Audio, wav, audioScratch);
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
        if (options.Benchmark)
            Console.WriteLine(BenchmarkReport(frame, emulator.FramesPerSecond, stopwatch.Elapsed, GC.CollectionCount(0) - gcBefore));

        if (options.ScreenshotPath is not null)
            SaveScreenshot(emulator, options.ScreenshotPath);

        if (wav is not null)
        {
            Console.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"[headless] wav: {wav.Frames} frames at {emulator.Audio.SampleRate} Hz, peak {wav.Peak:F3}, " +
                $"RMS {wav.Rms:F4}, {wav.Clipped} clipped samples, saved to {options.WavPath}"));
        }

        if (options.SaveStatePath is { } statePath)
        {
            try
            {
                var (header, state) = SaveStateFile.Capture(emulator, romSha1, DateTimeOffset.UtcNow);
                SaveStateStore.WriteFile(statePath, header, state);
                Console.WriteLine($"[headless] state saved to {statePath}");
            }
            catch (Exception ex) when (ex is NotSupportedException or StateException or IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Could not save the state: {ex.Message}");
                return 1;
            }
        }
        return 0;
    }

    /// <summary>
    /// <c>--load-state</c> loads a state file, <c>--resume</c> the game's automatic state (from the states folder in
    /// the settings) if it has one. Returns false, having said why, when the state can't be loaded.
    /// </summary>
    private static bool LoadHeadlessState(Options options, IEmulator emulator, byte[] romSha1)
    {
        string? path = options.LoadStatePath;
        if (path is null && options.Resume)
        {
            var store = new SaveStateStore(SaveStateStore.FolderFor(Settings.Load().StatesRoot(), romSha1), romSha1, null);
            if (!store.Exists(SaveStateStore.AutoSlot))
            {
                Console.WriteLine("[headless] no automatic state for this game; starting fresh");
                return true;
            }
            path = store.PathFor(SaveStateStore.AutoSlot);
        }
        if (path is null) return true;
        try
        {
            var (header, state) = SaveStateStore.ReadFile(path);
            SaveStateStore.Apply(emulator, romSha1, header, state, reset: () => { }); // the run stops on a failure
            Console.WriteLine($"[headless] state loaded from {path}");
            return true;
        }
        catch (StateException ex)
        {
            Console.Error.WriteLine($"Could not load the state: {ex.Message}");
            return false;
        }
    }

    /// <summary>Takes the frame's samples: into the <c>--wav</c> file when there is one, otherwise dropped.</summary>
    private static void DrainAudio(IAudioSource audio, WavWriter? wav, float[] scratch)
    {
        if (wav is not null)
        {
            int count;
            while ((count = audio.ReadSamples(scratch)) > 0)
                wav.Write(scratch.AsSpan(0, count));
        }
        audio.DiscardSamples();
    }

    /// <summary>
    /// True when an interrupt could still take the CPU off its branch to self: IME on, an enabled flag raised and
    /// IRQs unmasked in CPSR. bios.gba ends with IME off and the VBlank flag left raised, which never fires.
    /// </summary>
    private static bool IrqWillBeTaken(GameBoyAdvance gba) =>
        gba.Interrupts.IrqLine && (gba.Cpu.Cpsr & Arm7Tdmi.FlagI) == 0;

    /// <summary>The <c>--benchmark</c> line: emulated frames, wall time, frames per second and speed against real time.</summary>
    internal static string BenchmarkReport(int frames, double framesPerSecond, TimeSpan wallTime, int gen0Collections)
    {
        double seconds = Math.Max(wallTime.TotalSeconds, 1e-9);
        double fps = frames / seconds;
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"[benchmark] {frames} frames in {wallTime.TotalSeconds:F3}s: {fps:F1} fps, " +
            $"{fps / framesPerSecond:F2}x real time, {gen0Collections} gen0 GCs");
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
