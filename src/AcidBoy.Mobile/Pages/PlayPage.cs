using AcidBoy.Client;
using AcidBoy.Core;
using Button = AcidBoy.Core.Button;
using AcidBoy.Mobile.Game;
using SkiaSharp;
using SkiaSharp.Views.Maui;
using SkiaSharp.Views.Maui.Controls;
using IosPage = Microsoft.Maui.Controls.PlatformConfiguration.iOSSpecific.Page;
using StatusBarHiddenMode = Microsoft.Maui.Controls.PlatformConfiguration.iOSSpecific.StatusBarHiddenMode;

namespace AcidBoy.Mobile.Pages;

/// <summary>The game screen, the touch controls and the pause menu.</summary>
public sealed class PlayPage : ContentPage
{
    private readonly GameEntry _game;
    private readonly EmulatorHost _host;
    private readonly IAudioSink? _audio;
    private readonly SKGLView _canvas; // GPU-backed: a full-screen CPU canvas uploads a bitmap every frame and drops below 60 fps
    private readonly TouchControls _controls = new();
    private readonly ScreenEffects _effects = new();
    private readonly Dictionary<long, SKPoint> _touches = [];
    private readonly IDispatcherTimer _timer;
    private readonly Grid _pauseMenu;
    private uint[] _frame = [];
    private long _drawnVersion = -1;
    private int _touchButtons;
    private bool _rumbling;
    private bool _closed;
    private long? _fastForwardTouch; // the touch holding the fast-forward button
    private bool _fastForwarding;
    private readonly System.Diagnostics.Stopwatch _played = new(); // runs while the game does, for the library's play time
    private int _frameWidth, _frameHeight;
    // Settings read once per ApplySettings, not every frame.
    private int _fastForwardSpeed = 5;
    private bool _rumbleEnabled = true;
    private VideoFilter _filter;
    private float _effectStrength = 0.6f;
    private bool _colorCorrection;

    public PlayPage(GameEntry game, EmulatorSession session)
    {
        _game = game;
        Title = game.DisplayName;
        NavigationPage.SetHasNavigationBar(this, false);
        IosPage.SetPrefersHomeIndicatorAutoHidden(this, true);
        IosPage.SetPrefersStatusBarHidden(this, StatusBarHiddenMode.True);
        Theme.Background(this);

        _host = new EmulatorHost(session, AudioSinks.SampleRate);
        _audio = AudioSinks.Create();
        _audio?.Start(_host.Audio);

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
        Gamepads.MenuPressed += TogglePause;
        Gamepads.ConnectionChanged += Redraw;
        App.Backgrounded += OnBackgrounded;
        _timer.Start();
        if (!_pauseMenu.IsVisible) ResumeGame();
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
        if (Gamepads.Host == _host) Gamepads.Host = null;
        StopRumble();
    }

    private void OnBackgrounded()
    {
        // Pause (which writes the save) and show the menu, so the game doesn't jump back in when the app returns.
        ShowPauseMenu();
        SaveScreenshot();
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
        Gamepads.StickThreshold = (float)MobileSettings.StickThreshold;
        _host.SoundEnabled = MobileSettings.Sound && _audio is not null;
        if (_audio is not null) _audio.Volume = (float)MobileSettings.Volume;
    }

    private async Task QuitAsync()
    {
        if (_closed) return;
        _closed = true;
        PauseGame();
        SaveScreenshot();
        _timer.Stop();
        _host.Dispose(); // writes the save
        _audio?.Dispose();
        _effects.Dispose();
        await Navigation.PopAsync();
    }

    // ------------------------------------------------------------------ drawing

    private void OnTick()
    {
        bool fastForward = !_pauseMenu.IsVisible && (_fastForwardTouch is not null || Gamepads.FastForwardHeld);
        if (fastForward != _fastForwarding)
        {
            _fastForwarding = fastForward;
            _host.FastForward = fastForward ? _fastForwardSpeed : 1;
            Redraw(); // lights the button
        }

        if (_host.FrameVersion != _drawnVersion) _canvas.InvalidateSurface();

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

    private bool ButtonsVisible => !(MobileSettings.HideControlsWithGamepad && Gamepads.AnyConnected);

    private unsafe void OnPaint(object? sender, SKPaintGLSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        bool dark = Theme.IsDark;
        canvas.Clear(dark ? SKColor.Parse("#0E0F11") : SKColor.Parse("#F6F1E2"));

        _drawnVersion = _host.CopyFrame(ref _frame, out int width, out int height);
        if (_drawnVersion == 0) (width, height) = (GameBoy.ScreenWidth, GameBoy.ScreenHeight);
        else (_frameWidth, _frameHeight) = (width, height);

        float density = _canvas.Width > 0 ? (float)(e.Info.Width / _canvas.Width) : 1;
        _controls.Layout(e.Info.Width, e.Info.Height, width, height, density, ButtonsVisible);

        // A frame around the picture, like the handheld's screen bezel.
        var screen = _controls.Screen;
        using (var bezel = new SKPaint { IsAntialias = true, Color = dark ? SKColor.Parse("#17181B") : SKColor.Parse("#2C2D32") })
            canvas.DrawRoundRect(SKRect.Inflate(screen, 6 * density, 6 * density), 10 * density, 10 * density, bezel);

        if (_drawnVersion > 0)
        {
            var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
            fixed (uint* pixels = _frame)
            {
                using var image = SKImage.FromPixels(info, (IntPtr)pixels, width * sizeof(uint));
                _effects.Draw(canvas, image, screen, _filter, _effectStrength, _colorCorrection && _host.Session.GameBoy.IsColor);
            }
        }
        else
        {
            using var blank = new SKPaint { Color = SKColor.Parse("#9BBC0F") };
            canvas.DrawRect(screen, blank);
        }

        _controls.Draw(canvas, _touchButtons, _fastForwarding, (float)MobileSettings.ControlsOpacity, dark);
    }

    // ------------------------------------------------------------------ touch

    private void OnTouch(object? sender, SKTouchEventArgs e)
    {
        switch (e.ActionType)
        {
            case SKTouchAction.Pressed:
                if (_controls.HitPause(e.Location))
                {
                    ShowPauseMenu();
                    break;
                }
                if (_controls.HitFastForward(e.Location))
                {
                    _fastForwardTouch = e.Id;
                    OnTick();
                    break;
                }
                _touches[e.Id] = e.Location;
                break;
            case SKTouchAction.Moved when e.InContact && _touches.ContainsKey(e.Id):
                _touches[e.Id] = e.Location;
                break;
            case SKTouchAction.Released:
            case SKTouchAction.Cancelled:
                _touches.Remove(e.Id);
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
        int buttons = _pauseMenu.IsVisible ? 0 : _controls.Hit(_touches.Values);
        int changed = buttons ^ _touchButtons;
        if (changed == 0) return;

        if ((buttons & changed) != 0 && MobileSettings.Haptics)
        {
            try { HapticFeedback.Default.Perform(HapticFeedbackType.Click); } catch (FeatureNotSupportedException) { }
        }
        for (int b = 0; b <= (int)Button.Start; b++)
            if ((changed & (1 << b)) != 0)
                _host.SetButton(InputSource.Touch, (Button)b, (buttons & (1 << b)) != 0);
        _touchButtons = buttons;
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
        _fastForwardTouch = null;
        _fastForwarding = false;
        _host.FastForward = 1;
        _host.ReleaseAll(InputSource.Touch);
        _touchButtons = 0;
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
        if (_audio is not null) _audio.Paused = false;
        _host.Resume();
        _played.Start();
    }

    /// <summary>The library shows this picture when the game has no box art.</summary>
    private void SaveScreenshot()
    {
        try
        {
            GameInfoUpdater.SaveScreenshot(_frame, _frameWidth, _frameHeight, App.Library.ScreenshotPath(_game));
        }
        catch (IOException ex)
        {
            System.Diagnostics.Debug.WriteLine($"AcidBoy: screenshot not saved: {ex.Message}");
        }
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
                Theme.PrimaryButton("Resume", HidePauseMenu),
                Theme.SecondaryButton("Reset", async () =>
                {
                    if (await DisplayAlertAsync("Reset the game?", "Progress since the game last saved is lost.", "Reset", "Cancel"))
                    {
                        // Picks up a changed hardware model, as a reset does on the desktop.
                        _host.Reset(MobileSettings.GameBoyOptions(AudioSinks.SampleRate));
                        _host.DmgPalette = MobileSettings.PaletteColors;
                        HidePauseMenu();
                    }
                }),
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
