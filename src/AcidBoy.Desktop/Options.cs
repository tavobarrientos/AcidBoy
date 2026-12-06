using System.Globalization;
using AcidBoy.Core;
using AcidBoy.GB.Hardware;
using AcidBoy.Desktop.Video;

namespace AcidBoy.Desktop;

internal sealed class Options
{
    public const string Usage =
        """
        AcidBoy - Game Boy / Game Boy Color / Game Boy Advance emulator

        Usage: acidboy [rom] [options]

        Options:
          --model <name>      Console to emulate: dmg, mgb (Pocket), cgb, agb (GBA),
                              sgb, sgb2 (Super Game Boy). Default: cgb for color games,
                              sgb for SGB-enhanced games, dmg otherwise
          --dmg               Shortcut for --model dmg
          --no-border         Super Game Boy: show only the colorized screen, no border
          --gba-bios <file>   Game Boy Advance BIOS file (16 KB) for this run; without one
                              (or in Settings) the built-in BIOS runs
          --gray              Use a grayscale palette for DMG games
          --scale <n>         Window scale
          --fullscreen        Start fullscreen (the default in SteamOS Gaming Mode)
          --windowed          Start in a window
          --filter <name>     Video filter: none, scanlines, lcd, crt, smooth
          --mute              Mute audio
          --link-host [port]  Host a network link-cable game (default port 5738)
          --link-join <addr>  Join a network link-cable game at host[:port]
          --link-local <rom>  Link a second game side by side in this window
          --server <url>      AcidBoy Online server to use for this run
          --load-state <file> Load this save state right after the game starts
          --resume            Continue from the game's automatic state, if it has one
                              (windowed: without asking)
          --save-state <file> Headless: save the state at the end of the run
          --ram-diff <a> <b>  List the bytes that differ between two RAM dumps (F9 in Debug builds)
          --headless          Run without a window, echoing serial output (for test ROMs)
          --seconds <n>       Headless: maximum emulated seconds (default: 60)
          --screenshot <png>  Headless: save the final frame to an image
          --wav <path>        Headless: record the run's sound as a 16-bit stereo WAV
          --benchmark         Run headless and report the emulation speed
          -h, --help          Show this help

        Settings chosen in the in-app menu are saved; the options above override them
        for this run only.

        Menu: Esc or F1 (gamepad: Guide, or Select+Start). Ctrl+O = open ROM, Ctrl+Q = quit.
        Default keys (remappable in Settings > Controls):
          Arrows = D-pad   X = A   Z = B   Enter = Start   Backspace/RShift = Select
          Tab (hold) = fast forward   P = pause   R = reset   B = SGB border   F11 = fullscreen
          Controllers (Xbox, PlayStation, Switch, 8BitDo, ...) are remappable too; Settings >
          Controllers assigns them to players 1-4 and sets up unrecognized ones.
          F5 = save state   F8 = load state   F6 / F7 = previous / next state slot
          F2 = switch game in a two-game link. ROMs can also be dragged onto the window.
        """;

    public string? RomPath { get; private set; }
    /// <summary>Host a network link game on this port.</summary>
    public int? LinkHost { get; private set; }
    /// <summary>Join a network link game at this address.</summary>
    public string? LinkJoin { get; private set; }
    /// <summary>Link a second game in the same window.</summary>
    public string? LinkLocalRom { get; private set; }
    /// <summary>AcidBoy Online server for this run (instead of the saved one).</summary>
    public Uri? Server { get; private set; }
    /// <summary>"auto" or a built-in model's short name in lower case, as the settings store it.</summary>
    public string Model { get; private set; } = HardwareModels.Auto;

    /// <summary>True when --model/--dmg was given (Model may still be "auto").</summary>
    public bool ModelSpecified { get; private set; }
    public bool GrayPalette { get; private set; }
    public bool NoBorder { get; private set; }
    /// <summary>The Game Boy Advance BIOS file for this run (--gba-bios), instead of the saved setting.</summary>
    public string? GbaBiosPath { get; private set; }
    public int? Scale { get; private set; }
    /// <summary>--fullscreen (true) or --windowed (false); null keeps the saved setting.</summary>
    public bool? Fullscreen { get; private set; }
    public VideoFilter? Filter { get; private set; }
    public bool Mute { get; private set; }
    public bool Headless { get; private set; }
    public double Seconds { get; private set; } = 60;
    public string? ScreenshotPath { get; private set; }
    /// <summary>Headless: the WAV file to record every sample the emulator makes into.</summary>
    public string? WavPath { get; private set; }
    /// <summary>Headless, reporting emulated frames, wall time and speed at the end.</summary>
    public bool Benchmark { get; private set; }
    /// <summary>
    /// Notes about the command line to print to stderr, such as an option that is still accepted but does nothing now.
    /// </summary>
    public List<string> Notes { get; } = [];
    public bool ShowHelp { get; private set; }
    /// <summary>A state file to load right after the game starts (--load-state).</summary>
    public string? LoadStatePath { get; private set; }
    /// <summary>Headless: the state file to write at the end of the run (--save-state).</summary>
    public string? SaveStatePath { get; private set; }
    /// <summary>Continue from the game's automatic state, if any, without asking (--resume).</summary>
    public bool Resume { get; private set; }
    /// <summary>Two RAM dumps to compare (--ram-diff), for finding a game's state when adding a result tracker.</summary>
    public (string First, string Second)? RamDiff { get; private set; }

    public EmulatorOptions ToEmulatorOptions(int sampleRate) => new()
    {
        Model = Model,
        SgbBorder = !NoBorder,
        AudioSampleRate = sampleRate,
        GbaBiosPath = GbaBiosPath,
    };

    /// <summary>The note <c>--experimental-gba</c> prints: the Game Boy Advance core is a default core now.</summary>
    public const string ExperimentalGbaNote =
        "--experimental-gba is no longer needed: Game Boy Advance games open by default";

    public static Options Parse(string[] args)
    {
        var options = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "-h" or "--help": options.ShowHelp = true; break;
                case "--dmg":
                    options.Model = HardwareModel.Dmg.ShortName.ToLowerInvariant();
                    options.ModelSpecified = true;
                    break;
                case "--model":
                {
                    string name = Next(args, ref i);
                    options.ModelSpecified = true;
                    options.Model = HardwareModels.Auto;
                    if (!name.Equals(HardwareModels.Auto, StringComparison.OrdinalIgnoreCase))
                    {
                        var model = HardwareModel.FromName(name) ?? throw new ArgumentException(
                            $"Unknown model '{name}'. Choose one of: auto, " +
                            string.Join(", ", HardwareModel.BuiltIn.Select(m => m.ShortName.ToLowerInvariant())) + ".");
                        options.Model = model.ShortName.ToLowerInvariant();
                    }
                    break;
                }
                case "--gray": options.GrayPalette = true; break;
                case "--no-border": options.NoBorder = true; break;
                case "--gba-bios": options.GbaBiosPath = Next(args, ref i); break;
                case "--mute": options.Mute = true; break;
                case "--fullscreen": options.Fullscreen = true; break;
                case "--windowed": options.Fullscreen = false; break;
                case "--headless": options.Headless = true; break;
                case "--benchmark": options.Benchmark = options.Headless = true; break;
                case "--experimental-gba": // accepted so old scripts keep working
                    if (!options.Notes.Contains(ExperimentalGbaNote)) options.Notes.Add(ExperimentalGbaNote);
                    break;
                case "--scale": options.Scale = Math.Clamp(int.Parse(Next(args, ref i), CultureInfo.InvariantCulture), 1, 10); break;
                case "--filter":
                {
                    string name = Next(args, ref i);
                    options.Filter = name.ToLowerInvariant() switch
                    {
                        "none" => VideoFilter.None,
                        "scanlines" => VideoFilter.Scanlines,
                        "lcd" or "lcdgrid" or "grid" => VideoFilter.LcdGrid,
                        "crt" => VideoFilter.Crt,
                        "smooth" => VideoFilter.Smooth,
                        _ => throw new ArgumentException($"Unknown filter '{name}'. Choose one of: none, scanlines, lcd, crt, smooth."),
                    };
                    break;
                }
                case "--link-host":
                    options.LinkHost = NetworkLink.DefaultPort;
                    if (i + 1 < args.Length && int.TryParse(args[i + 1], out int port))
                    {
                        options.LinkHost = port is > 0 and < 65536 ? port : throw new ArgumentException($"Invalid port {port}.");
                        i++;
                    }
                    break;
                case "--link-join": options.LinkJoin = Next(args, ref i); break;
                case "--link-local": options.LinkLocalRom = Next(args, ref i); break;
                case "--server":
                {
                    string url = Next(args, ref i);
                    options.Server = Settings.ParseServerUrl(url) ?? throw new ArgumentException($"Invalid server address '{url}'.");
                    break;
                }
                case "--seconds": options.Seconds = double.Parse(Next(args, ref i), CultureInfo.InvariantCulture); break;
                case "--screenshot": options.ScreenshotPath = Next(args, ref i); break;
                case "--wav": options.WavPath = Next(args, ref i); break;
                case "--load-state": options.LoadStatePath = Next(args, ref i); break;
                case "--save-state": options.SaveStatePath = Next(args, ref i); break;
                case "--resume": options.Resume = true; break;
                case "--ram-diff":
                {
                    string first = Next(args, ref i);
                    options.RamDiff = (first, Next(args, ref i));
                    break;
                }
                default:
                    if (arg.StartsWith('-')) throw new ArgumentException($"Unknown option '{arg}'.");
                    options.RomPath = arg;
                    break;
            }
        }
        if (options.WavPath is not null && !options.Headless)
            throw new ArgumentException("--wav needs --headless (or --benchmark).");
        if (options.SaveStatePath is not null && !options.Headless)
            throw new ArgumentException("--save-state needs --headless (in the window, use F5 or the menu).");
        if (options.LoadStatePath is not null && options.Resume)
            throw new ArgumentException("Use --load-state or --resume, not both.");
        return options;
    }

    private static string Next(string[] args, ref int i)
    {
        if (i + 1 >= args.Length) throw new ArgumentException($"Option '{args[i]}' requires a value.");
        return args[++i];
    }
}
