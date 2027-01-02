using AcidBoy.Client;
using AcidBoy.Client.SaveStates;
using AcidBoy.Core;
using Button = AcidBoy.Core.Button;
using AcidBoy.Mobile.Game;
using AcidBoy.Mobile.Game.Link;
using AcidBoy.Mobile.Game.Online;
using AcidBoy.Online;
using AcidBoy.Mobile.Game.Skins;
using SkiaSharp;
using SkiaSharp.Views.Maui;
using SkiaSharp.Views.Maui.Controls;
using IosPage = Microsoft.Maui.Controls.PlatformConfiguration.iOSSpecific.Page;
using StatusBarHiddenMode = Microsoft.Maui.Controls.PlatformConfiguration.iOSSpecific.StatusBarHiddenMode;

namespace AcidBoy.Mobile.Pages;

/// <summary>
/// The game screen, the touch controls and the pause menu. With two games linked on the phone the screen splits: side
/// by side in landscape, stacked in portrait with the top half turned round for the player opposite. Each half has its
/// own picture and touch controls; tapping a picture plays that game's sound.
/// </summary>
public sealed class PlayPage : ContentPage
{
    private readonly GameEntry _game;
    private readonly EmulatorHost _host;
    private readonly IAudioSink? _audio;
    private readonly SKGLView _canvas; // GPU-backed: a full-screen CPU canvas uploads a bitmap every frame and drops below 60 fps
    private readonly LinkManager _link;
    private readonly TouchControls[] _controls = [new(), new()]; // one per player; the second only with two linked games
    private readonly ScreenEffects _effects = new();
    private readonly Dictionary<long, SKPoint> _touches = [];
    private readonly Dictionary<long, int> _touchPlayer = []; // the player whose half a touch started in
    private readonly IDispatcherTimer _timer;
    private readonly Grid _pauseMenu;
    private readonly Label _linkStatus = Theme.Text("", 13, soft: true);
    private readonly SaveStateStore _states;
    private readonly Label _statesNote = Theme.Text("", 13, soft: true); // why the state buttons are off
    private Microsoft.Maui.Controls.Button? _saveStateButton, _loadStateButton;
    private bool _resumePending; // load the auto state before the first frame
    private bool _stateBusy; // the auto state is loading: the game waits for it
    private Microsoft.Maui.Controls.Button? _directionsButton;
    private Microsoft.Maui.Controls.Button? _skinButton;
    private LoadedSkin? _skin; // null: the app's own look
    private string? _skinId; // the skin being shown or loaded
    private bool _skinReady; // the first skin has loaded: until then nothing is drawn, so the default doesn't flash
    private readonly List<LoadedSkin> _retiredSkins = []; // replaced skins, disposed on the drawing thread once it's done with them
    private uint[] _frame = [];
    private uint[] _partnerFrame = [];
    private long _drawnVersion = -1;
    private readonly int[] _touchButtons = new int[EmulatorHost.MaxPlayers];
    private string? _waitText;
    private string? _announcement; // an online match result, shown in the banner for a while
    private long _announcementUntil;
    private long _stalledSince = -1; // Stopwatch timestamp, -1 while the network partner keeps up
    private int _ticks;
    private bool _rumbling;
    private bool _closed;
    private long? _fastForwardTouch; // the touch holding the fast-forward button
    private bool _fastForwarding;
    private bool _fastForwardLocked; // double-tapped on: runs fast without holding, until double-tapped again
    private long _lastFastForwardTap = -1; // Stopwatch timestamp of the last press, for spotting a double tap
    private static readonly TimeSpan DoubleTapTime = TimeSpan.FromMilliseconds(300);
    private readonly System.Diagnostics.Stopwatch _played = new(); // runs while the game does, for the library's play time
    private int _frameWidth, _frameHeight;
    private ScreenArea? _frameArea; // the game's part of the last frame drawn, for the cover screenshot
    // Settings read once per ApplySettings, not every frame.
    private int _fastForwardSpeed = 5;
    private bool _rumbleEnabled = true;
    private VideoFilter _filter;
    private float _effectStrength = 0.6f;
    private bool _colorCorrection;

    /// <param name="resume">Load the game's auto state (<see cref="SaveStateStore.AutoSlot"/>) before it starts.</param>
    public PlayPage(GameEntry game, EmulatorSession session, bool resume = false)
    {
        _game = game;
        _states = StatesFor(game, session);
        _resumePending = resume;
        Title = game.DisplayName;
        NavigationPage.SetHasNavigationBar(this, false);
        IosPage.SetPrefersHomeIndicatorAutoHidden(this, true);
        IosPage.SetPrefersStatusBarHidden(this, StatusBarHiddenMode.True);
        Theme.Background(this);

        _host = new EmulatorHost(session, AudioSinks.SampleRate);
        _host.LinkClosed += OnLinkClosed;
        _link = new LinkManager(_host);
        if (CanPlayOnline)
        {
            // AcidBoy Online shows this game to the lobby while the page is open, and challenges reach the player here.
            Online.Client.SetGame(new GameInfo(session.DisplayName, Convert.ToHexStringLower(session.RomSha1)));
            Online.Client.ChallengeReceived += OnChallengeReceived;
            Online.Client.MatchReady += OnMatchReady;
            Online.UnreadArrived += OnUnreadChat;
            Online.Client.RoomInviteReceived += OnRoomInvite;
        }
        _audio = AudioSinks.Create();
        _audio?.Start(_host.Audio);
#if ACIDBOY_AUTOMATION
        AutomationHub.Register(this, _host, _states);
#endif

        _canvas = new SKGLView { EnableTouchEvents = true };
        _canvas.PaintSurface += OnPaint;
        _canvas.Touch += OnTouch;

        _pauseMenu = BuildPauseMenu();
        _pauseMenu.IsVisible = false;

        Content = new Grid { Children = { _canvas, _pauseMenu } };

        _timer = Dispatcher.CreateTimer();
        // Polls at twice the frame rate: a 60 Hz dispatcher timer runs late and skips frames. It redraws only on a new frame.
        _timer.Interval = TimeSpan.FromMilliseconds(8);
        _timer.Tick += (_, _) => OnTick();
    }

    // ------------------------------------------------------------------ lifecycle

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (_closed) return;
        ApplySettings();
        Fullscreen.Set(true);
        DeviceDisplay.Current.KeepScreenOn = true;
        Gamepads.Host = _host;
        Gamepads.ShouldersAreButtons = HasShoulders; // L and R take the shoulders from fast-forward in games that have them
        Gamepads.MenuPressed += TogglePause;
        Gamepads.ConnectionChanged += Redraw;
        App.Backgrounded += OnBackgrounded;
        App.Foregrounded += _host.Return;
        _host.Return(); // in case the page appears after the app came back
        _timer.Start();
        if (_resumePending)
        {
            _resumePending = false;
            _ = ResumeFromAutoStateAsync();
        }
        else if (!_pauseMenu.IsVisible) ResumeGame();
        UpdateLinkStatus(); // back from the link page
        Redraw();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (!_closed) PauseGame(); // after Quit, the host is already disposed
        _timer.Stop();
        Fullscreen.Set(false);
        DeviceDisplay.Current.KeepScreenOn = false;
        Gamepads.MenuPressed -= TogglePause;
        Gamepads.ConnectionChanged -= Redraw;
        App.Backgrounded -= OnBackgrounded;
        App.Foregrounded -= _host.Return;
        if (Gamepads.Host == _host)
        {
            Gamepads.Host = null;
            Gamepads.ShouldersAreButtons = false;
        }
        StopRumble();
    }

    private void OnBackgrounded()
    {
        // Pause (which writes the save) and show the menu, so the game doesn't jump back in when the app returns.
        ShowPauseMenu();
        SaveScreenshot();
        _host.Leave(); // paused now: the cartridge's clock catches up on return
        _ = SaveAutoStateAsync(); // started at once: the app may be killed in the background
    }

    protected override bool OnBackButtonPressed()
    {
        TogglePause();
        return true;
    }

    private void ApplySettings()
    {
        _host.DmgPalette = MobileSettings.PaletteColors;
        _host.Blending = MobileSettings.Blending;
        _host.SgbBorder = MobileSettings.SgbBorder; // the hardware model waits for the next reset, as on the desktop
        _fastForwardSpeed = MobileSettings.FastForwardSpeed;
        _rumbleEnabled = MobileSettings.Rumble;
        _filter = MobileSettings.Filter;
        _effectStrength = (float)MobileSettings.EffectStrength;
        _colorCorrection = MobileSettings.ColorCorrection;
        foreach (var controls in _controls) controls.Directions = MobileSettings.Directions;
        UpdateDirectionsButton();
        _ = ApplySkinAsync();
        Gamepads.StickThreshold = (float)MobileSettings.StickThreshold;
        Gamepads.Bindings = MobileSettings.PadBindings;
        _host.SoundEnabled = MobileSettings.Sound && _audio is not null;
        if (_audio is not null) _audio.Volume = (float)MobileSettings.Volume;
    }

    /// <summary>Loads the skin this game should use (its own, its console's or the global one) if it changed.</summary>
    private async Task ApplySkinAsync()
    {
        string id = SkinManager.Resolve(App.Library.Find(_game.Sha1) ?? _game, _host.Session.Media.Platform);
        UpdateSkinButton(id);
        if (id == _skinId) return;
        _skinId = id;
        LoadedSkin? loaded = null;
        try { loaded = await SkinManager.LoadAsync(id); }
        catch (Exception ex) // whatever goes wrong, the game is drawn in the default look rather than not at all
        {
            System.Diagnostics.Debug.WriteLine($"AcidBoy: skin {id} didn't load: {ex}");
        }
        if (_closed || _skinId != id)
        {
            loaded?.Dispose(); // another skin was chosen meanwhile
            return;
        }
        lock (_retiredSkins)
        {
            if (_skin is not null) _retiredSkins.Add(_skin);
        }
        _skin = loaded;
        _skinReady = true;
        Redraw();
    }

    private void DisposeRetiredSkins()
    {
        lock (_retiredSkins)
        {
            foreach (var skin in _retiredSkins) skin.Dispose();
            _retiredSkins.Clear();
        }
    }

#if ACIDBOY_AUTOMATION
    /// <summary>Quits the game for the automation port's <c>load</c>.</summary>
    internal Task CloseAsync() => QuitAsync();

#endif
    private async Task QuitAsync()
    {
        if (_closed) return;
        _closed = true;
        PauseGame();
        SaveScreenshot();
        await SaveAutoStateAsync();
        _timer.Stop();
#if ACIDBOY_AUTOMATION
        AutomationHub.Unregister(this);
#endif
        if (CanPlayOnline)
        {
            Online.Client.ChallengeReceived -= OnChallengeReceived;
            Online.Client.MatchReady -= OnMatchReady;
            Online.UnreadArrived -= OnUnreadChat;
            Online.Client.RoomInviteReceived -= OnRoomInvite;
            Online.Client.SetGame(null);
        }
        _link.Dispose();
        _host.Dispose(); // says goodbye to a link partner and writes the saves
        _audio?.Dispose();
        _effects.Dispose();
        await Navigation.PopAsync();
        lock (_retiredSkins)
        {
            // Disposed by the next frame drawn, if any; otherwise the images' finalizers free them.
            if (_skin is not null) _retiredSkins.Add(_skin);
        }
        _skin = null;
    }

    // ------------------------------------------------------------------ drawing

    private void OnTick()
    {
        bool fastForward = !_pauseMenu.IsVisible && (_fastForwardTouch is not null || _fastForwardLocked || Gamepads.FastForwardHeld);
        if (fastForward != _fastForwarding)
        {
            _fastForwarding = fastForward;
            _host.FastForward = fastForward ? _fastForwardSpeed : 1;
            Redraw(); // lights the button
        }

        if (_host.FrameVersion != _drawnVersion) _canvas.InvalidateSurface();
        UpdateLinkWait();

        bool rumble = _rumbleEnabled && _host.RumbleActive && !_host.IsPaused;
        if (rumble != _rumbling)
        {
            _rumbling = rumble;
            try
            {
                if (rumble) Vibration.Default.Vibrate(TimeSpan.FromSeconds(5));
                else Vibration.Default.Cancel();
            }
            catch (FeatureNotSupportedException) { }
        }
    }

    private void StopRumble()
    {
        if (!_rumbling) return;
        _rumbling = false;
        try { Vibration.Default.Cancel(); } catch (FeatureNotSupportedException) { }
    }

    private void Redraw() => _canvas.InvalidateSurface();

    /// <summary>Touch controls step aside for controllers: alone, for one; with two linked games, once both players have one.</summary>
    private bool ButtonsVisible =>
        !(MobileSettings.HideControlsWithGamepad && Gamepads.ConnectedCount >= (_host.Partner is null ? 1 : 2));

    private bool Split => _host.Partner is not null;

    /// <summary>
    /// The link cable works with Game Boy and Game Boy Advance games: on this phone, over Wi-Fi and over Bluetooth
    /// (<see cref="LinkPage"/>; GBA Bluetooth links are always mirrored).
    /// </summary>
    private bool CanLink => _host.Session.Core.Family is ConsoleFamily.GameBoy or ConsoleFamily.GameBoyAdvance;

    /// <summary>
    /// AcidBoy Online takes every linkable game: it shows the game to the lobby. GBA matches are mirrored links, so
    /// they need the same game on both sides (<see cref="OnlineGames"/>); Pokémon Emerald reports its results.
    /// </summary>
    private bool CanPlayOnline => CanLink;

    /// <summary>The game has L and R (a Game Boy Advance game): the touch controls and the controllers' shoulders get them.</summary>
    private bool HasShoulders => Buttons.HasShoulders(_host.Session.Core.Family);

    // ------------------------------------------------------------------ link cable

    /// <summary>On the emulation thread: the network partner left. The game goes on alone.</summary>
    private void OnLinkClosed(string? error) => MainThread.BeginInvokeOnMainThread(async () =>
    {
        if (_closed) return;
        string message = error ?? "The other player unplugged the link cable.";
        if (!message.EndsWith('.')) message += ".";
        if (_link.Match is { } match)
        {
            match.Report(Online.Client, Announce); // the last results seen
            _link.EndMatch();
        }
        if (_link.HostAgain(out bool hosting) is { } hostError) message += $" {hostError}";
        else if (hosting) message += " You are still hosting, so they can join again.";
        _link.Poll();
        Gamepads.ResetPlayers();
        UpdateLinkStatus();
        Redraw();
        await DisplayAlertAsync("Link cable", message, "OK");
    });

    /// <summary>Shows why the game waits on the network partner, after a second of waiting.</summary>
    private void UpdateLinkWait()
    {
        _link.Poll();
        if (++_ticks % 60 == 0 && _pauseMenu.IsVisible) UpdateLinkStatus(); // a partner joining while paused
        var net = _host.Network;
        if (net is { Stalled: true } && !_host.IsPaused)
        {
            if (_stalledSince < 0) _stalledSince = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        else _stalledSince = -1;
        var stalledFor = _stalledSince < 0 ? TimeSpan.Zero : System.Diagnostics.Stopwatch.GetElapsedTime(_stalledSince);
        _link.Match?.Report(Online.Client, Announce);
        if (_announcement is not null && System.Diagnostics.Stopwatch.GetTimestamp() > _announcementUntil) _announcement = null;
        string? text = _pauseMenu.IsVisible ? null : _link.WaitText(stalledFor) ?? _announcement;
        if (text != _waitText)
        {
            _waitText = text;
            Redraw();
        }
    }

    private void UpdateLinkStatus() => _linkStatus.Text = $"Link cable: {_link.Status}";

    // ------------------------------------------------------------------ AcidBoy Online

    private static OnlineService Online => App.Online;

    /// <summary>Both players accepted a challenge: the cable goes into the relay now, and the game comes back.</summary>
    private async void OnMatchReady(MatchReadyDto ready)
    {
        if (_closed) return;
        _link.StartOnline(ready, Online.Client);
        UpdateLinkStatus();
        while (Navigation.NavigationStack.Count > 1 && Navigation.NavigationStack[^1] != this)
            await Navigation.PopAsync(); // the Online page, or wherever the player answered from
        if (_closed) return;
        HidePauseMenu();
        Announce($"Linking with {ready.Opponent.DisplayName}...");
    }

    /// <summary>Shows a line over the game for a few seconds (an online result).</summary>
    private void Announce(string text)
    {
        _announcement = text;
        _announcementUntil = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency * 5;
    }

    /// <summary>A lobby message, shown over the game for a moment as on the desktop (Online > Chat has it whole).</summary>
    private void OnUnreadChat(ChatMessageDto line)
    {
        if (_closed || Navigation.NavigationStack.LastOrDefault() != this) return;
        Announce($"{line.FromName}: {line.Text}"); // cut to the banner's one line
    }

    /// <summary>
    /// A friend invited this player to their room: asks from whichever page is showing, then joins on the Online page.
    /// During a link it only says so, because asking would pause both players' games.
    /// </summary>
    private async void OnRoomInvite(RoomInviteDto invite)
    {
        if (_closed) return;
        string text = $"{invite.From.DisplayName} invited you to {invite.RoomName}";
        if (_host.Linked)
        {
            Announce(text);
            Online.Notify($"{text} (invite code {invite.InviteCode}).");
            return;
        }
        if (Navigation.NavigationStack.LastOrDefault() == this) ShowPauseMenu();
        Page page = Window?.Page ?? this;
        if (!await page.DisplayAlertAsync("Room invite", $"{text}.", "Join", "Ignore") || _closed) return;
        while (Navigation.NavigationStack.Count > 1 && Navigation.NavigationStack[^1] is var top && top != this && top is not OnlinePage)
            await Navigation.PopAsync();
        if (_closed) return;
        if (Navigation.NavigationStack[^1] is not OnlinePage online) await Navigation.PushAsync(online = new OnlinePage(_link));
        online.Join(invite);
    }

    /// <summary>Someone challenged this player: asks from whichever page is showing (the game pauses meanwhile).</summary>
    private async void OnChallengeReceived(ChallengeDto challenge)
    {
        if (_closed) return;
        if (OnlineGames.Problem(_host.Session.Core.Family, _host.Session.RomSha1, challenge.FromGame) is { } problem)
        {
            // Declined at once: the link couldn't start. The challenger sees a plain decline (no reason goes over the wire).
            Online.Client.RespondToChallenge(challenge, accept: false);
            string declined = $"Declined {challenge.From.DisplayName}'s challenge: {problem}.";
            Announce(declined); // over the game
            Online.Notify(declined); // and on the Online page, if it is open
            return;
        }
        if (Navigation.NavigationStack.LastOrDefault() == this) ShowPauseMenu();
        string game = challenge.FromGame?.Title is { Length: > 0 } title ? $" ({title})" : "";
        Page page = Window?.Page ?? this;
        bool accept = await page.DisplayAlertAsync("Link challenge", $"{challenge.From.DisplayName}{game} wants to link with you.",
            "Accept", "Decline");
        var client = Online.Client;
        if (_closed || !client.IncomingChallenges.Any(c => c.ChallengeId == challenge.ChallengeId)) return; // expired, or answered on the Online page
        if (accept && _host.Linked) _link.Disconnect(); // one cable: the online match replaces the current link
        client.RespondToChallenge(challenge, accept);
    }

    // The drawing thread's colors and paints, made once instead of every frame.
    private static readonly SKColor BackgroundDark = SKColor.Parse("#0E0F11"), BackgroundLight = SKColor.Parse("#F6F1E2");
    private static readonly SKColor DividerDark = SKColor.Parse("#2C2D32"), DividerLight = SKColor.Parse("#D8D0B6");
    private static readonly SKColor BezelDark = SKColor.Parse("#17181B"), BezelLight = SKColor.Parse("#2C2D32");
    private static readonly SKColor BezelHeard = SKColor.Parse("#C5F802");
    private static readonly SKColor BlankGameBoy = SKColor.Parse("#9BBC0F"), BlankOther = SKColor.Parse("#8A8A8A");
    private readonly SKPaint _fill = new(); // plain shapes: the blank screen, the divider
    private readonly SKPaint _smoothFill = new() { IsAntialias = true }; // the bezel
    private readonly SKPaint _outline = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };

    private void OnPaint(object? sender, SKPaintGLSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        bool dark = Theme.IsDark;
        canvas.Clear(dark ? BackgroundDark : BackgroundLight);
        DisposeRetiredSkins(); // the last frame that drew them is done
        if (!_skinReady) return;
        var skin = _skin;

        _drawnVersion = _host.CopyFrame(0, ref _frame, out int width, out int height);
        if (_drawnVersion == 0) (width, height) = ScreenSize(_host.Session);
        else
        {
            if ((width, height) != (_frameWidth, _frameHeight)) _frameArea = null;
            (_frameWidth, _frameHeight) = (width, height);
            if (_frameArea is null)
            {
                // Kept only while the console still makes frames this size (a live SGB border switch changes it).
                var (frameWidth, frameHeight, area) = _host.Inspect(e => (e.FrameWidth, e.FrameHeight, e.ScreenArea));
                if ((frameWidth, frameHeight) == (width, height)) _frameArea = area;
            }
        }

        float density = _canvas.Width > 0 ? (float)(e.Info.Width / _canvas.Width) : 1;
        bool buttons = ButtonsVisible;
        float opacity = (float)MobileSettings.ControlsOpacity;
        var whole = SKRect.Create(e.Info.Width, e.Info.Height);

        if (!Split)
        {
            _controls[0].Layout(whole, rotated: false, width, height, density, buttons, showFastForward: !_host.Linked, skin: skin,
                hasShoulders: HasShoulders);
            _controls[0].DrawBackground(canvas);
            DrawScreen(canvas, _controls[0], _frame, width, height, _drawnVersion > 0, _host.Session, highlight: false, density, dark);
            _controls[0].Draw(canvas, _touchButtons[0], _fastForwarding, opacity, dark, _fastForwardLocked);
        }
        else
        {
            long partnerVersion = _host.CopyFrame(1, ref _partnerFrame, out int partnerWidth, out int partnerHeight);
            if (partnerVersion == 0) (partnerWidth, partnerHeight) = ScreenSize(_host.Partner ?? _host.Session);

            // Landscape: side by side. Portrait: player 2 on top, turned round to face the other way.
            bool landscape = whole.Width > whole.Height;
            SKRect first, second;
            if (landscape)
            {
                first = SKRect.Create(0, 0, whole.Width / 2, whole.Height);
                second = SKRect.Create(whole.Width / 2, 0, whole.Width / 2, whole.Height);
            }
            else
            {
                second = SKRect.Create(0, 0, whole.Width, whole.Height / 2);
                first = SKRect.Create(0, whole.Height / 2, whole.Width, whole.Height / 2);
            }
            _controls[0].Layout(first, rotated: false, width, height, density, buttons, portrait: true, showFastForward: false, skin: skin,
                hasShoulders: HasShoulders);
            _controls[1].Layout(second, rotated: !landscape, partnerWidth, partnerHeight, density, buttons, portrait: true,
                showPause: false, showFastForward: false, skin: skin,
                hasShoulders: _host.Partner is { } partnerSession && Buttons.HasShoulders(partnerSession.Core.Family));
            _controls[0].DrawBackground(canvas);
            _controls[1].DrawBackground(canvas);

            int heard = _host.AudioConsole;
            DrawScreen(canvas, _controls[0], _frame, width, height, _drawnVersion > 0, _host.Session, heard == 0, density, dark);
            DrawScreen(canvas, _controls[1], _partnerFrame, partnerWidth, partnerHeight, partnerVersion > 0,
                _host.Partner ?? _host.Session, heard == 1, density, dark);
            _controls[0].Draw(canvas, _touchButtons[0], fastForward: false, opacity, dark);
            _controls[1].Draw(canvas, _touchButtons[1], fastForward: false, opacity, dark);

            var divider = _fill;
            divider.Color = dark ? DividerDark : DividerLight;
            divider.StrokeWidth = 2 * density;
            if (landscape) canvas.DrawLine(whole.MidX, 0, whole.MidX, whole.Height, divider);
            else canvas.DrawLine(0, whole.MidY, whole.Width, whole.MidY, divider);
        }

        if (_waitText is { } wait) DrawBanner(canvas, wait, whole, _controls[0], density);
    }

    /// <summary>The size of a game's picture, for the blank screen shown before its first frame.</summary>
    private static (int Width, int Height) ScreenSize(EmulatorSession session)
    {
        var area = session.Emulator.ScreenArea;
        return (area.Width, area.Height);
    }

    /// <summary>
    /// One game's picture in its bezel, in its controls' region (turned round with it). <paramref name="session"/>: the
    /// game shown, whose console says how its colors are corrected and what its blank screen looks like.
    /// <paramref name="highlight"/>: the one heard.
    /// </summary>
    private unsafe void DrawScreen(SKCanvas canvas, TouchControls controls, uint[] frame, int width, int height, bool hasFrame,
                                   EmulatorSession session, bool highlight, float density, bool dark)
    {
        canvas.Save();
        controls.ApplyTransform(canvas);
        var screen = controls.Screen;
        if (controls.Skin is null)
        {
            // A frame around the picture, like the handheld's screen bezel; lime around the game whose sound plays.
            var bezel = _smoothFill;
            bezel.Color = highlight ? BezelHeard : dark ? BezelDark : BezelLight;
            canvas.DrawRoundRect(SKRect.Inflate(screen, 6 * density, 6 * density), 10 * density, 10 * density, bezel);
        }
        else if (highlight)
        {
            // A skin draws its own frame; the game being heard gets an outline in the skin's accent.
            var outline = _outline;
            outline.StrokeWidth = 3 * density;
            outline.Color = controls.Accent;
            canvas.DrawRoundRect(SKRect.Inflate(screen, 4 * density, 4 * density), 6 * density, 6 * density, outline);
        }

        if (hasFrame && frame.Length >= width * height)
        {
            var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
            fixed (uint* pixels = frame)
            {
                using var image = SKImage.FromPixels(info, (IntPtr)pixels, width * sizeof(uint));
                // A color console's picture gets its screen's color correction when the setting is on.
                var correction = _colorCorrection ? session.Emulator.ColorCorrection : ColorCorrection.None;
                _effects.Draw(canvas, image, screen, _filter, _effectStrength, correction);
            }
        }
        else
        {
            // Before the first frame: the Game Boy's green, or a neutral gray for other consoles.
            var blank = _fill;
            blank.Color = session.Core.Family == ConsoleFamily.GameBoy ? BlankGameBoy : BlankOther;
            blank.StrokeWidth = 0;
            canvas.DrawRect(screen, blank);
        }
        canvas.Restore();
    }

    /// <summary>A message across the top of the screen ("Waiting for ...").</summary>
    /// <summary>A line of text at the top, centered when it fits there and always clear of the corner buttons, cut to fit.</summary>
    private static void DrawBanner(SKCanvas canvas, string text, SKRect whole, TouchControls controls, float density)
    {
        using var font = new SKFont(SKTypeface.FromFamilyName("sans-serif", SKFontStyle.Bold), 14 * density);
        using var paint = new SKPaint { IsAntialias = true, Color = SKColors.White };
        float padding = 14 * density, gap = 8 * density;
        var room = controls.ClearOfCornerButtons(SKRect.Create(whole.Left, 14 * density, whole.Width, 30 * density));
        room.Inflate(-gap, 0);
        float textRoom = Math.Max(0, room.Width - 2 * padding);
        if (font.MeasureText(text) > textRoom)
            text = OnlineText.Shorten(text, Math.Max(4, (int)font.BreakText(text, Math.Max(0, textRoom - font.MeasureText("..."))) + 3));
        float width = font.MeasureText(text) + 2 * padding;
        float left = Math.Max(room.Left, Math.Min(whole.MidX - width / 2, room.Right - width));
        var box = SKRect.Create(left, room.Top, width, room.Height);
        using var background = new SKPaint { IsAntialias = true, Color = new SKColor(0, 0, 0, 190) };
        canvas.DrawRoundRect(box, box.Height / 2, box.Height / 2, background);
        canvas.DrawText(text, box.MidX, box.MidY + font.Size * 0.36f, SKTextAlign.Center, font, paint);
    }

    // ------------------------------------------------------------------ touch

    private void OnTouch(object? sender, SKTouchEventArgs e)
    {
        switch (e.ActionType)
        {
            case SKTouchAction.Pressed:
                if (_controls[0].HitPause(e.Location))
                {
                    ShowPauseMenu();
                    break;
                }
                if (!_host.Linked && _controls[0].HitFastForward(e.Location))
                {
                    _fastForwardTouch = e.Id; // held: fast while the finger stays down
                    long now = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (_lastFastForwardTap >= 0 && System.Diagnostics.Stopwatch.GetElapsedTime(_lastFastForwardTap, now) <= DoubleTapTime)
                    {
                        _fastForwardLocked = !_fastForwardLocked; // a double tap turns it on, or off, without holding
                        _lastFastForwardTap = -1; // a third tap starts a new double tap
                        Redraw();
                    }
                    else _lastFastForwardTap = now;
                    OnTick();
                    break;
                }
                int player = Split && _controls[1].Contains(e.Location) ? 1 : 0;
                if (Split && _controls[player].HitScreen(e.Location) && _host.AudioConsole != player)
                {
                    _host.AudioConsole = player; // tap a picture to hear that game
                    Redraw();
                }
                _touches[e.Id] = e.Location;
                _touchPlayer[e.Id] = player;
                break;
            case SKTouchAction.Moved when e.InContact && _touches.ContainsKey(e.Id):
                _touches[e.Id] = e.Location;
                break;
            case SKTouchAction.Released:
            case SKTouchAction.Cancelled:
                _touches.Remove(e.Id);
                _touchPlayer.Remove(e.Id);
                if (_fastForwardTouch == e.Id)
                {
                    _fastForwardTouch = null;
                    OnTick();
                }
                break;
        }
        e.Handled = true;
        UpdateTouchButtons();
    }

    private void UpdateTouchButtons()
    {
        bool anyChange = false, anyPress = false;
        int players = Split ? EmulatorHost.MaxPlayers : 1;
        for (int player = 0; player < EmulatorHost.MaxPlayers; player++)
        {
            int buttons = 0;
            if (!_pauseMenu.IsVisible && player < players)
                buttons = _controls[player].Hit(_touches.Where(t => _touchPlayer.GetValueOrDefault(t.Key) == player).Select(t => (t.Key, t.Value)));
            int changed = buttons ^ _touchButtons[player];
            if (changed == 0) continue;
            anyChange = true;
            anyPress |= (buttons & changed) != 0;
            for (int b = 0; b < Buttons.Count; b++) // the core ignores buttons it doesn't have
                if ((changed & (1 << b)) != 0)
                    _host.SetButton(player, InputSource.Touch, (Button)b, (buttons & (1 << b)) != 0);
            _touchButtons[player] = buttons;
        }
        if (!anyChange) return;
        if (anyPress && MobileSettings.Haptics)
        {
            try { HapticFeedback.Default.Perform(HapticFeedbackType.Click); } catch (FeatureNotSupportedException) { }
        }
        Redraw();
    }

    // ------------------------------------------------------------------ pause menu

    private void TogglePause()
    {
        if (_pauseMenu.IsVisible) HidePauseMenu();
        else ShowPauseMenu();
    }

    private void ShowPauseMenu()
    {
        if (_closed) return;
        PauseGame();
        _touches.Clear();
        _touchPlayer.Clear();
        _fastForwardTouch = null;
        _fastForwardLocked = false; // back from the pause menu at normal speed
        _fastForwarding = false;
        _host.FastForward = 1;
        _host.ReleaseAll(InputSource.Touch); // every player
        Array.Clear(_touchButtons);
        UpdateLinkStatus();
        UpdateStateButtons();
        _pauseMenu.IsVisible = true;
        StopRumble();
        Redraw();
    }

    private void HidePauseMenu()
    {
        _pauseMenu.IsVisible = false;
        ResumeGame();
        Redraw();
    }

    private void PauseGame()
    {
        _host.Pause();
        if (_audio is not null) _audio.Paused = true;
        _played.Stop();
        App.Library.AddPlayTime(_game, _played.Elapsed);
        _played.Reset();
    }

    private void ResumeGame()
    {
        if (_stateBusy) return; // resumed once the auto state is in
        if (_audio is not null) _audio.Paused = false;
        _host.Resume();
        _played.Start();
    }

    /// <summary>The library shows this picture when the game has no box art.</summary>
    private void SaveScreenshot()
    {
        try
        {
            GameInfoUpdater.SaveScreenshot(_frame, _frameWidth, _frameHeight, _frameArea, App.Library.ScreenshotPath(_game));
        }
        catch (IOException ex)
        {
            System.Diagnostics.Debug.WriteLine($"AcidBoy: screenshot not saved: {ex.Message}");
        }
    }

    /// <summary>Switches between the D-pad and the joystick without going through Settings.</summary>
    private void ToggleDirections()
    {
        MobileSettings.Directions = MobileSettings.Directions == DirectionControl.DPad ? DirectionControl.Joystick : DirectionControl.DPad;
        foreach (var controls in _controls) controls.Directions = MobileSettings.Directions;
        UpdateDirectionsButton();
        Redraw();
    }

    /// <summary>Chooses this game's own skin from the pause menu; it shows as soon as the menu closes.</summary>
    private async Task ChooseSkinAsync()
    {
        if (await SkinChooser.ChooseForGameAsync(this, _game, _host.Session.Media.Platform)) await ApplySkinAsync();
    }

    private void UpdateSkinButton(string id)
    {
        if (_skinButton is null) return;
        _skinButton.Text = $"Skin: {SkinManager.NameOf(id)}";
        SemanticProperties.SetHint(_skinButton, "Chooses the skin for this game");
    }

    private void UpdateDirectionsButton()
    {
        if (_directionsButton is null) return;
        _directionsButton.Text = $"Directions: {MobileSettings.Directions.Describe()}";
        SemanticProperties.SetHint(_directionsButton, "Switches the touch directions between the D-pad and the joystick");
    }

    // ------------------------------------------------------------------ save states

    /// <summary>The store of a game's save states, in the library (<see cref="GameLibrary.StatesFolder"/>).</summary>
    internal static SaveStateStore StatesFor(GameEntry game, EmulatorSession session) =>
        new(App.Library.StatesFolder(game), session.RomSha1, App.Library.SavePath(game));

    /// <summary>States can be saved and loaded now: not while linked, and never in an online match.</summary>
    private bool StatesAllowed => _host.CanUseStates && _link.Match is null;

    private View StatesOnly(View view)
    {
        view.IsVisible = _host.Session.Emulator is ISaveStates;
        return view;
    }

    private void UpdateStateButtons()
    {
        bool allowed = StatesAllowed;
        if (_saveStateButton is not null) _saveStateButton.IsEnabled = allowed;
        if (_loadStateButton is not null) _loadStateButton.IsEnabled = allowed;
        _statesNote.Text = allowed ? ""
            : _link.Match is not null ? "Save states are off during an online match."
            : _host.Linked ? "Save states are off while the link cable is plugged in."
            : "Save states aren't available right now.";
        _statesNote.IsVisible = !allowed && _host.Session.Emulator is ISaveStates;
    }

    private async Task OpenStatesAsync(bool save)
    {
        if (Navigation.NavigationStack.LastOrDefault() is StatesPage || !StatesAllowed) return; // a double tap
        // Done: the menu closes, and the game carries on as this page comes back.
        await Navigation.PushAsync(new StatesPage(_host, _states, save, _game.DisplayName, () => _pauseMenu.IsVisible = false));
    }

    /// <summary>Opening the game where it was left: the auto state goes in before the first frame.</summary>
    private async Task ResumeFromAutoStateAsync()
    {
        _stateBusy = true;
        try
        {
            await _host.LoadStateAsync(_states, SaveStateStore.AutoSlot);
        }
        catch (Exception ex) when (ex is StateException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            await DisplayAlertAsync("Can't resume", $"{ex.Message} The game starts from the beginning.", "OK");
        }
        finally
        {
            _stateBusy = false;
        }
        if (!_closed && !_pauseMenu.IsVisible && Navigation.NavigationStack.LastOrDefault() == this) ResumeGame();
    }

    /// <summary>
    /// Leaving the game (to the library, or the app going to the background): its state goes in the auto slot, after
    /// the battery save was written, when the setting is on.
    /// </summary>
    private async Task SaveAutoStateAsync()
    {
        if (!MobileSettings.AutoResume || _stateBusy || !StatesAllowed) return;
        try
        {
            await _host.SaveStateAsync(_states, SaveStateStore.AutoSlot);
        }
        catch (Exception ex) when (ex is StateException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"AcidBoy: auto state not saved: {ex.Message}");
        }
    }

    private View LinkOnly(View view)
    {
        view.IsVisible = CanLink;
        return view;
    }

    /// <summary>The Online button, on for every game that can play online.</summary>
    private View OnlineOnly(View view)
    {
        view.IsEnabled = CanPlayOnline;
        return view;
    }

    private Grid BuildPauseMenu()
    {
        var card = new VerticalStackLayout
        {
            Spacing = 12, Padding = new Thickness(24), WidthRequest = 300,
            HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center,
            Children =
            {
                Theme.Text(_game.DisplayName, 20, bold: true),
                Theme.Text("Paused", 14, soft: true),
                LinkOnly(_linkStatus),
                Theme.PrimaryButton("Resume", HidePauseMenu),
                Theme.SecondaryButton("Reset", async () =>
                {
                    if (await DisplayAlertAsync("Reset the game?", "Progress since the game last saved is lost.", "Reset", "Cancel"))
                    {
                        // Picks up a changed hardware model, as a reset does on the desktop.
                        _host.Reset(MobileSettings.EmulatorOptions(AudioSinks.SampleRate));
                        _host.DmgPalette = MobileSettings.PaletteColors;
                        // A BIOS chosen in Settings that can't be used is reported here too, as when the game opens.
                        if (_host.Session.Emulator.Family == ConsoleFamily.GameBoyAdvance && MobileSettings.TakeGbaBiosMessage() is { } bios)
                            await DisplayAlertAsync("GBA BIOS", bios, "OK");
                        HidePauseMenu();
                    }
                }),
                StatesOnly(_saveStateButton = Theme.SecondaryButton("Save state", async () => await OpenStatesAsync(save: true))),
                StatesOnly(_loadStateButton = Theme.SecondaryButton("Load state", async () => await OpenStatesAsync(save: false))),
                StatesOnly(_statesNote),
                (_directionsButton = Theme.SecondaryButton("", ToggleDirections)),
                (_skinButton = Theme.SecondaryButton("Skin", async () => await ChooseSkinAsync())),
                LinkOnly(Theme.SecondaryButton("Link cable", async () =>
                {
                    if (Navigation.NavigationStack.LastOrDefault() is LinkPage) return; // a double tap
                    await Navigation.PushAsync(new LinkPage(_link, _game));
                })),
                LinkOnly(OnlineOnly(Theme.SecondaryButton("Online", async () =>
                {
                    if (Navigation.NavigationStack.LastOrDefault() is OnlinePage || !CanPlayOnline) return; // a double tap, or a game that can't play online
                    await Navigation.PushAsync(new OnlinePage(_link));
                }))),
                Theme.SecondaryButton("Settings", async () => await Navigation.PushAsync(new SettingsPage())),
                Theme.SecondaryButton("Quit to library", async () => await QuitAsync()),
            },
        };
        card.SetAppThemeColor(VisualElement.BackgroundColorProperty, Theme.Light.Panel, Theme.Dark.Panel);
        var border = new Border
        {
            Content = card, StrokeThickness = 1, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 20 },
        };
        border.SetAppThemeColor(Border.StrokeProperty, Theme.Light.Line, Theme.Dark.Line);

        return new Grid
        {
            BackgroundColor = Color.FromRgba(0x0E, 0x0F, 0x11, 0xC0),
            Children = { new ScrollView { Content = border, VerticalOptions = LayoutOptions.Center } },
        };
    }
}
