using System.Numerics;
using AcidBoy.Client.SaveStates;
using AcidBoy.Core;
using AcidBoy.GB;
using System.Net.Sockets;
using AcidBoy.GB.Cartridges;
using AcidBoy.GB.Link;
using AcidBoy.Desktop.Input;
using AcidBoy.Desktop.Online;
using AcidBoy.Desktop.Online.Games;
using AcidBoy.Desktop.Platform;
using System.Runtime.InteropServices;
using AcidBoy.Online;
using AcidBoy.Online.Games;
using AcidBoy.Desktop.Ui;
using AcidBoy.Desktop.Video;
using Raylib_cs;

namespace AcidBoy.Desktop;

/// <summary>
/// The windowed frontend: window, input, audio-driven pacing, the in-app menu (open ROM, recent
/// ROMs, settings, controls) and persisted settings. Command-line flags override the saved
/// settings for the current run until the user changes that setting in the menu.
/// </summary>
internal sealed class DesktopApp
{
    private const int TargetBufferedFrames = 2400; // ~50 ms of audio queued ahead
    // The window's size and pace before a game is loaded: the Game Boy's screen and frame rate.
    private const int DefaultScreenWidth = 160;
    private const int DefaultScreenHeight = 144;
    private const double DefaultFramesPerSecond = 59.7275;
    private readonly Options _options;
    private readonly Settings _settings;
    private readonly MenuSystem _menu = new();
    private readonly UiInput _ui = new();

    // Command-line overrides (null / false = use the saved setting).
    private bool _modelOverridden;
    private string _modelOverride = HardwareModels.Auto;
    private string? _paletteOverride;
    private bool? _borderOverride;
    private int? _scaleOverride;
    private bool _muteOverride;
    private string? _biosOverride;

    // The GBA BIOS message (a configured file that can't be used) is shown once per path, when a GBA game loads.
    private string? _biosMessage;
    private string? _biosWarnedFor;

    /// <summary>Fullscreen for this run only (--fullscreen/--windowed, or SteamOS Gaming Mode); not saved.</summary>
    private bool? _fullscreenOverride;
    private readonly List<PosixSignalRegistration> _signals = [];

    private EmulatorSession? _session;
    private readonly GameView _view = new();
    private string? _message;
    private double _messageUntil;
    private bool _paused;
    private volatile bool _quit;
    private InputManager _input = null!;
    private bool _waitForInputRelease;
    private int _framesSinceSave;

    // Save states. While the resume question is unanswered the auto state is not overwritten.
    private readonly DesktopStates _states;
    private bool _resumeUnanswered;
    private readonly SleepWatch _sleep = new();
    private bool _resumeAsked;

    private readonly VideoEffects _effects = new();

    // Link cable: either a network partner or a second game in this window.
    private const int SplitGap = 8;
    private NetworkLink? _net;
    private bool _netAnnounced;
    private double _stalledSince = -1;
    private EmulatorSession? _partner;
    private readonly GameView _partnerView = new();
    private LocalLink? _localLink;
    private bool _focusOnPartner;
    private VideoFilter? _filterOverride;

    // AcidBoy Online: lobby client, and the match the network link belongs to (if it came from the lobby).
    private OnlineClient _online = null!;
    private OnlineMenus _onlineMenus = null!;
    private ChatOverlay _chat = null!;
    private readonly ToastStack _toasts = new();
    private MatchReadyDto? _onlineMatch;
    private IGameResultTracker? _resultTracker;
    private int _resultSequence;

    public DesktopApp(Options options)
    {
        _options = options;
        _settings = Settings.Load();
        _states = new DesktopStates(_settings);

        if (options.ModelSpecified)
        {
            _modelOverridden = true;
            _modelOverride = options.Model;
        }
        if (options.GrayPalette) _paletteOverride = "Gray";
        if (options.NoBorder) _borderOverride = false;
        _scaleOverride = options.Scale;
        _filterOverride = options.Filter;
        _muteOverride = options.Mute;
        _biosOverride = options.GbaBiosPath;
        // Gaming Mode (gamescope) shows one window over the whole screen: start fullscreen there
        // without changing the saved setting that Desktop Mode uses.
        _fullscreenOverride = options.Fullscreen ?? (SteamOs.Current.IsGamingMode ? true : null);

        _menu.Closed += () =>
        {
            // Keys used in the menu (e.g. Enter) must not leak into the game.
            _waitForInputRelease = true;
            UpdateAudioState();
        };
    }

    private string EffectiveModel => _modelOverridden ? _modelOverride : _settings.Model;
    private string? EffectiveBiosPath => _biosOverride ?? _settings.GbaBiosPath;
    private string EffectivePaletteName => _paletteOverride ?? _settings.DmgPalette;
    private bool EffectiveBorder => _borderOverride ?? _settings.SgbBorder;
    private int EffectiveScale => _scaleOverride ?? _settings.WindowScale;
    private int EffectiveVolume => _muteOverride ? 0 : _settings.Volume;
    private VideoFilter EffectiveFilter => _filterOverride ?? _settings.Filter;
    private TextureFilter CurrentTextureFilter => VideoEffects.TextureFilterFor(EffectiveFilter);
    private bool NetLinked => _net is { State: LinkState.Connected };

    /// <summary>Sets the window's title-bar and taskbar icon from the embedded logo (ignored on macOS, where the app bundle provides it).</summary>
    private static void SetWindowIcon()
    {
        using var stream = typeof(DesktopApp).Assembly.GetManifestResourceStream("AcidBoy.Desktop.icon.png");
        if (stream is null) return;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var icon = Raylib.LoadImageFromMemory(".png", buffer.ToArray());
        if (!Raylib.IsImageValid(icon)) return;
        Raylib.ImageFormat(ref icon, PixelFormat.UncompressedR8G8B8A8); // the only format SetWindowIcon accepts
        Raylib.SetWindowIcon(icon);
        Raylib.UnloadImage(icon);
    }

    public int Run()
    {
        Raylib.SetTraceLogLevel(TraceLogLevel.Warning);
        Raylib.SetConfigFlags(ConfigFlags.ResizableWindow | ConfigFlags.VSyncHint);
        Raylib.InitWindow(DefaultScreenWidth * EffectiveScale, DefaultScreenHeight * EffectiveScale, "AcidBoy");
        Raylib.SetWindowMinSize(DefaultScreenWidth, DefaultScreenHeight);
        Raylib.SetExitKey(KeyboardKey.Null); // Esc opens the menu instead of quitting
        SetWindowIcon();
        _effects.Load();
        UiText.Load();
        _view.Ensure(DefaultScreenWidth, DefaultScreenHeight, CurrentTextureFilter);
        if (_fullscreenOverride ?? _settings.Fullscreen) Raylib.ToggleBorderlessWindowed();
        HandleTerminationSignals();

        if (!AudioOutput.Initialize())
            Raylib.SetTargetFPS((int)Math.Round(DefaultFramesPerSecond)); // no audio to pace us
        UpdateAudioState();

        _input = InputManager.Create(_settings);
        _input.Message += ShowMessage;
        Console.WriteLine($"Controller input: {_input.Backend.Name}");
        SetUpOnline();

        if (_options.RomPath is null || !LoadRom(_options.RomPath))
            OpenMainMenu();
        else if (_options.LoadStatePath is { } statePath)
        {
            _resumeUnanswered = false;
            LoadStateFile(statePath);
        }
        else if (_options.Resume)
        {
            _resumeUnanswered = false;
            if (_states.Store?.Exists(SaveStateStore.AutoSlot) == true) LoadStateSlot(SaveStateStore.AutoSlot);
        }
        if (_options.LinkLocalRom is { } partnerRom) StartLocalLink(partnerRom);
        if (_options.LinkHost is { } port) StartHost(port);
        if (_options.LinkJoin is { } address) StartJoin(address);

        while (!_quit && !Raylib.WindowShouldClose())
        {
            CatchUpAfterSleep();
            HandleDroppedFiles();
            _input.Update();
            _input.ShouldersAreButtons = _session is { } running && Buttons.HasShoulders(running.Emulator.Family);
            _ui.Poll(_input);
            _toasts.PadHint = _ui.LastInputWasPad
                ? $"Answer in {_ui.PadName(PadInput.Back)}+{_ui.PadName(PadInput.Start)} > Online"
                : null;
            if (_menu.IsOpen) _menu.Update(_ui);
            else if (_chat.IsOpen) _chat.Update(_ui);
            else HandleHotkeys();

            OfferResume();
            Emulate();
            Draw();
        }

        WriteAutoState();
        _session?.SaveIfDirty(force: true);
        _partner?.SaveIfDirty(force: true);
        foreach (var signal in _signals) signal.Dispose();
        _net?.Dispose();
        _online.Dispose();
        _settings.Save();
        _input.Dispose();
        AudioOutput.Shutdown();
        _effects.Dispose();
        _view.Dispose();
        _partnerView.Dispose();
        UiText.Unload();
        Raylib.CloseWindow();
        return 0;
    }

    // ------------------------------------------------------------------ emulation

    /// <summary>First in every loop, also in menus and while paused, so only a loop that stood still counts as sleep.</summary>
    private void CatchUpAfterSleep()
    {
        TimeSpan slept = _sleep.Observe();
        if (slept > TimeSpan.Zero && _states.CatchUpAfterSleep(slept, NetLinked || _partner is not null))
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] stopped for {(long)slept.TotalSeconds} s (sleep?): the game's clock catches up");
    }

    private void Emulate()
    {
        _online.Poll();
        PollNetworkLink();
        if (_session is not { } session || _paused || _menu.IsOpen)
        {
            _stalledSince = -1;
            return;
        }

        IEmulator emulator = session.Emulator;
        UpdateInput(emulator);

        int frames = 0;
        bool linked = NetLinked || _partner is not null;
        if (!linked && !_waitForInputRelease && ActionDown(InputAction.FastForward))
        {
            for (; frames < _settings.FastForwardSpeed; frames++) StepFrame(emulator, out _);
            DiscardAudio(emulator);
        }
        else if (AudioOutput.Enabled)
        {
            // Audio-driven pacing: emulate until enough audio is queued.
            while (frames < 4 && AudioOutput.BufferedFrames < TargetBufferedFrames)
            {
                bool progressed = StepFrame(emulator, out bool complete);
                if (progressed)
                {
                    frames++;
                    PushAudio(emulator);
                }
                if (!complete) break; // waiting for the network partner
            }
        }
        else
        {
            if (StepFrame(emulator, out _)) frames = 1;
            DiscardAudio(emulator);
        }

        _stalledSince = _net is { Stalled: true } ? (_stalledSince < 0 ? Raylib.GetTime() : _stalledSince) : -1;
        if (frames > 0) UploadFrames(emulator);
        UpdateRumble(session.Media.RumbleActive);

        if (++_framesSinceSave >= 120)
        {
            _framesSinceSave = 0;
            session.SaveIfDirty();
            _partner?.SaveIfDirty();
        }
    }

    /// <summary>
    /// Emulates one frame: alone, in lockstep with the network partner (which may stop it early;
    /// <paramref name="complete"/> is then false), or interleaved with the second local game.
    /// Returns false if nothing ran.
    /// </summary>
    private bool StepFrame(IEmulator emulator, out bool complete)
    {
        complete = true;
        if (_net is { Mode: LinkMode.Mirrored } mirrored)
        {
            // Both consoles run here and only buttons cross the network; this player sees and hears their own console.
            if (!mirrored.RunMirroredFrame(ButtonMask(inputPlayer: 0, out _), out complete)) return false;
            _view.PushFrame(emulator, _settings.FrameBlending);
            TrackGameResults(emulator);
            return true;
        }
        // Consoles without a link port run alone.
        if (NetLinked && emulator is ILinkPort port)
        {
            // Run may close the link (its Closed handler clears _net), so keep our own reference.
            var net = _net!;
            long ran = LinkStepping.RunNetworkFrame(net, port, waitMs: 8, out complete);
            if (ran > 0)
            {
                _view.PushFrame(emulator, _settings.FrameBlending);
                TrackGameResults(emulator);
            }
            return ran > 0;
        }

        if (_partner is { } partner)
        {
            IEmulator other = partner.Emulator;
            if (emulator is ILinkPort left && other is ILinkPort right && emulator.Family == other.Family)
            {
                LinkStepping.RunLocalFrame(left, right);
            }
            else
            {
                emulator.RunFrame();
                other.RunFrame();
            }
            _view.PushFrame(emulator, _settings.FrameBlending);
            _partnerView.PushFrame(other, _settings.FrameBlending);
            return true;
        }

        emulator.RunFrame();
        _view.PushFrame(emulator, _settings.FrameBlending);
        return true;
    }

    /// <summary>Queues the sound of the game the player is controlling; the other linked game is muted.</summary>
    private void PushAudio(IEmulator emulator)
    {
        if (_partner is { } partner)
        {
            AudioOutput.Push((_focusOnPartner ? partner.Emulator : emulator).Audio);
            (_focusOnPartner ? emulator : partner.Emulator).Audio.DiscardSamples();
        }
        else AudioOutput.Push(emulator.Audio);
    }

    private void DiscardAudio(IEmulator emulator)
    {
        emulator.Audio.DiscardSamples();
        _partner?.Emulator.Audio.DiscardSamples();
    }

    private void UploadFrames(IEmulator emulator)
    {
        _view.Upload(emulator, _settings.FrameBlending, CurrentTextureFilter);
        if (_partner is { } partner) _partnerView.Upload(partner.Emulator, _settings.FrameBlending, CurrentTextureFilter);
    }

    /// <summary>
    /// Player 1 uses the keyboard and every controller assigned to player 1. Players 2-4 are only
    /// read by games in Super Game Boy multi-player mode. With two linked games in the window,
    /// player 1 plays the focused game (switch with F2) and player 2 the other one.
    /// </summary>
    private void UpdateInput(IEmulator emulator)
    {
        // While typing in the chat the game keeps running with every button released.
        if (_chat.IsOpen) _waitForInputRelease = true;
        bool anyHeld = false;
        if (_net is { Mode: LinkMode.Mirrored })
        {
            ButtonMask(inputPlayer: 0, out anyHeld); // the mirrored link sets the buttons, a few frames later
        }
        else if (_partner is { } partner)
        {
            anyHeld |= SetButtons(_focusOnPartner ? partner.Emulator : emulator, inputPlayer: 0);
            anyHeld |= SetButtons(_focusOnPartner ? emulator : partner.Emulator, inputPlayer: 1);
        }
        else
        {
            for (int player = 0; player < emulator.MaxPlayers; player++)
                if (_input.HasPlayer(player)) anyHeld |= SetButtons(emulator, player, player);
        }

        if (_waitForInputRelease && !anyHeld && !ActionDown(InputAction.FastForward))
            _waitForInputRelease = false;
    }

    /// <summary>Copies one input player's controls to a console's joypad. Returns true if anything is held.</summary>
    private bool SetButtons(IEmulator emulator, int inputPlayer, int gamePlayer = 0)
    {
        // Every button: the Game Boy core ignores L and R.
        Span<bool> state = stackalloc bool[Buttons.Count];
        for (int b = 0; b < state.Length; b++) state[b] = _input.ActionDown(InputActions.ForButton((Button)b), inputPlayer);

        bool anyHeld = false;
        foreach (bool held in state) anyHeld |= held;
        if (_waitForInputRelease) state.Clear();
        for (int b = 0; b < state.Length; b++) emulator.SetButton(gamePlayer, (Button)b, state[b]);
        return anyHeld;
    }

    /// <summary>
    /// One input player's controls as a mask (one bit per <see cref="Button"/>), the buttons a mirrored link sends;
    /// empty while waiting for every button to be released.
    /// </summary>
    private int ButtonMask(int inputPlayer, out bool anyHeld)
    {
        int mask = 0;
        for (int b = 0; b < Buttons.Count; b++)
            if (_input.ActionDown(InputActions.ForButton((Button)b), inputPlayer)) mask |= 1 << b;
        anyHeld = mask != 0;
        return _waitForInputRelease ? 0 : mask;
    }

    private bool ActionDown(InputAction action) => _input.ActionDown(action);

    private bool ActionPressed(InputAction action) => _input.ActionPressed(action);

    /// <summary>Rumble cartridges (MBC5) vibrate player 1's controllers.</summary>
    private void UpdateRumble(bool active) => _input.SetRumble(0, active);

    private void UpdateAudioState()
    {
        AudioOutput.Volume = EffectiveVolume / 100f;
        AudioOutput.Silenced = _session is null || _paused || _menu.IsOpen;
    }

    // ------------------------------------------------------------------ ROMs

    private EmulatorOptions CreateEmulatorOptions()
    {
        var bios = GbaBiosFile.Resolve(EffectiveBiosPath);
        _biosMessage = bios.Message;
        return new EmulatorOptions
        {
            Model = EffectiveModel,
            AudioSampleRate = AudioOutput.SampleRate,
            SgbBorder = EffectiveBorder,
            GbaBiosPath = bios.Path,
        };
    }

    /// <summary>After a GBA game loads: tells the player once when the configured BIOS file can't be used.</summary>
    private void ReportBiosProblem(IEmulator emulator)
    {
        if (emulator.Family != ConsoleFamily.GameBoyAdvance || _biosMessage is null || _biosWarnedFor == EffectiveBiosPath) return;
        _biosWarnedFor = EffectiveBiosPath;
        Console.Error.WriteLine(_biosMessage);
        ShowMessage(_biosMessage);
    }

    private void HandleDroppedFiles()
    {
        if (!Raylib.IsFileDropped()) return;
        string[] files = Raylib.GetDroppedFiles();
        if (files.Length == 0) return;
        if (Path.GetExtension(files[0]).Equals(".state", StringComparison.OrdinalIgnoreCase))
        {
            if (_session is null) ShowMessage("Open the game first, then drop its state.");
            else OfferImport(files[0]);
            return;
        }
        if (LoadRom(files[0])) _menu.CloseAll();
    }

    private bool LoadRom(string path)
    {
        try
        {
            WriteAutoState();
            _session?.SaveIfDirty(force: true);
            var session = new EmulatorSession(path, CreateEmulatorOptions());
            ConsoleFamily? before = _session?.Emulator.Family;
            _session = session;
            bool linked = _net is not null || _partner is not null;
            if (linked && !LinkRules.LinkSurvivesLoad(before, session.Emulator.Family, online: _onlineMatch is not null))
            {
                // The partner still plays the other console's game, and an online GBA match needs the game it began with.
                CloseLinks();
                _toasts.Show(before == session.Emulator.Family || before is null
                    ? $"Link cable unplugged: {LinkRules.OnlineSameGame}"
                    : $"Link cable unplugged: {session.DisplayName} is a {LinkRules.Name(session.Emulator.Family)} game", 6);
            }
            _states.Open(session);
            _resumeUnanswered = _states.ResumeOffer(StatesLinked) is not null;
            _resumeAsked = false;
            OnEmulatorCreated(session.Emulator);
            _paused = false;
            AudioOutput.Clear();
            UpdateAudioState();

            _settings.AddRecentRom(path);
            _settings.Save();
            _online.SetGame(CurrentGame);

            SetWindowTitle(session);
            if (session.Emulator is GameBoy gb && session.Media is Cartridge cartridge)
            {
                var header = cartridge.Header;
                var model = gb.Model;
                if (!model.CanRun(header))
                    Console.Error.WriteLine($"Warning: {session.DisplayName} is not compatible with {model.Name}; it may not run correctly.");
                ShowMessage($"{session.DisplayName} ({header.MapperName}, {model.ShortName})");
                Console.WriteLine($"Loaded '{path}': title='{header.Title}' mapper={header.MapperName} " +
                                  $"rom={header.RomSize / 1024}KiB ram={header.RamSize / 1024}KiB mode={model.ShortName}");
            }
            else
            {
                ShowMessage($"{session.DisplayName} ({ConsoleName(session.Emulator)})");
                Console.WriteLine($"Loaded '{path}': title='{session.Media.Title}' mode={ConsoleName(session.Emulator)}");
            }
            ReportBiosProblem(session.Emulator);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Could not load '{path}': {ex.Message}");
            ShowMessage(ex.Message);
            return false;
        }
    }

    private void ResetGame()
    {
        if (_session is null) return;
        _session.SaveIfDirty();
        _session.Reset(CreateEmulatorOptions()); // picks up a changed hardware model
        if (_partner is { } partner)
        {
            partner.SaveIfDirty();
            partner.Reset(CreateEmulatorOptions());
            ApplyDisplayOptions(partner.Emulator);
            _partnerView.Show(partner.Emulator, CurrentTextureFilter);
        }
        OnEmulatorCreated(_session.Emulator);
        ReportBiosProblem(_session.Emulator);
        SetWindowTitle(_session);
        AudioOutput.Clear();
        _paused = false;
        UpdateAudioState();
        ShowMessage("Reset");
    }

    /// <summary>
    /// Applies display preferences, reconnects the link cable (Game Boy only), sets the window's minimum size and
    /// pace from the console and resizes the window if needed.
    /// </summary>
    private void OnEmulatorCreated(IEmulator emulator)
    {
        ApplyDisplayOptions(emulator);
        _net?.Attach(emulator as ILinkPort);
        _net?.MaxLead = LinkMaxLead; // in the console's cycles
        RelinkLocal();
        Raylib.SetWindowMinSize(emulator.ScreenArea.Width, emulator.ScreenArea.Height);
        if (!AudioOutput.Enabled) Raylib.SetTargetFPS((int)Math.Round(emulator.FramesPerSecond)); // no audio to pace us
        bool resized = emulator.FrameWidth != _view.Width || emulator.FrameHeight != _view.Height;
        _view.Show(emulator, CurrentTextureFilter);
        if (resized) FitWindow();
    }

    private void ApplyDisplayOptions(IEmulator emulator)
    {
        if (emulator is IHasMonochromePalette palette) palette.DmgPalette = DmgPalettes.Get(EffectivePaletteName);
        if (emulator is IHasBorder border) border.BorderEnabled = EffectiveBorder;
    }

    private void ApplyPalette()
    {
        foreach (var session in new[] { _session, _partner })
            if (session?.Emulator is IHasMonochromePalette palette) palette.DmgPalette = DmgPalettes.Get(EffectivePaletteName);
    }

    /// <summary>"AcidBoy - Title [CGB]": the game and the console emulating it.</summary>
    private static void SetWindowTitle(EmulatorSession session) =>
        Raylib.SetWindowTitle($"AcidBoy - {session.DisplayName} [{ConsoleName(session.Emulator)}]");

    /// <summary>The emulated console's short name, such as CGB or SGB.</summary>
    private static string ConsoleName(IEmulator emulator) =>
        emulator is GameBoy gb ? gb.Model.ShortName : emulator.Family == ConsoleFamily.GameBoyAdvance ? "GBA" : emulator.Family.ToString();

    // ------------------------------------------------------------------ hotkeys

    private void HandleHotkeys()
    {
        bool ctrl = Raylib.IsKeyDown(KeyboardKey.LeftControl) || Raylib.IsKeyDown(KeyboardKey.RightControl)
                    || Raylib.IsKeyDown(KeyboardKey.LeftSuper) || Raylib.IsKeyDown(KeyboardKey.RightSuper);
        if (Raylib.IsKeyPressed(KeyboardKey.Escape) || Raylib.IsKeyPressed(KeyboardKey.F1) || _input.MenuRequested())
        {
            OpenMainMenu();
            return;
        }
        if (ctrl && Raylib.IsKeyPressed(KeyboardKey.O))
        {
            OpenMenu(CreateFileBrowser());
            return;
        }
        if (ctrl && Raylib.IsKeyPressed(KeyboardKey.Q))
        {
            _quit = true;
            return;
        }
        if (ctrl) return; // don't trigger single-key hotkeys while a modifier is held

        if (_toasts.HandleKeys()) return; // Y / N answered a challenge or invite
#if DEBUG
        // Research aid for new result trackers: dump RAM, compare dumps with --ram-diff.
        if (Raylib.IsKeyPressed(KeyboardKey.F9) && _session is { Emulator: GameBoy dumpedGb } dumped)
        {
            string path = RamDump.Save(dumpedGb, dumped.DisplayName, Path.Combine(Path.GetDirectoryName(Settings.FilePath)!, "ram-dumps"));
            Console.WriteLine($"RAM dump: {path}");
            ShowMessage($"RAM dumped: {Path.GetFileName(path)}");
        }
#endif
        if (ActionPressed(InputAction.Chat))
        {
            OpenChat();
            return;
        }
        if (ActionPressed(InputAction.Fullscreen)) ToggleFullscreen();
        if (_session is null) return;

        if (ActionPressed(InputAction.SwitchLinkSide) && _partner is not null)
        {
            _focusOnPartner = !_focusOnPartner;
            _waitForInputRelease = true;
            ShowMessage(_focusOnPartner ? "Controlling the right game" : "Controlling the left game");
        }

        if (ActionPressed(InputAction.Pause))
        {
            _paused = !_paused;
            UpdateAudioState();
            ShowMessage(_paused ? "Paused" : "Resumed");
        }
        if (ActionPressed(InputAction.Reset)) ResetGame();
        if (ActionPressed(InputAction.SaveState)) SaveStateSlot(_settings.StateSlot);
        if (ActionPressed(InputAction.LoadState)) LoadStateSlot(_settings.StateSlot);
        if (ActionPressed(InputAction.PreviousStateSlot)) ShowMessage(_states.ChangeSlot(-1));
        if (ActionPressed(InputAction.NextStateSlot)) ShowMessage(_states.ChangeSlot(+1));
        if (ActionPressed(InputAction.ToggleBorder) && _session.Emulator is IHasBorder { HasBorder: true })
        {
            SetBorder(!EffectiveBorder);
            ShowMessage(EffectiveBorder ? "SGB border on" : "SGB border off");
        }
    }

    private void ToggleFullscreen()
    {
        Raylib.ToggleBorderlessWindowed();
        bool fullscreen = Raylib.IsWindowState(ConfigFlags.BorderlessWindowMode);
        if (_fullscreenOverride is not null)
        {
            _fullscreenOverride = fullscreen; // chosen for this run: leave the saved setting alone
            return;
        }
        _settings.Fullscreen = fullscreen;
        _settings.Save();
    }

    /// <summary>
    /// Turns SIGTERM (Steam's "Exit game", a shutdown), SIGINT and SIGHUP into a normal quit, so the
    /// game's battery save and the settings are written before the process ends.
    /// </summary>
    private void HandleTerminationSignals()
    {
        if (OperatingSystem.IsWindows()) return; // the window's close button covers Windows
        foreach (var signal in new[] { PosixSignal.SIGTERM, PosixSignal.SIGINT, PosixSignal.SIGHUP })
        {
            _signals.Add(PosixSignalRegistration.Create(signal, context =>
            {
                context.Cancel = true; // keep running until the main loop has saved
                _quit = true;
            }));
        }
    }

    private void SetBorder(bool enabled)
    {
        _borderOverride = null;
        _settings.SgbBorder = enabled;
        bool changed = false;
        foreach (var (session, view) in new[] { (_session, _view), (_partner, _partnerView) })
        {
            if (session?.Emulator is not IHasBorder { HasBorder: true } border) continue;
            border.BorderEnabled = enabled;
            view.Show(session.Emulator, CurrentTextureFilter);
            changed = true;
        }
        if (changed) FitWindow();
    }

    // ------------------------------------------------------------------ menus

    private void OpenMenu(MenuScreen screen)
    {
        _menu.Push(screen);
        UpdateAudioState();
    }

    private void OpenMainMenu()
    {
        var main = new MenuScreen("AcidBoy");
        main.Items.Add(new MenuItem { Label = "Resume", Enabled = () => _session is not null, Activate = _menu.CloseAll });
        main.Items.Add(new MenuItem { Label = "Open ROM...", Hint = "Browse for a .gb / .gbc / .gba file (Ctrl+O)", Activate = () => _menu.Push(CreateFileBrowser()) });
        main.Items.Add(new MenuItem
        {
            Label = "Recent ROMs",
            Enabled = () => _settings.RecentRoms.Count > 0,
            Activate = () => _menu.Push(CreateRecentMenu()),
        });
        main.Items.Add(new MenuItem
        {
            Label = "Reset game",
            Enabled = () => _session is not null,
            Activate = () =>
            {
                ResetGame();
                _menu.CloseAll();
            },
        });
        string? statesBlocked = _session is null ? null : _states.Blocked(StatesLinked);
        main.Items.Add(new MenuItem
        {
            Label = "Save state...",
            Hint = statesBlocked ?? $"Save the game as it is now in one of nine slots ({KeyName(InputAction.SaveState)}: the current slot)",
            Enabled = () => _session is not null && _states.Blocked(StatesLinked) is null,
            Activate = () => _menu.Push(CreateStateMenu(save: true)),
        });
        main.Items.Add(new MenuItem
        {
            Label = "Load state...",
            Hint = statesBlocked ?? $"Go back to a saved state ({KeyName(InputAction.LoadState)}: the current slot)",
            Enabled = () => _session is not null && _states.Blocked(StatesLinked) is null,
            Activate = () => _menu.Push(CreateStateMenu(save: false)),
        });
        string? exportBlocked = _session is null ? null : _states.Blocked(linked: false);
        main.Items.Add(new MenuItem
        {
            Label = "Export state...",
            Hint = exportBlocked ?? "Copy a state to a folder, to load it on another computer or your phone",
            Enabled = () => _session is not null && _states.Blocked(linked: false) is null,
            Activate = () => _menu.Push(CreateExportMenu()),
        });
        main.Items.Add(new MenuItem
        {
            Label = "Import state...",
            Hint = statesBlocked ?? "Put a .state file of this game, from another computer or your phone, into a slot (or drop it on the window)",
            Enabled = () => _session is not null && _states.Blocked(StatesLinked) is null,
            Activate = () => _menu.Push(new FileBrowserScreen(_states.ExportFolder(), OfferImport, "Import state",
                [".state"], "(no states or folders here)")),
        });
        main.Items.Add(new MenuItem
        {
            Label = "Link cable...",
            Hint = LinkAllowed ? "Connect two games: side by side in this window, or over the network" : LinkGameBoyOnly,
            Enabled = () => LinkAllowed || _net is not null || _partner is not null, // Disconnect stays reachable
            Activate = () => _menu.Push(CreateLinkMenu()),
        });
        main.Items.Add(new MenuItem
        {
            Label = "Online...",
            Value = () => _online.State switch
            {
                OnlineState.Online => _online.IncomingChallenges.Count > 0 ? "Challenge!" : _online.Account?.DisplayName ?? "",
                OnlineState.SigningIn or OnlineState.Connecting => "Connecting",
                OnlineState.Offline => "Offline",
                _ => "",
            },
            Hint = "Sign in, meet players in channels or private rooms, and link over the internet",
            Activate = () => _menu.Push(_onlineMenus.CreateRoot()),
        });
        main.Items.Add(new MenuItem { Label = "Settings", Activate = () => _menu.Push(CreateSettingsMenu()) });
        main.Items.Add(new MenuItem { Label = "Quit", Activate = () => _quit = true });
        main.Selected = _session is null ? 1 : 0;
        OpenMenu(main);
    }

    private FileBrowserScreen CreateFileBrowser()
    {
        string? start = _session?.RomPath is { } rom ? Path.GetDirectoryName(Path.GetFullPath(rom)) : _settings.LastRomDirectory;
        return new FileBrowserScreen(start, path =>
        {
            if (LoadRom(path)) _menu.CloseAll();
        });
    }

    private MenuScreen CreateRecentMenu()
    {
        var recent = new MenuScreen("Recent ROMs");
        foreach (string path in _settings.RecentRoms)
        {
            string p = path;
            recent.Items.Add(new MenuItem
            {
                Label = Path.GetFileName(p),
                Hint = File.Exists(p) ? p : $"Missing: {p}",
                Enabled = () => File.Exists(p),
                Activate = () =>
                {
                    if (LoadRom(p)) _menu.CloseAll();
                },
            });
        }
        recent.Items.Add(new MenuItem
        {
            Label = "Clear list",
            Activate = () =>
            {
                _settings.RecentRoms.Clear();
                _settings.Save();
                _menu.Pop();
            },
        });
        return recent;
    }

    private MenuScreen CreateSettingsMenu()
    {
        var settings = new MenuScreen("Settings") { Closing = () => _settings.Save() };

        settings.Items.Add(new MenuItem
        {
            Label = "Hardware model",
            Value = () => _modelOverridden ? $"{HardwareModels.Parse(_modelOverride)?.ShortName ?? "Auto"} (cmd line)" : HardwareModels.Describe(_settings.Model),
            Hint = "Applies to Game Boy games when a ROM is loaded or reset. Auto: CGB for color games, SGB for SGB games, else DMG",
            Adjust = d =>
            {
                string[] choices = HardwareModels.Choices;
                int index = Array.IndexOf(choices, _settings.Model.ToLowerInvariant());
                _settings.Model = choices[(Math.Max(index, 0) + d + choices.Length) % choices.Length];
                _modelOverridden = false;
            },
        });
        settings.Items.Add(new MenuItem
        {
            Label = "DMG palette",
            Value = () => EffectivePaletteName,
            Hint = "Colors used for original (monochrome) Game Boy games",
            Adjust = d =>
            {
                int index = Array.FindIndex(DmgPalettes.All, p => p.Name.Equals(EffectivePaletteName, StringComparison.OrdinalIgnoreCase));
                _settings.DmgPalette = DmgPalettes.All[(Math.Max(index, 0) + d + DmgPalettes.All.Length) % DmgPalettes.All.Length].Name;
                _paletteOverride = null;
                ApplyPalette();
            },
        });
        settings.Items.Add(new MenuItem
        {
            Label = "SGB border",
            Value = () => EffectiveBorder ? "On" : "Off",
            Hint = "Show the Super Game Boy frame around the screen (Game Boy games)",
            Adjust = _ => SetBorder(!EffectiveBorder),
        });
        settings.Items.Add(new MenuItem
        {
            Label = "GBA BIOS",
            Value = () => EffectiveBiosPath is { } bios ? Path.GetFileName(bios) + (_biosOverride is not null ? " (cmd line)" : "") : "Built-in",
            Hint = "Optional Game Boy Advance BIOS file (16 KB) to boot GBA games with, when one is loaded or reset. Built-in needs no file",
            Activate = () => _menu.Push(CreateBiosMenu()),
        });
        settings.Items.Add(new MenuItem
        {
            Label = "Window scale",
            Value = () => $"{EffectiveScale}x",
            Adjust = d =>
            {
                _settings.WindowScale = Math.Clamp(EffectiveScale + d, 1, 8);
                _scaleOverride = null;
                FitWindow();
            },
        });
        settings.Items.Add(new MenuItem
        {
            Label = "Fullscreen",
            Value = () => Raylib.IsWindowState(ConfigFlags.BorderlessWindowMode) ? "On" : "Off",
            Adjust = _ => ToggleFullscreen(),
        });
        settings.Items.Add(new MenuItem
        {
            Label = "Volume",
            Value = () => EffectiveVolume == 0 ? "Muted" : $"{EffectiveVolume}%",
            Enabled = () => AudioOutput.Enabled,
            Adjust = d =>
            {
                _settings.Volume = Math.Clamp(EffectiveVolume + d * 10, 0, 100);
                _muteOverride = false;
                UpdateAudioState();
            },
        });
        settings.Items.Add(new MenuItem
        {
            Label = "Fast-forward speed",
            Value = () => $"{_settings.FastForwardSpeed}x",
            Adjust = d => _settings.FastForwardSpeed = Math.Clamp(_settings.FastForwardSpeed + d, 2, 10),
        });
        settings.Items.Add(new MenuItem
        {
            Label = "Auto resume",
            Value = () => _settings.AutoResume ? "On" : "Off",
            Hint = "Keep the game's state when it closes, and offer to continue from there when it opens again",
            Adjust = _ => _settings.AutoResume = !_settings.AutoResume,
        });
        settings.Items.Add(new MenuItem
        {
            Label = "Video effects...",
            Hint = "Scanlines, LCD grid, CRT, smoothing, frame blending, color correction",
            Activate = () => _menu.Push(CreateVideoMenu()),
        });
        settings.Items.Add(new MenuItem
        {
            Label = "Controls...",
            Hint = "Remap keyboard keys and gamepad buttons",
            Activate = () => _menu.Push(new ControlsScreen(_settings, _input, ShowMessage)),
        });
        settings.Items.Add(new MenuItem
        {
            Label = "Controllers...",
            Hint = "Players, rumble, stick sensitivity, and setup for unrecognized controllers",
            Activate = () => _menu.Push(new ControllersScreen(_settings, _input, _menu, ShowMessage)),
        });
        settings.Items.Add(new MenuItem
        {
            Label = "Restore defaults",
            Hint = "Reset every setting and control (keeps the recent ROM list)",
            Activate = () =>
            {
                bool fullscreen = Raylib.IsWindowState(ConfigFlags.BorderlessWindowMode);
                _settings.RestoreDefaults();
                _modelOverridden = false;
                _paletteOverride = null;
                _scaleOverride = null;
                _muteOverride = false;
                _biosOverride = null;
                if (fullscreen) Raylib.ToggleBorderlessWindowed();
                if (_fullscreenOverride is not null) _fullscreenOverride = false;
                ApplyPalette();
                SetBorder(_settings.SgbBorder);
                FitWindow();
                UpdateAudioState();
                _settings.Save();
                ShowMessage("Settings restored to defaults");
            },
        });
        return settings;
    }

    private MenuScreen CreateBiosMenu()
    {
        var bios = new MenuScreen("GBA BIOS") { Closing = () => _settings.Save() };
        bios.Items.Add(new MenuItem
        {
            Label = "Choose file...",
            Hint = "A 16 KB dump of the Game Boy Advance BIOS (often gba_bios.bin); it shows the BIOS intro",
            Activate = () =>
            {
                string? start = EffectiveBiosPath is { } current ? Path.GetDirectoryName(Path.GetFullPath(current)) : _settings.LastRomDirectory;
                _menu.Push(new FileBrowserScreen(start, ChooseBios, "Choose GBA BIOS", everyFile: true));
            },
        });
        bios.Items.Add(new MenuItem
        {
            Label = "Use the built-in BIOS",
            Hint = "AcidBoy's own BIOS: no file needed, games start at once",
            Enabled = () => EffectiveBiosPath is not null,
            Activate = () =>
            {
                _settings.GbaBiosPath = null;
                _biosOverride = null;
                _settings.Save();
                ShowMessage("GBA BIOS: built-in (from the next GBA game or reset)");
                _menu.Pop();
            },
        });
        return bios;
    }

    /// <summary>Keeps a chosen BIOS file if it has the right size; otherwise says why and keeps the old setting.</summary>
    private void ChooseBios(string path)
    {
        if (GbaBiosFile.Validate(path) is { } error)
        {
            ShowMessage(error);
            return;
        }
        _settings.GbaBiosPath = Path.GetFullPath(path);
        _biosOverride = null;
        _biosWarnedFor = null;
        _settings.Save();
        ShowMessage($"GBA BIOS: {Path.GetFileName(path)} (from the next GBA game or reset)");
        _menu.Pop(); // the file browser
        _menu.Pop(); // the BIOS menu
    }

    // ------------------------------------------------------------------ save states

    /// <summary>Any link is plugged in (or an online match is on): save states are off then.</summary>
    private bool StatesLinked => _net is not null || _partner is not null || _onlineMatch is not null;

    private void SaveStateSlot(int slot) => ShowMessage(_states.Save(slot, StatesLinked).Message);

    private void LoadStateSlot(int slot) =>
        FinishStateLoad(_states.Load(slot, StatesLinked, ResetAfterFailedLoad));

    private void LoadStateFile(string path) =>
        FinishStateLoad(_states.LoadFile(path, StatesLinked, ResetAfterFailedLoad));

    /// <summary>The core refused a state partway and it couldn't be put back: start the game over (no battery write).</summary>
    private void ResetAfterFailedLoad()
    {
        _session!.Reset(CreateEmulatorOptions());
        OnEmulatorCreated(_session.Emulator);
    }

    /// <summary>After a load: the loaded picture at once, no sound left from before, and the game running.</summary>
    private void FinishStateLoad((bool Applied, string Message) result)
    {
        if (result.Applied && _session is { } session)
        {
            IEmulator emulator = session.Emulator;
            ApplyDisplayOptions(emulator);
            bool resized = emulator.FrameWidth != _view.Width || emulator.FrameHeight != _view.Height;
            _view.Show(emulator, CurrentTextureFilter);
            if (resized) FitWindow();
            emulator.Audio.DiscardSamples();
            AudioOutput.Clear();
            _paused = false;
            UpdateAudioState();
        }
        ShowMessage(result.Message);
    }

    /// <summary>Writes the auto state of the game being closed (Auto resume), unless its resume question is unanswered.</summary>
    private void WriteAutoState()
    {
        if (_session is null || _resumeUnanswered) return;
        _states.WriteAuto(StatesLinked);
    }

    /// <summary>Asks once, after a game opens with an auto state, whether to continue from it.</summary>
    private void OfferResume()
    {
        if (!_resumeUnanswered || _resumeAsked) return;
        _resumeAsked = true;
        if (_states.ResumeOffer(StatesLinked) is not { } header)
        {
            _resumeUnanswered = false;
            return;
        }
        var asked = _session;
        var screen = new StateSlotsScreen($"Resume {asked?.DisplayName}?", _ => header, _states.Describe)
        {
            // Esc starts fresh. A game dropped on the window meanwhile has its own question: leave it.
            Closing = () =>
            {
                if (_session == asked) _resumeUnanswered = false;
            },
        };
        screen.Items.Add(new MenuItem
        {
            Label = "Resume where you left off",
            Value = () => _states.Describe(header.SavedAt),
            Hint = "Continue from the state saved when the game last closed",
            Activate = () =>
            {
                _resumeUnanswered = false;
                _menu.CloseAll();
                LoadStateSlot(SaveStateStore.AutoSlot);
            },
        });
        screen.Items.Add(new MenuItem
        {
            Label = "Start fresh",
            Hint = "The automatic state is kept until the game closes again",
            Activate = _menu.CloseAll,
        });
        OpenMenu(screen);
    }

    /// <summary>The slot list: save into 1-9, or load the auto state or 1-9.</summary>
    private MenuScreen CreateStateMenu(bool save)
    {
        IReadOnlyList<SaveStateSlot> slots = _states.Store?.List() ?? [];
        var shown = save ? slots.Where(s => s.Slot != SaveStateStore.AutoSlot).ToList() : slots.ToList();
        var screen = new StateSlotsScreen(save ? "Save state" : "Load state", index => shown[index].Header, _states.Describe);
        foreach (var entry in shown)
        {
            int slot = entry.Slot;
            screen.Items.Add(new MenuItem
            {
                Label = slot == SaveStateStore.AutoSlot ? "Auto" : $"Slot {slot}",
                Value = () => entry.Header is { } header ? _states.Describe(header.SavedAt) : "Empty",
                Hint = slot == SaveStateStore.AutoSlot ? "Saved when the game last closed"
                    : save ? (entry.Header is null ? "Save here" : "Save here, replacing this state") : null,
                Enabled = () => save || entry.Header is not null,
                Activate = () =>
                {
                    if (slot != SaveStateStore.AutoSlot) _settings.StateSlot = slot;
                    _menu.CloseAll();
                    if (save) SaveStateSlot(slot);
                    else LoadStateSlot(slot);
                },
            });
        }
        int current = shown.FindIndex(s => s.Slot == _settings.StateSlot);
        screen.Selected = Math.Max(current, 0);
        if (!save && shown.Count > 0 && !screen.Items[screen.Selected].IsEnabled)
            screen.Selected = Math.Max(shown.FindIndex(s => s.Header is not null), 0);
        return screen;
    }

    /// <summary>Export: the filled slots, then a folder (the last one used, or Documents).</summary>
    private MenuScreen CreateExportMenu()
    {
        var shown = (_states.Store?.List() ?? []).ToList();
        var screen = new StateSlotsScreen("Export state", index => shown[index].Header, _states.Describe);
        foreach (var entry in shown)
        {
            int slot = entry.Slot;
            screen.Items.Add(new MenuItem
            {
                Label = slot == SaveStateStore.AutoSlot ? "Auto" : $"Slot {slot}",
                Value = () => entry.Header is { } header ? _states.Describe(header.SavedAt) : "Empty",
                Hint = entry.Header is null ? null : "Choose the folder to copy it to",
                Enabled = () => entry.Header is not null,
                Activate = () => _menu.Push(FileBrowserScreen.ChooseFolder(_states.ExportFolder(), folder =>
                {
                    _menu.CloseAll();
                    var (exported, message) = _states.Export(slot, folder);
                    if (exported) _settings.Save();
                    _toasts.Show(message, 8);
                }, $"Export {(slot == SaveStateStore.AutoSlot ? "the auto state" : $"slot {slot}")} to")),
            });
        }
        screen.Selected = Math.Max(shown.FindIndex(s => s.Header is not null), 0);
        return screen;
    }

    /// <summary>Import: checks the file, then asks for a slot (1-9), warning before one is replaced. Doesn't load it.</summary>
    private void OfferImport(string path)
    {
        var (imported, problem) = _states.CheckImport(path, StatesLinked);
        if (imported is null)
        {
            _toasts.Show(problem, 8);
            return;
        }
        var shown = (_states.Store?.List() ?? []).Where(s => s.Slot != SaveStateStore.AutoSlot).ToList();
        var screen = new StateSlotsScreen($"Import {Path.GetFileName(path)} into", index => shown[index].Header, _states.Describe);
        foreach (var entry in shown)
        {
            int slot = entry.Slot;
            screen.Items.Add(new MenuItem
            {
                Label = $"Slot {slot}",
                Value = () => entry.Header is { } header ? _states.Describe(header.SavedAt) : "Empty",
                Hint = entry.Header is null ? $"Import the state saved {_states.Describe(imported.SavedAt)} here"
                    : "Import here, replacing this state",
                Activate = () =>
                {
                    if (entry.Header is null) ImportInto(path, slot);
                    else _menu.Push(ConfirmReplace(path, slot, entry.Header));
                },
            });
        }
        int empty = shown.FindIndex(s => s.Header is null);
        screen.Selected = empty >= 0 ? empty : 0;
        OpenMenu(screen);
    }

    private MenuScreen ConfirmReplace(string path, int slot, SaveStateHeader old)
    {
        var confirm = new MenuScreen($"Replace slot {slot}?");
        confirm.Items.Add(new MenuItem
        {
            Label = "Replace it",
            Hint = $"The state saved {_states.Describe(old.SavedAt)} in slot {slot} is lost",
            Activate = () => ImportInto(path, slot),
        });
        confirm.Items.Add(new MenuItem { Label = "Cancel", Activate = _menu.Pop });
        confirm.Selected = 1;
        return confirm;
    }

    private void ImportInto(string path, int slot)
    {
        _menu.CloseAll();
        var (imported, message) = _states.Import(path, slot, StatesLinked);
        if (imported)
        {
            _settings.StateSlot = slot; // the load hotkey loads it now
            _settings.Save();
            message += $" ({KeyName(InputAction.LoadState)} loads it)";
        }
        _toasts.Show(message, 8);
    }

    // ------------------------------------------------------------------ link cable

    private string LinkTitle => _session?.DisplayName ?? "(no game)";

    private string LinkStatus()
    {
        if (_partner is { } partner) return $"Linked with {partner.DisplayName} in this window (F2 switches game)";
        if (_net is not { } net) return "Not connected";
        return net.State switch
        {
            LinkState.Connected => $"Linked with {net.PeerTitle ?? "the other player"} ({net.Description.ToLowerInvariant()})"
                + (LinkModeText.For(net) is { } mode ? $"; {mode}" : ""),
            LinkState.Connecting when net.IsHost =>
                $"Waiting for a player on port {net.Port}" + (_localAddresses is { Count: > 0 } ips ? $"  (this PC: {string.Join(", ", ips)})" : ""),
            LinkState.Connecting => net.Description + "...",
            _ => "Not connected",
        };
    }

    private IReadOnlyList<string>? _localAddresses;

    private MenuScreen CreateLinkMenu()
    {
        _localAddresses = NetworkLink.LocalAddresses();
        var link = new MenuScreen("Link cable") { Status = LinkStatus, Closing = () => _settings.Save() };
        bool Idle() => _net is null && _partner is null;
        string Invariant(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

        link.Items.Add(new MenuItem
        {
            Label = "Two games in this window...",
            Hint = "Pick the second game, for the same console; both run side by side (the same ROM uses a second save, .2.sav)",
            Enabled = () => Idle() && _session is not null,
            Activate = () =>
            {
                string? start = _session?.RomPath is { } rom ? Path.GetDirectoryName(Path.GetFullPath(rom)) : _settings.LastRomDirectory;
                _menu.Push(new FileBrowserScreen(start, path =>
                {
                    if (StartLocalLink(path)) _menu.CloseAll();
                }));
            },
        });
        link.Items.Add(new MenuItem
        {
            Label = "Host network game",
            Value = () => $"port {Invariant(_settings.LinkPort)}",
            Hint = "Wait for the other player to join (allow AcidBoy through the firewall if asked)",
            Enabled = Idle,
            Activate = () => StartHost(_settings.LinkPort),
        });
        link.Items.Add(new MenuItem
        {
            Label = "Find games on this network...",
            Hint = "Lists players hosting on your local network (phones included)",
            Enabled = Idle,
            Activate = () => _menu.Push(CreateFindGamesMenu()),
        });
        link.Items.Add(new MenuItem
        {
            Label = "Join network game...",
            Value = () => _settings.LinkAddress,
            Hint = "Connect to a player who is hosting",
            Enabled = Idle,
            Activate = () => _menu.Push(new TextInputScreen("Join network game", "Address", _settings.LinkAddress,
                "The host's IP address or name, optionally with :port", address =>
                {
                    try
                    {
                        NetworkLink.ParseAddress(address);
                    }
                    catch (FormatException ex)
                    {
                        return ex.Message;
                    }
                    _settings.LinkAddress = address;
                    StartJoin(address);
                    return null;
                })),
        });
        link.Items.Add(new MenuItem
        {
            Label = "Host port",
            Value = () => Invariant(_settings.LinkPort),
            Enabled = Idle,
            Activate = () => _menu.Push(new TextInputScreen("Host port", "Port", Invariant(_settings.LinkPort),
                $"TCP port to listen on (default {NetworkLink.DefaultPort})", text =>
                {
                    if (!int.TryParse(text, out int port) || port is < 1 or > 65535) return "Enter a number from 1 to 65535";
                    _settings.LinkPort = port;
                    return null;
                }, maxLength: 5)),
        });
        link.Items.Add(new MenuItem
        {
            Label = "Network sync",
            Value = () => _settings.LinkInternetSync ? "Internet (loose)" : "LAN (tight)",
            Hint = "Tight keeps both consoles closest; loose tolerates internet latency but some games may desync",
            Adjust = _ =>
            {
                _settings.LinkInternetSync = !_settings.LinkInternetSync;
                _net?.MaxLead = LinkMaxLead;
            },
        });
        link.Items.Add(new MenuItem
        {
            Label = "Network link",
            Value = () => _settings.FastNetworkLink ? "Fast when possible" : "Classic only",
            Hint = "Fast: when both players run the same game, both copies run on each side and only buttons travel, with a little input delay. "
                + "Applies to the next link",
            Enabled = Idle,
            Adjust = _ => _settings.FastNetworkLink = !_settings.FastNetworkLink,
        });
        link.Items.Add(new MenuItem
        {
            Label = "Disconnect",
            Enabled = () => !Idle(),
            Activate = () =>
            {
                CloseLinks();
                ShowMessage("Link cable unplugged");
            },
        });
        return link;
    }

    // LAN discovery: the search runs on a background task and bumps the version when it is done.
    private LinkDiscoveryResponder? _discovery;
    private volatile IReadOnlyList<DiscoveredHost>? _found;
    private volatile bool _searching;
    private int _foundVersion;

    private MenuScreen CreateFindGamesMenu() =>
        new LiveMenuScreen("Find games on this network", () => Volatile.Read(ref _foundVersion), items =>
        {
            if (_searching)
                items.Add(new MenuItem { Label = "Searching...", Enabled = () => false });
            else if (_found is { Count: > 0 } found)
                foreach (var host in found)
                    items.Add(new MenuItem
                    {
                        Label = host.Title,
                        Value = () => host.SameRom ? $"{host.Endpoint}  (same game)" : host.Endpoint,
                        Hint = "Join this player",
                        Enabled = () => _net is null && _partner is null,
                        Activate = () =>
                        {
                            _settings.LinkAddress = host.Endpoint;
                            StartJoin(host.Endpoint);
                            _menu.CloseAll();
                        },
                    });
            else
                items.Add(new MenuItem
                {
                    Label = "No games found",
                    Hint = "The other player must be hosting on the same network; you can still join by address",
                    Enabled = () => false,
                });
            items.Add(new MenuItem { Label = "Search again", Enabled = () => !_searching, Activate = SearchLan });
        }) { Shown = SearchLan };

    private void SearchLan()
    {
        if (_searching) return;
        _searching = true;
        Interlocked.Increment(ref _foundVersion);
        byte[]? romHash = _session?.RomSha1;
        _ = Task.Run(async () =>
        {
            IReadOnlyList<DiscoveredHost> found;
            try
            {
                found = await LinkDiscovery.SearchAsync(TimeSpan.FromSeconds(1.5), romHash);
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException)
            {
                found = [];
            }
            _found = found;
            _searching = false;
            Interlocked.Increment(ref _foundVersion);
        });
    }

    /// <summary>Lets players on the LAN find this host until somebody joins.</summary>
    private void StartDiscoveryResponder(NetworkLink link)
    {
        StopDiscoveryResponder();
        try
        {
            _discovery = LinkDiscovery.Respond(link.Port, LinkTitle, _session?.RomSha1);
        }
        catch (SocketException ex)
        {
            LogLink($"LAN discovery unavailable: {ex.Message}"); // joining by address still works
        }
    }

    private void StopDiscoveryResponder()
    {
        _discovery?.Dispose();
        _discovery = null;
    }

    /// <summary>Online matches always cross the internet, so they get the loose setting.</summary>
    private long LinkMaxLead => LinkStepping.MaxLead(internet: _settings.LinkInternetSync || _onlineMatch is not null,
        (_session?.Emulator as ILinkPort)?.CyclesPerFrame ?? Ppu.DotsPerFrame);

    /// <summary>The running game's console, or null when no game is loaded.</summary>
    private ConsoleFamily? CurrentFamily => _session?.Emulator.Family;

    /// <summary>The link cable (in this window, host and join): Game Boy and Game Boy Advance games (<see cref="LinkRules"/>).</summary>
    private bool LinkAllowed => LinkRules.CableAllowed(CurrentFamily);

    private const string LinkGameBoyOnly = "This game's console has no link cable";

    private bool StartLocalLink(string path)
    {
        if (_session is null) return false;
        if (!LinkAllowed)
        {
            ShowMessage(LinkGameBoyOnly);
            return false;
        }
        CloseLinks();
        try
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            bool sameRom = _session.RomPath is { } current && string.Equals(Path.GetFullPath(path), Path.GetFullPath(current), comparison);
            var partner = new EmulatorSession(path, CreateEmulatorOptions(), sameRom ? ".2.sav" : ".sav");
            if (LinkRules.PartnerProblem(_session.Emulator.Family, partner.Emulator.Family) is { } problem)
            {
                ShowMessage(problem);
                return false;
            }
            _partner = partner;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
        {
            ShowMessage($"Could not load the second game: {ex.Message}");
            return false;
        }

        ApplyDisplayOptions(_partner.Emulator);
        _partnerView.Show(_partner.Emulator, CurrentTextureFilter);
        _focusOnPartner = false;
        RelinkLocal();
        FitWindow();
        ShowMessage($"Linked with {_partner.DisplayName} (F2 switches game)");
        return true;
    }

    /// <summary>Re-plugs the cable between the two local games (after a reset or a new game).</summary>
    private void RelinkLocal()
    {
        _localLink?.Disconnect();
        _localLink = _session?.Emulator is ILinkPort left && _partner?.Emulator is ILinkPort right
                     && _session.Emulator.Family == _partner.Emulator.Family
            ? new LocalLink(left, right)
            : null;
    }

    private void StartHost(int port)
    {
        if (!LinkAllowed)
        {
            ShowMessage(LinkGameBoyOnly);
            return;
        }
        CloseLinks();
        try
        {
            var link = NetworkLink.Host(port, LinkTitle, romHash: _session?.RomSha1, family: _session?.Emulator.Family);
            SetUpNetworkLink(link);
            StartDiscoveryResponder(link);
            ShowMessage($"Waiting for a player on port {port}");
        }
        catch (SocketException ex)
        {
            ShowMessage($"Could not host on port {port}: {ex.Message}");
        }
    }

    private void StartJoin(string address)
    {
        if (!LinkAllowed)
        {
            ShowMessage(LinkGameBoyOnly);
            return;
        }
        CloseLinks();
        try
        {
            SetUpNetworkLink(NetworkLink.Join(address, LinkTitle, _session?.RomSha1, _session?.Emulator.Family));
            ShowMessage($"Connecting to {address}...");
        }
        catch (FormatException ex)
        {
            ShowMessage(ex.Message);
        }
    }

    private void SetUpNetworkLink(NetworkLink link)
    {
        _net = link;
        _netAnnounced = false;
        link.AllowMirroring = _settings.FastNetworkLink;
        // The hidden copy of the partner's console in a mirrored link: this game again, never writing a file.
        link.MirrorPartnerFactory = () => _session?.CreateCopy() ?? throw new StateException("No game is loaded");
        link.MaxLead = LinkMaxLead;
        LogLink($"starting: {link.Description}");
        link.Closed += closed =>
        {
            if (closed != _net) return;
            string partner = PartnerName;
            string message = closed.Error is { } error ? $"Link cable: {error}"
                : _netAnnounced ? $"{partner} unplugged the link cable" : "Link closed";
            LogLink($"closed: {closed.Error ?? (_netAnnounced ? "partner said goodbye" : "closed before linking")}");
            closed.Dispose();
            _net = null;
            _stalledSince = -1;
            EndOnlineMatch();
            // A direct host keeps hosting after its guest leaves, so the guest (or someone else) can join again.
            // Online links and joined links have no port of their own (Port 0) and end here.
            if (closed.IsHost && closed.Port > 0 && _netAnnounced)
            {
                StartHost(closed.Port);
                message += $"; still hosting on port {closed.Port}";
            }
            ShowMessage(message);
            _toasts.Show(message, 8); // stays visible longer than the corner message
        };
        link.Attach(_session?.Emulator as ILinkPort);
    }

    /// <summary>Applies network messages; runs every frame, even while paused or in the menu.</summary>
    private void PollNetworkLink()
    {
        _net?.SetActivity(_session is null ? LinkActivity.NoGame : _menu.IsOpen ? LinkActivity.InMenu
            : _paused ? LinkActivity.Paused : LinkActivity.Running);
        _net?.Poll();
        if (_discovery is not null && _net is not { State: LinkState.Connecting }) StopDiscoveryResponder();
        if (_net is not { } net) return;
        if (net.PeerTitle is { } peer && !_netAnnounced)
        {
            _netAnnounced = true;
            ShowMessage($"Linked with {PartnerName} ({peer})");
            LogLink($"linked with {PartnerName} playing {peer}");
        }
        if (net.PeerLagging != _loggedLag)
        {
            _loggedLag = net.PeerLagging;
            LogLink(_loggedLag ? "partner stopped answering" : "partner answering again");
        }
    }

    private bool _loggedLag;

    /// <summary>Who is on the other end: the online opponent's name, else their game.</summary>
    private string PartnerName => _onlineMatch?.Opponent.DisplayName ?? _net?.PeerTitle ?? "The other player";

    /// <summary>Link events go to the console so a dropped link can be diagnosed afterwards.</summary>
    private static void LogLink(string text) =>
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] link: {text}");

    /// <summary>Why the game is waiting, when it waits on the network partner (null if it is not).</summary>
    private string? LinkWaitText()
    {
        if (_net is not { State: LinkState.Connected } net || _menu.IsOpen) return null;
        string partner = PartnerName;
        if (net.PeerLagging) return $"{partner} is not responding ({(int)net.Silence.TotalSeconds}s)...";
        if (_stalledSince < 0 || Raylib.GetTime() - _stalledSince <= 0.5) return null;
        return net.PeerActivity switch
        {
            LinkActivity.InMenu => $"{partner} is in the menu; waiting...",
            LinkActivity.Paused => $"{partner} paused the game; waiting...",
            LinkActivity.NoGame => $"{partner} has no game loaded",
            _ => $"Waiting for {partner}...",
        };
    }

    /// <summary>A small, permanent "linked" indicator in the bottom-right corner.</summary>
    private void DrawLinkIndicator()
    {
        if (_net is not { } net || _menu.IsOpen) return;
        (string text, Color dot) = net.State switch
        {
            LinkState.Connected when net.PeerLagging => ($"{PartnerName}: no answer", new Color(240, 90, 80, 255)),
            LinkState.Connected when net.PeerTitle is not null =>
                ($"Linked: {PartnerName}" + (LinkModeText.For(net) is { } mode ? $" ({mode})" : ""), new Color(90, 220, 120, 255)),
            _ => ("Connecting link...", new Color(240, 200, 80, 255)),
        };
        int width = UiText.Measure(text, 14) + 30;
        int x = Raylib.GetRenderWidth() - width - 8, y = Raylib.GetRenderHeight() - 30;
        Raylib.DrawRectangleRounded(new Rectangle(x, y, width, 22), 0.5f, 6, new Color(0, 0, 0, 150));
        Raylib.DrawCircle(x + 12, y + 11, 4, dot);
        UiText.Draw(text, x + 22, y + 4, 14, new Color(230, 230, 235, 220));
    }

    /// <summary>For the Online menu: the current link, or null when unplugged.</summary>
    private string? CurrentLinkText() => _net switch
    {
        { State: LinkState.Connected, PeerTitle: not null } => $"Linked with {PartnerName}",
        not null => "Link cable connecting...",
        _ => null,
    };

    /// <summary>Unplugs the cable: closes the network connection or the second local game.</summary>
    private void CloseLinks()
    {
        StopDiscoveryResponder();
        if (_net is { } net)
        {
            _net = null;
            net.Dispose();
            _stalledSince = -1;
        }
        EndOnlineMatch();
        if (_partner is { } partner)
        {
            partner.SaveIfDirty(force: true);
            _localLink?.Disconnect();
            _localLink = null;
            _partner = null;
            _focusOnPartner = false;
            _partnerView.Dispose();
            FitWindow();
        }
    }

    // ------------------------------------------------------------------ online

    /// <summary>The game shown to the lobby (its SHA-1 lets GBA players find the same game).</summary>
    private GameInfo? CurrentGame =>
        _session is null ? null : new GameInfo(_session.DisplayName, Convert.ToHexStringLower(_session.RomSha1));

    private void SetUpOnline()
    {
        // --server picks a server for this run. If it is one of the saved servers, its sign-in is
        // used and kept up to date; otherwise nothing about it is saved.
        bool overridden = _options.Server is not null;
        var saved = _options.Server is { } chosen ? _settings.FindServer(chosen) : _settings.CurrentServer;
        _online = new OnlineClient(_options.Server ?? (saved is not null ? new Uri(saved.Url) : null));
        _onlineMenus = new OnlineMenus(_online, _menu, _settings, overridden, ShowMessage, () =>
        {
            _menu.CloseAll();
            OpenChat();
        }, CurrentLinkText, () =>
        {
            CloseLinks();
            ShowMessage("Link cable unplugged");
        }, theirs => LinkRules.OnlineGameProblem(CurrentFamily, CurrentGame?.Sha1, theirs));
        _chat = new ChatOverlay(_online, () => KeyName(InputAction.Chat));
        _online.Message += message => _toasts.Show(message);
        _online.RefreshTokenChanged += (server, token) =>
        {
            if (_settings.FindServer(server) is not { } entry) return; // a --server run's unsaved server
            entry.RefreshToken = token is null ? null : SecretProtector.Protect(token);
            _settings.Save();
        };
        // Challenges and invites are answered from a notification (Y / N) without leaving the game;
        // they are also listed under Online in the menu.
        _online.ChallengeReceived += challenge =>
        {
            string game = challenge.FromGame?.Title is { Length: > 0 } title ? $" ({title})" : "";
            if (LinkRules.OnlineGameProblem(CurrentFamily, CurrentGame?.Sha1, challenge.FromGame) is { } problem)
            {
                // A GBA game links online only with the same game: declined at once rather than left to fail.
                _online.RespondToChallenge(challenge, accept: false);
                _toasts.Show($"Declined {challenge.From.DisplayName}'s challenge{game}: {problem}", 8);
                return;
            }
            _toasts.ShowPrompt($"{challenge.From.DisplayName}{game} wants to link with you",
                () =>
                {
                    // The game may have changed since the challenge came.
                    string? problem = LinkRules.OnlineGameProblem(CurrentFamily, CurrentGame?.Sha1, challenge.FromGame);
                    if (problem is not null) _toasts.Show($"{problem}: declined", 6);
                    _online.RespondToChallenge(challenge, accept: problem is null);
                },
                () => _online.RespondToChallenge(challenge, accept: false),
                () => _online.IncomingChallenges.Any(c => c.ChallengeId == challenge.ChallengeId),
                LobbyLimits.ChallengeTimeout.TotalSeconds);
        };
        _online.RoomInviteReceived += invite =>
            _toasts.ShowPrompt($"{invite.From.DisplayName} invites you to {invite.RoomName}",
                () => _onlineMenus.JoinRoom(invite.InviteCode, null), () => { }, () => true, 30);
        _online.MatchReady += StartOnlineMatch;
        _online.SetGame(CurrentGame);
        if (SecretProtector.Unprotect(saved?.RefreshToken) is { } refresh)
            _online.Resume(refresh);
    }

    /// <summary>Both players accepted: plug the cable into the server's relay.</summary>
    private void StartOnlineMatch(MatchReadyDto ready)
    {
        if (_net is not null) LogLink("replaced by a new online match");
        CloseLinks();
        _onlineMatch = ready;
        _resultSequence = 0;
        _resultTracker = _session is { } session ? GameResultTrackers.For(session.Media, ready.IsHost) : null;
        var link = NetworkLink.Connect(ct => _online.OpenRelayAsync(ready, ct), LinkTitle, _session?.RomSha1, ready.IsHost,
            $"Online with {ready.Opponent.DisplayName}", _session?.Emulator.Family);
        // A classic GBA link would crawl through the relay: online GBA links are always mirrored (Game Boy links ignore it).
        link.RequireMirroring = true;
        SetUpNetworkLink(link);
        _menu.CloseAll();
        ShowMessage($"Connecting the link cable to {ready.Opponent.DisplayName}...");
    }

    private void OpenChat()
    {
        if (!_chat.CanOpen)
        {
            _toasts.Show(_online.IsOnline ? "Join a channel or room to chat (Esc > Online)" : "Sign in to chat (Esc > Online)");
            return;
        }
        _chat.Open();
        _waitForInputRelease = true;
    }

    /// <summary>The first key bound to an action, for hints ("T: chat").</summary>
    private string KeyName(InputAction action) =>
        _settings.KeysFor(action) is [var key, ..] ? key.ToString() : "Esc > Online";

    private void EndOnlineMatch()
    {
        _onlineMatch = null;
        _resultTracker = null;
    }

    /// <summary>Reports trades and battles seen in the linked game to the match history.</summary>
    private void TrackGameResults(IEmulator emulator)
    {
        if (_resultTracker is not { } tracker || _onlineMatch is not { } match) return;
        tracker.Update(emulator);
        while (tracker.TryTake(out var kind, out string payload))
        {
            _online.ReportResult(match.MatchId, new ReportResultRequest(_resultSequence++, kind, payload));
            if (kind == ResultKind.Set && MatchResults.SetAnnouncement(payload, match.IsHost) is { } announcement)
                _toasts.Show(announcement, 8);
            else
                ShowMessage(MatchResults.Describe(kind, payload, match.IsHost));
        }
    }

    private MenuScreen CreateVideoMenu()
    {
        VideoFilter[] filters = Enum.GetValues<VideoFilter>();
        var video = new MenuScreen("Video effects") { Closing = () => _settings.Save() };

        video.Items.Add(new MenuItem
        {
            Label = "Filter",
            Value = () => EffectiveFilter.Describe(),
            Hint = !_effects.Available
                ? "Shader effects are unavailable on this GPU; only Smooth works"
                : "None, Scanlines, LCD grid, CRT or Smooth (bilinear)",
            Adjust = d =>
            {
                int index = Array.IndexOf(filters, EffectiveFilter);
                _settings.Filter = filters[(index + d + filters.Length) % filters.Length];
                _filterOverride = null;
                _view.SetFilter(CurrentTextureFilter);
                _partnerView.SetFilter(CurrentTextureFilter);
            },
        });
        video.Items.Add(new MenuItem
        {
            Label = "Effect strength",
            Value = () => $"{_settings.EffectStrength}%",
            Hint = "How strong scanlines, the LCD grid and the CRT look are",
            Enabled = () => EffectiveFilter.HasStrength(),
            Adjust = d => _settings.EffectStrength = Math.Clamp(_settings.EffectStrength + d * 10, 10, 100),
        });
        video.Items.Add(new MenuItem
        {
            Label = "Frame blending",
            Value = () => _settings.FrameBlending ? "On" : "Off",
            Hint = "Mix consecutive frames like the slow original LCD (fixes flickering transparency)",
            Adjust = _ =>
            {
                _settings.FrameBlending = !_settings.FrameBlending;
                _view.ResetBlending();
                _partnerView.ResetBlending();
            },
        });
        video.Items.Add(new MenuItem
        {
            Label = "Color correction",
            Value = () => _settings.ColorCorrection ? "On" : "Off",
            Hint = "Softer colors like the Game Boy Color and Game Boy Advance screens (color games only)",
            Enabled = () => _effects.Available,
            Adjust = _ => _settings.ColorCorrection = !_settings.ColorCorrection,
        });
        return video;
    }

    // ------------------------------------------------------------------ video

    /// <summary>(Re)creates the screen texture when the emulator's frame size changes (e.g. SGB border).</summary>
    /// <summary>
    /// Resizes a normal window to the picture (two pictures side by side in a local link) at the
    /// configured scale, shrinking it to fit the monitor.
    /// </summary>
    private void FitWindow()
    {
        if (Raylib.IsWindowFullscreen() || Raylib.IsWindowState(ConfigFlags.BorderlessWindowMode)) return;

        var native = _session?.Emulator.ScreenArea ?? new ScreenArea(0, 0, DefaultScreenWidth, DefaultScreenHeight);
        int frameWidth = Math.Max(_view.Width, native.Width);
        int frameHeight = Math.Max(_view.Height, native.Height);
        int gap = 0;
        if (_partner is not null)
        {
            frameWidth += _partnerView.Width;
            frameHeight = Math.Max(frameHeight, _partnerView.Height);
            gap = SplitGap;
        }

        int monitor = Raylib.GetCurrentMonitor();
        int maxWidth = (int)(Raylib.GetMonitorWidth(monitor) * 0.9);
        int maxHeight = (int)(Raylib.GetMonitorHeight(monitor) * 0.85);
        int scale = EffectiveScale;
        while (scale > 1 && maxWidth > 0 && maxHeight > 0 &&
               (frameWidth * scale + gap > maxWidth || frameHeight * scale > maxHeight))
            scale--;
        Raylib.SetWindowSize(frameWidth * scale + gap, frameHeight * scale);
    }

    private void Draw()
    {
        int width = Raylib.GetRenderWidth();
        int height = Raylib.GetRenderHeight();

        Raylib.BeginDrawing();
        Raylib.ClearBackground(new Color(16, 16, 20, 255));

        if (_session is null)
        {
            DrawCentered("AcidBoy", height / 2 - 50, 40, UiStyle.Title);
            DrawCentered("Press Ctrl+O to open a ROM, or Esc for the menu", height / 2 + 4, 18, UiStyle.Text);
            DrawCentered("You can also drop a .gb / .gbc / .gba file onto this window", height / 2 + 30, 16, UiStyle.Dim);
        }
        else if (_partner is { } partner)
        {
            float half = (width - SplitGap) / 2f;
            var left = DrawGame(_session, _view, new Rectangle(0, 0, half, height));
            var right = DrawGame(partner, _partnerView, new Rectangle(half + SplitGap, 0, half, height));
            Raylib.DrawRectangleLinesEx(_focusOnPartner ? right : left, 2, UiStyle.Highlight);
        }
        else
        {
            DrawGame(_session, _view, new Rectangle(0, 0, width, height));
        }

        if (!_menu.IsOpen) _chat.Draw();
        DrawLinkIndicator();
        _menu.Draw();
        _toasts.Draw();

        if (_message is not null && Raylib.GetTime() < _messageUntil)
        {
            int textWidth = UiText.Measure(_message, 16);
            Raylib.DrawRectangle(6, 6, textWidth + 12, 26, new Color(0, 0, 0, 200));
            UiText.Draw(_message, 12, 11, 16, Color.RayWhite);
        }
        else if (LinkWaitText() is { } waiting)
        {
            Raylib.DrawRectangle(6, 6, UiText.Measure(waiting, 16) + 12, 26, new Color(0, 0, 0, 200));
            UiText.Draw(waiting, 12, 11, 16, Color.RayWhite);
        }
        else if (_paused && !_menu.IsOpen)
        {
            Raylib.DrawRectangle(6, 6, 80, 26, new Color(0, 0, 0, 200));
            UiText.Draw("PAUSED", 12, 11, 16, Color.RayWhite);
        }

        Raylib.EndDrawing();
    }

    private Rectangle DrawGame(EmulatorSession session, GameView view, Rectangle area) =>
        view.Draw(area, _effects, EffectiveFilter, _settings.EffectStrength / 100f, VideoEffects.CorrectionFor(_settings.ColorCorrection, session.Emulator.ColorCorrection));

    private static void DrawCentered(string text, int y, int size, Color color)
    {
        int textWidth = UiText.Measure(text, size);
        UiText.Draw(text, (Raylib.GetRenderWidth() - textWidth) / 2, y, size, color);
    }

    private void ShowMessage(string message)
    {
        _message = message;
        _messageUntil = Raylib.GetTime() + 2.5;
    }
}
