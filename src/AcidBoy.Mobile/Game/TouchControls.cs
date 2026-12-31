using AcidBoy.Client.Skins;
using AcidBoy.Mobile.Game.Skins;
using Button = AcidBoy.Core.Button;
using SkiaSharp;

namespace AcidBoy.Mobile.Game;

/// <summary>The touch control for directions.</summary>
public enum DirectionControl
{
    /// <summary>A cross: press an arm, or between two for a diagonal.</summary>
    DPad,
    /// <summary>A stick that follows the thumb; eight directions, from where it leans.</summary>
    Joystick,
}

public static class DirectionControlExtensions
{
    public static string Describe(this DirectionControl control) => control switch
    {
        DirectionControl.Joystick => "Joystick",
        _ => "D-pad",
    };
}

/// <summary>
/// The on-screen Game Boy: where the picture goes and where the buttons are, for the current size and orientation.
/// Without a skin, portrait puts the screen on top and the controls below it; landscape puts the screen in the middle
/// with the D-pad on the left and A/B on the right. Games with L and R (Game Boy Advance games) get shoulder buttons at the
/// top of the controls. With a <see cref="LoadedSkin"/>, the skin's layout for the
/// orientation says where everything is and what it looks like (see <c>docs/emulator/mobile-skins.md</c>).
/// <para>
/// It lays out inside a <see cref="Region"/> of the canvas: the whole canvas for one player, or half of it for each
/// player of two linked games. A region can be <see cref="Rotated"/> by 180 degrees, so a second player sitting
/// opposite sees their Game Boy the right way up. The layout rectangles (<see cref="Screen"/>, ...) are in the
/// region's own coordinates: draw them after <see cref="ApplyTransform"/>. Hit tests take canvas points.
/// </para>
/// </summary>
public sealed class TouchControls
{
    /// <summary>One placed control: what it is, where it's drawn and where it can be touched (region coordinates).</summary>
    private sealed record Control(SkinElementType Type, SkinInput Input, SKRect Rect, SkinShape Shape, SKRect Touch, SkinElement? Element)
    {
        public SKPoint Center => new(Rect.MidX, Rect.MidY);
        public float Radius => Math.Min(Rect.Width, Rect.Height) / 2;
    }

    private readonly List<Control> _items = [];
    private float _unit = 1; // one density-independent point in pixels
    private DirectionControl _directions;
    private long? _stickTouch; // the touch holding the joystick, wherever it has moved since
    private float _dpadReach; // how far from the D-pad's center a touch still counts
    private SKRect _skinBounds; // where the skin's layout (and its background image) lands
    private SkinLayout? _skinLayout; // the skin's layout for the orientation laid out last

    /// <summary>The D-pad or the joystick, in the D-pad's place.</summary>
    public DirectionControl Directions
    {
        get => _directions;
        set
        {
            if (value == _directions) return;
            _directions = value;
            ReleaseStick();
        }
    }

    /// <summary>Where the joystick's knob sits, from <see cref="DPad"/> (region coordinates).</summary>
    public SKPoint StickOffset { get; private set; }

    /// <summary>A thumb holds the joystick.</summary>
    public bool StickHeld => _stickTouch is not null;

    /// <summary>The part of the canvas these controls occupy, in canvas pixels.</summary>
    public SKRect Region { get; private set; }

    /// <summary>Turned upside down, for the player on the far side of the phone.</summary>
    public bool Rotated { get; private set; }

    /// <summary>The pause button is shown (only one player's controls have it).</summary>
    public bool ShowPause { get; private set; } = true;

    /// <summary>The fast-forward button is shown (not while a link cable is plugged in).</summary>
    public bool ShowFastForward { get; private set; } = true;

    /// <summary>The skin these controls were last laid out with; null for the app's own look.</summary>
    public LoadedSkin? Skin { get; private set; }

    /// <summary>Where the game's picture goes.</summary>
    public SKRect Screen { get; private set; }

    /// <summary>The game has L and R, so their buttons are laid out (a skin's <c>l</c>/<c>r</c> elements are skipped otherwise).</summary>
    public bool HasShoulders { get; private set; }

    public SKPoint DPad => _items.Find(c => c.Type == SkinElementType.DPad)?.Center ?? SKPoint.Empty;
    public float DPadRadius => _items.Find(c => c.Type == SkinElementType.DPad)?.Radius ?? 0;
    public bool ButtonsVisible { get; private set; } = true;

    /// <summary>Lays out one player's controls over the whole canvas.</summary>
    public void Layout(float width, float height, int frameWidth, int frameHeight, float density, bool buttonsVisible) =>
        Layout(SKRect.Create(width, height), rotated: false, frameWidth, frameHeight, density, buttonsVisible);

    /// <summary>
    /// Lays out inside <paramref name="region"/>. <paramref name="portrait"/> forces the portrait layout (each half of a
    /// landscape screen is about square, and the portrait layout suits it best). <paramref name="hasShoulders"/>: the
    /// game has L and R.
    /// </summary>
    public void Layout(SKRect region, bool rotated, int frameWidth, int frameHeight, float density, bool buttonsVisible,
                       bool portrait = false, bool showPause = true, bool showFastForward = true, LoadedSkin? skin = null,
                       bool hasShoulders = false)
    {
        Region = region;
        HasShoulders = hasShoulders;
        Rotated = rotated;
        ShowPause = showPause;
        ShowFastForward = showFastForward;
        Skin = skin;
        float width = region.Width, height = region.Height;
        float u = _unit = Math.Max(density, 1);
        ButtonsVisible = buttonsVisible;
        _items.Clear();
        _skinLayout = null;
        bool landscape = !portrait && width > height;

        if (skin is not null) LayoutSkin(skin.Definition.LayoutFor(landscape), width, height, frameWidth, frameHeight);
        else
        {
            float pauseSize = 40 * u;
            var pause = SKRect.Create(width - pauseSize - 10 * u, 10 * u, pauseSize, pauseSize);
            if (landscape && hasShoulders && ButtonsVisible)
            {
                // R takes the top of the right column: pause and fast-forward go just below it.
                float side = LandscapeSide(width, height, u, pauseSize);
                pause = SKRect.Create(width - side / 2 + 6 * u, ShoulderTop(u) + ShoulderHeight(u) + 14 * u, pauseSize, pauseSize);
            }
            var fastForward = SKRect.Create(pause.Left - pauseSize - 12 * u, pause.Top, pauseSize, pauseSize);
            Add(SkinElementType.Pause, SkinInput.None, pause, SkinShape.Circle, Inflate(pause, 8 * u));
            Add(SkinElementType.FastForward, SkinInput.None, fastForward, SkinShape.Circle, Inflate(fastForward, 6 * u));
            if (landscape) LayoutLandscape(width, height, frameWidth, frameHeight, u, pauseSize);
            else LayoutPortrait(width, height, frameWidth, frameHeight, u, pause.Bottom);
        }

        var dpad = _items.Find(c => c.Type == SkinElementType.DPad);
        _dpadReach = dpad is null ? 0 : Math.Max(dpad.Radius * 1.45f, Math.Min(dpad.Touch.Width, dpad.Touch.Height) / 2);
    }

    private void Add(SkinElementType type, SkinInput input, SKRect rect, SkinShape shape, SKRect touch, SkinElement? element = null) =>
        _items.Add(new Control(type, input, rect, shape, touch, element));

    /// <summary>A round button at <paramref name="center"/>, touchable a little beyond its edge.</summary>
    private void AddRound(SkinInput input, SKPoint center, float radius) =>
        Add(SkinElementType.Button, input, Circle(center, radius), SkinShape.Circle, Circle(center, radius * 1.35f));

    private void AddDPad(SKPoint center, float radius) =>
        Add(SkinElementType.DPad, SkinInput.None, Circle(center, radius), SkinShape.Circle, Circle(center, radius));

    private void AddPill(SkinInput input, SKRect rect) => Add(SkinElementType.Button, input, rect, SkinShape.Pill, Inflate(rect, 12 * _unit));

    /// <summary>A shoulder button (L or R): a wide rectangle, touchable a little beyond its edge.</summary>
    private void AddShoulder(SkinInput input, SKRect rect) => Add(SkinElementType.Button, input, rect, SkinShape.Rect, Inflate(rect, 10 * _unit));

    private static float ShoulderWidth(float u) => 88 * u;
    private static float ShoulderHeight(float u) => 36 * u;
    private static float ShoulderTop(float u) => 12 * u;

    /// <summary>The width of each side column in landscape, which holds the D-pad or A and B.</summary>
    private float LandscapeSide(float width, float height, float u, float pauseSize) =>
        ButtonsVisible ? Math.Min(width * 0.24f, height * 0.62f) : pauseSize + 20 * u;

    /// <summary>Whole-number scaling keeps every pixel the same size; it is used when it fills at least 2x.</summary>
    private static (float Width, float Height) Fit(int frameWidth, int frameHeight, float maxWidth, float maxHeight)
    {
        var picture = SkinPlacement.FitPicture(new SkinRect(0, 0, maxWidth, maxHeight), frameWidth, frameHeight, integerScale: true);
        return (picture.Width, picture.Height);
    }

    private void LayoutPortrait(float width, float height, int frameWidth, int frameHeight, float u, float pauseBottom)
    {
        float top = pauseBottom + 14 * u;
        float maxHeight = ButtonsVisible ? height * 0.52f - top : height - top - 16 * u;
        var (w, h) = Fit(frameWidth, frameHeight, width - 16 * u, maxHeight);
        Screen = SKRect.Create((width - w) / 2, ButtonsVisible ? top : top + (maxHeight - h) / 2, w, h);

        float areaTop = Screen.Bottom + 20 * u, areaBottom = height - 16 * u;
        if (HasShoulders)
        {
            // L and R in the top corners of the controls, the rest below them.
            float shoulderWidth = ShoulderWidth(u), shoulderHeight = ShoulderHeight(u);
            AddShoulder(SkinInput.L, SKRect.Create(12 * u, areaTop - 6 * u, shoulderWidth, shoulderHeight));
            AddShoulder(SkinInput.R, SKRect.Create(width - 12 * u - shoulderWidth, areaTop - 6 * u, shoulderWidth, shoulderHeight));
            areaTop += shoulderHeight + 6 * u;
        }
        float area = Math.Max(areaBottom - areaTop, 1);
        float r = Math.Min(width * 0.17f, area * 0.28f);
        var dpad = new SKPoint(width * 0.25f, areaTop + area * 0.42f);
        AddDPad(dpad, r);
        float buttonRadius = r * 0.55f;
        var a = new SKPoint(width * 0.84f, dpad.Y - r * 0.35f);
        AddRound(SkinInput.A, a, buttonRadius);
        AddRound(SkinInput.B, new SKPoint(a.X - buttonRadius * 2.3f, dpad.Y + r * 0.3f), buttonRadius);

        float pillWidth = 72 * u, pillHeight = 26 * u, pillY = Math.Min(areaBottom - pillHeight, dpad.Y + r * 1.25f);
        AddPill(SkinInput.Select, SKRect.Create(width / 2 - pillWidth - 10 * u, pillY, pillWidth, pillHeight));
        AddPill(SkinInput.Start, SKRect.Create(width / 2 + 10 * u, pillY, pillWidth, pillHeight));
    }

    private void LayoutLandscape(float width, float height, int frameWidth, int frameHeight, float u, float pauseSize)
    {
        float side = LandscapeSide(width, height, u, pauseSize);
        var (w, h) = Fit(frameWidth, frameHeight, width - 2 * side, height - 16 * u);
        Screen = SKRect.Create((width - w) / 2, (height - h) / 2, w, h);

        float r = Math.Min(side * 0.4f, height * 0.22f);
        float centerY = height * 0.52f;
        AddDPad(new SKPoint(side / 2, centerY), r);
        float buttonRadius = r * 0.5f;
        float right = width - side / 2;
        AddRound(SkinInput.A, new SKPoint(right + buttonRadius * 1.2f, centerY - r * 0.3f), buttonRadius);
        AddRound(SkinInput.B, new SKPoint(right - buttonRadius * 1.2f, centerY + r * 0.3f), buttonRadius);

        float pillWidth = 72 * u, pillHeight = 26 * u, pillY = height - pillHeight - 14 * u;
        AddPill(SkinInput.Select, SKRect.Create(side / 2 - pillWidth / 2, pillY, pillWidth, pillHeight));
        AddPill(SkinInput.Start, SKRect.Create(right - pillWidth / 2, pillY, pillWidth, pillHeight));

        if (HasShoulders)
        {
            // L and R at the top of each column, like the handheld's shoulders.
            float shoulderWidth = Math.Min(ShoulderWidth(u), side - 16 * u), shoulderHeight = ShoulderHeight(u);
            AddShoulder(SkinInput.L, SKRect.Create(side / 2 - shoulderWidth / 2, ShoulderTop(u), shoulderWidth, shoulderHeight));
            AddShoulder(SkinInput.R, SKRect.Create(right - shoulderWidth / 2, ShoulderTop(u), shoulderWidth, shoulderHeight));
        }
    }

    /// <summary>The skin's layout, scaled to fit the region and placed as it says.</summary>
    private void LayoutSkin(SkinLayout layout, float width, float height, int frameWidth, int frameHeight)
    {
        _skinLayout = layout;
        var placement = SkinPlacement.Fit(layout, width, height);
        _skinBounds = ToSk(placement.Bounds);
        Screen = ToSk(SkinPlacement.FitPicture(placement.Map(layout.Screen), frameWidth, frameHeight, layout.IntegerScale));
        foreach (var element in layout.Elements)
        {
            if (element.Input is SkinInput.L or SkinInput.R && !HasShoulders) continue; // a GBA skin on a Game Boy game
            Add(element.Type, element.Input, ToSk(placement.Map(element.Rect)), element.Shape, ToSk(placement.Map(element.Rect, element.Extend)), element);
        }
    }

    private static SKRect ToSk(SkinRect rect) => SKRect.Create(rect.X, rect.Y, rect.Width, rect.Height);
    private static SKRect Circle(SKPoint center, float radius) => SKRect.Create(center.X - radius, center.Y - radius, 2 * radius, 2 * radius);

    /// <summary>Moves (and turns) the canvas so the layout rectangles land in <see cref="Region"/>. Wrap in Save/Restore.</summary>
    public void ApplyTransform(SKCanvas canvas)
    {
        canvas.Translate(Region.Left, Region.Top);
        if (Rotated) canvas.RotateDegrees(180, Region.Width / 2, Region.Height / 2);
    }

    /// <summary>A canvas point in the region's own coordinates.</summary>
    public SKPoint ToLocal(SKPoint p) =>
        Rotated ? new SKPoint(Region.Right - p.X, Region.Bottom - p.Y) : new SKPoint(p.X - Region.Left, p.Y - Region.Top);

    /// <summary>The canvas point lies in these controls' region.</summary>
    public bool Contains(SKPoint p) => Region.Contains(p);

    // ------------------------------------------------------------------ touch

    /// <summary>
    /// The buttons held by these touches (canvas points, by touch id), one bit per <see cref="Button"/>. With the
    /// joystick, the first touch to land on it holds it until it lifts, wherever it slides.
    /// </summary>
    public int Hit(IEnumerable<(long Id, SKPoint Point)> touches)
    {
        if (!ButtonsVisible)
        {
            ReleaseStick();
            return 0;
        }
        var local = touches.Select(t => (t.Id, Point: ToLocal(t.Point))).ToList();
        if (Directions == DirectionControl.Joystick && _dpadReach > 0)
        {
            if (_stickTouch is { } held && !local.Exists(t => t.Id == held)) ReleaseStick();
            if (_stickTouch is null)
                foreach (var (id, p) in local)
                    if (Distance(p, DPad) <= _dpadReach && ShoulderAt(p) is null)
                    {
                        _stickTouch = id;
                        break;
                    }
        }

        int mask = 0;
        foreach (var (id, p) in local) mask |= id == _stickTouch ? HitStick(p) : Hit(p);
        return mask;
    }

    private void ReleaseStick()
    {
        _stickTouch = null;
        StickOffset = SKPoint.Empty;
    }

    /// <summary>The joystick's directions for the thumb holding it; moves the knob after the thumb.</summary>
    private int HitStick(SKPoint p)
    {
        var center = DPad;
        float dx = p.X - center.X, dy = p.Y - center.Y;
        float distance = MathF.Sqrt(dx * dx + dy * dy);
        float travel = StickTravel;
        StickOffset = distance > travel ? new SKPoint(dx * travel / distance, dy * travel / distance) : new SKPoint(dx, dy);
        return distance < DPadRadius * 0.25f ? 0 : DirectionBits(dx, dy, distance); // a dead zone in the middle
    }

    /// <summary>How far the knob's center moves from the joystick's.</summary>
    private float StickTravel => DPadRadius * 0.6f;

    /// <summary>45-degree zones on the diagonals: both directions when the angle is between the axes.</summary>
    private static int DirectionBits(float dx, float dy, float distance)
    {
        const float Sin22 = 0.383f;
        int mask = 0;
        if (dx > distance * Sin22) mask |= Bit(Button.Right);
        if (dx < -distance * Sin22) mask |= Bit(Button.Left);
        if (dy > distance * Sin22) mask |= Bit(Button.Down);
        if (dy < -distance * Sin22) mask |= Bit(Button.Up);
        return mask;
    }

    private int Hit(SKPoint p)
    {
        // L and R first: the D-pad's generous reach would otherwise take a shoulder beside it.
        if (ShoulderAt(p) is { } shoulder) return InputBits(shoulder.Input);

        if (_dpadReach > 0)
        {
            var center = DPad;
            float dx = p.X - center.X, dy = p.Y - center.Y;
            float distance = MathF.Sqrt(dx * dx + dy * dy);
            if (distance <= _dpadReach)
            {
                // A second thumb on the joystick does nothing; the D-pad ignores its very middle.
                if (Directions == DirectionControl.Joystick || distance < DPadRadius * 0.15f) return 0;
                return DirectionBits(dx, dy, distance);
            }
        }

        // A thumb across A and B presses both: on the skin's "ab" area, or else near the middle between them.
        if (_items.Find(c => c.Input == SkinInput.AB) is { } both)
        {
            if (TouchContains(both, p)) return Bit(Button.A) | Bit(Button.B);
        }
        else if (_items.Find(c => c.Input == SkinInput.A) is { } a && _items.Find(c => c.Input == SkinInput.B) is { } b)
        {
            float radius = Math.Min(a.Radius, b.Radius);
            var between = new SKPoint((a.Center.X + b.Center.X) / 2, (a.Center.Y + b.Center.Y) / 2);
            bool adjacent = Distance(a.Center, b.Center) <= (a.Radius + b.Radius) * 1.6f;
            if (adjacent && Distance(p, between) <= radius * 0.5f) return Bit(Button.A) | Bit(Button.B);
        }

        // Otherwise the nearest button whose touch area holds the point.
        Control? best = null;
        float bestDistance = float.MaxValue;
        foreach (var control in _items)
        {
            if (control.Type != SkinElementType.Button || control.Input is SkinInput.None or SkinInput.AB || !TouchContains(control, p)) continue;
            float distance = Distance(p, control.Center);
            if (distance < bestDistance) (best, bestDistance) = (control, distance);
        }
        return best is null ? 0 : InputBits(best.Input);
    }

    /// <summary>The L or R button whose touch area holds the point, if the game has them.</summary>
    private Control? ShoulderAt(SKPoint p)
    {
        if (!HasShoulders) return null;
        foreach (var control in _items)
            if (control.Type == SkinElementType.Button && control.Input is SkinInput.L or SkinInput.R && TouchContains(control, p))
                return control;
        return null;
    }

    /// <summary>Round controls are touched inside their (stretched) circle, the others inside their rectangle.</summary>
    private static bool TouchContains(Control control, SKPoint p)
    {
        var touch = control.Touch;
        if (!touch.Contains(p)) return false;
        if (control.Shape != SkinShape.Circle) return true;
        float nx = (p.X - touch.MidX) / (touch.Width / 2), ny = (p.Y - touch.MidY) / (touch.Height / 2);
        return nx * nx + ny * ny <= 1;
    }

    private static int InputBits(SkinInput input) => input switch
    {
        SkinInput.A => Bit(Button.A),
        SkinInput.B => Bit(Button.B),
        SkinInput.Select => Bit(Button.Select),
        SkinInput.Start => Bit(Button.Start),
        SkinInput.AB => Bit(Button.A) | Bit(Button.B),
        SkinInput.L => Bit(Button.L),
        SkinInput.R => Bit(Button.R),
        _ => 0,
    };

    /// <summary>The canvas point lies on the game's picture (tapping the other player's picture switches the sound to it).</summary>
    public bool HitScreen(SKPoint p) => Region.Contains(p) && Screen.Contains(ToLocal(p));

    public bool HitPause(SKPoint p) =>
        ShowPause && _items.Find(c => c.Type == SkinElementType.Pause) is { } pause && pause.Touch.Contains(ToLocal(p));

    public bool HitFastForward(SKPoint p) =>
        ButtonsVisible && ShowFastForward && _items.Find(c => c.Type == SkinElementType.FastForward) is { } button && button.Touch.Contains(ToLocal(p));

    /// <summary>
    /// The space across <paramref name="area"/> between the pause and fast-forward buttons that reach into it, for a line
    /// of text: the widest gap they leave. Only for controls that aren't rotated.
    /// </summary>
    public SKRect ClearOfCornerButtons(SKRect area)
    {
        var buttons = _items.Where(c => (c.Type == SkinElementType.Pause && ShowPause)
                || (c.Type == SkinElementType.FastForward && ButtonsVisible && ShowFastForward))
            .Select(c => c.Rect).Where(r => r.IntersectsWith(area)).OrderBy(r => r.Left);
        var widest = SKRect.Create(area.Left, area.Top, 0, area.Height);
        float left = area.Left;
        foreach (var button in buttons)
        {
            if (button.Left - left > widest.Width) widest = new SKRect(left, area.Top, button.Left, area.Bottom);
            left = Math.Max(left, button.Right);
        }
        return area.Right - left > widest.Width ? new SKRect(left, area.Top, area.Right, area.Bottom) : widest;
    }

    private static int Bit(Button button) => 1 << (int)button;
    private static bool Has(int mask, Button button) => (mask & Bit(button)) != 0;
    private static float Distance(SKPoint a, SKPoint b) => SKPoint.Distance(a, b);
    private static SKRect Inflate(SKRect rect, float by) => SKRect.Inflate(rect, by, by);

    // ------------------------------------------------------------------ drawing

    private static readonly SKColor Lime = SKColor.Parse("#C5F802");
    private static readonly SKColor OnLime = SKColor.Parse("#121212");
    private static readonly SKSamplingOptions Smooth = new(SKFilterMode.Linear, SKMipmapMode.None);

    /// <summary>The colors controls are drawn in: the app's for the theme, replaced by any the skin sets.</summary>
    private readonly record struct Palette(SKColor Fill, SKColor Edge, SKColor Ink, SKColor Accent, SKColor OnAccent, SKColor Knob)
    {
        public static Palette For(bool dark, SkinColors? skin)
        {
            var palette = new Palette(
                dark ? SKColor.Parse("#25262B") : SKColor.Parse("#E9E1C9"),
                dark ? SKColor.Parse("#4A4B50") : SKColor.Parse("#BFB699"),
                dark ? SKColor.Parse("#F5F5F2") : SKColor.Parse("#161515"),
                Lime, OnLime,
                dark ? SKColor.Parse("#33343A") : SKColor.Parse("#F6F1E2"));
            if (skin is null) return palette;
            return palette with
            {
                Fill = Color(skin.Fill) ?? palette.Fill,
                Edge = Color(skin.Edge) ?? palette.Edge,
                Ink = Color(skin.Ink) ?? palette.Ink,
                Accent = Color(skin.Accent) ?? palette.Accent,
                OnAccent = Color(skin.OnAccent) ?? palette.OnAccent,
                Knob = Color(skin.Fill) ?? palette.Knob,
            };
        }
    }

    private static SKColor? Color(uint? argb) => argb is { } value ? new SKColor(value) : null;

    /// <summary>The color that marks the game being heard, in split screen.</summary>
    public SKColor Accent => Color(Skin?.Definition.Colors.Accent) ?? Lime;

    /// <summary>
    /// The skin's background: its color over the whole region, then its image where the layout lands. Draw it before the
    /// picture and the controls. Nothing without a skin (the page's own background shows).
    /// </summary>
    public void DrawBackground(SKCanvas canvas)
    {
        if (Skin is not { } skin) return;
        canvas.Save();
        ApplyTransform(canvas);
        if (Color(skin.Definition.Colors.Background) is { } color)
        {
            using var paint = new SKPaint { Color = color };
            canvas.DrawRect(SKRect.Create(Region.Width, Region.Height), paint);
        }
        if (skin.Image(_skinLayout?.Background) is { } image) canvas.DrawImage(image, _skinBounds, Smooth);
        canvas.Restore();
    }

    /// <param name="fastForwardLocked">Fast-forward stays on without holding (double-tapped): a ring around its button.</param>
    public void Draw(SKCanvas canvas, int pressed, bool fastForward, float opacity, bool dark, bool fastForwardLocked = false)
    {
        var colors = Palette.For(dark, Skin?.Definition.Colors);
        float u = _unit;

        canvas.Save();
        ApplyTransform(canvas);
        using var layer = new SKPaint { Color = SKColors.White.WithAlpha((byte)(Math.Clamp(opacity, 0, 1) * 255)) };
        canvas.SaveLayer(layer);
        using var fillPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        using var edgePaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f * u, Color = colors.Edge };
        using var font = new SKFont(SKTypeface.FromFamilyName("sans-serif", SKFontStyle.Bold), 18 * u);
        using var textPaint = new SKPaint { IsAntialias = true };

        foreach (var control in _items)
        {
            switch (control.Type)
            {
                case SkinElementType.DPad when ButtonsVisible:
                    if (Directions == DirectionControl.Joystick) DrawJoystick(control);
                    else DrawDPad(control);
                    break;
                case SkinElementType.Button when ButtonsVisible:
                    DrawButton(control, (pressed & InputBits(control.Input)) == InputBits(control.Input) && InputBits(control.Input) != 0);
                    break;
                case SkinElementType.Pause when ShowPause:
                    if (!DrawImage(control, down: false)) DrawPause(control.Rect);
                    break;
                case SkinElementType.FastForward when ButtonsVisible && ShowFastForward:
                    if (!DrawImage(control, fastForward)) DrawFastForward(control.Rect);
                    if (fastForwardLocked)
                    {
                        using var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.5f * u, Color = colors.Accent };
                        canvas.DrawOval(SKRect.Inflate(control.Rect, 4 * u, 4 * u), ring);
                    }
                    break;
            }
        }

        canvas.Restore(); // the layer
        canvas.Restore(); // the transform

        // The skin's image for a control, pressed or tinted with the accent while down; false when it has none.
        bool DrawImage(Control control, bool down)
        {
            var element = control.Element;
            if (Skin?.Image(element?.Image) is not { } image) return false;
            if (down && Skin.Image(element!.PressedImage) is { } pressedImage)
            {
                canvas.DrawImage(pressedImage, control.Rect, Smooth);
                return true;
            }
            if (!down)
            {
                canvas.DrawImage(image, control.Rect, Smooth);
                return true;
            }
            DrawTinted(image, control.Rect);
            return true;
        }

        // The image with the accent laid over its opaque pixels only.
        void DrawTinted(SKImage image, SKRect rect)
        {
            canvas.SaveLayer(rect, null);
            canvas.DrawImage(image, rect, Smooth);
            using var tint = new SKPaint { Color = colors.Accent.WithAlpha(150), BlendMode = SKBlendMode.SrcATop };
            canvas.DrawRect(rect, tint);
            canvas.Restore();
        }

        // D-pad: the skin's image with its pressed arms, or a rounded cross whose pressed arms light up.
        void DrawDPad(Control control)
        {
            var center = control.Center;
            float r = control.Radius, arm = r * 0.62f, armLength = r - arm / 2;
            (Button Button, SkinDirection Direction, SKRect Rect)[] arms =
            [
                (Button.Left, SkinDirection.Left, SKRect.Create(center.X - r, center.Y - arm / 2, armLength, arm)),
                (Button.Right, SkinDirection.Right, SKRect.Create(center.X + arm / 2, center.Y - arm / 2, armLength, arm)),
                (Button.Up, SkinDirection.Up, SKRect.Create(center.X - arm / 2, center.Y - r, arm, armLength)),
                (Button.Down, SkinDirection.Down, SKRect.Create(center.X - arm / 2, center.Y + arm / 2, arm, armLength)),
            ];

            if (Skin?.Image(control.Element?.Image) is { } image)
            {
                canvas.DrawImage(image, control.Rect, Smooth);
                foreach (var (button, direction, armRect) in arms)
                {
                    if (!Has(pressed, button)) continue;
                    if (control.Element!.DirectionImages?.GetValueOrDefault(direction) is { } name && Skin.Image(name) is { } armImage)
                        canvas.DrawImage(armImage, control.Rect, Smooth);
                    else
                    {
                        fillPaint.Color = colors.Accent.WithAlpha(130);
                        canvas.DrawRoundRect(armRect, 8 * u, 8 * u, fillPaint);
                    }
                }
                return;
            }

            var horizontal = SKRect.Create(center.X - r, center.Y - arm / 2, 2 * r, arm);
            var vertical = SKRect.Create(center.X - arm / 2, center.Y - r, arm, 2 * r);
            // The outline: both arms a little larger in the edge color, then the fill on top (no seam where they cross).
            float outline = edgePaint.StrokeWidth;
            fillPaint.Color = colors.Edge;
            canvas.DrawRoundRect(SKRect.Inflate(horizontal, outline, outline), 9 * u, 9 * u, fillPaint);
            canvas.DrawRoundRect(SKRect.Inflate(vertical, outline, outline), 9 * u, 9 * u, fillPaint);
            fillPaint.Color = colors.Fill;
            canvas.DrawRoundRect(horizontal, 8 * u, 8 * u, fillPaint);
            canvas.DrawRoundRect(vertical, 8 * u, 8 * u, fillPaint);
            fillPaint.Color = colors.Accent;
            foreach (var (button, _, armRect) in arms)
                if (Has(pressed, button)) canvas.DrawRoundRect(armRect, 8 * u, 8 * u, fillPaint);
        }

        // Joystick: a round base with an arrow at each side, lit while the stick leans that way, and the knob on top.
        // Always drawn, also on skins: a D-pad image doesn't show where a stick leans.
        void DrawJoystick(Control control)
        {
            var center = control.Center;
            float r = control.Radius;
            fillPaint.Color = colors.Fill;
            canvas.DrawCircle(center, r, fillPaint);
            canvas.DrawCircle(center, r, edgePaint);

            float tip = r * 0.92f, depth = r * 0.16f, half = r * 0.13f;
            (Button Button, float X, float Y)[] arrows = [(Button.Up, 0, -1), (Button.Down, 0, 1), (Button.Left, -1, 0), (Button.Right, 1, 0)];
            foreach (var (button, x, y) in arrows)
            {
                fillPaint.Color = Has(pressed, button) ? colors.Accent : colors.Edge;
                var point = new SKPoint(center.X + x * tip, center.Y + y * tip);
                var back = new SKPoint(center.X + x * (tip - depth), center.Y + y * (tip - depth));
                using var builder = new SKPathBuilder();
                builder.MoveTo(point.X, point.Y);
                builder.LineTo(back.X + y * half, back.Y + x * half);
                builder.LineTo(back.X - y * half, back.Y - x * half);
                builder.Close();
                using var arrow = builder.Detach();
                canvas.DrawPath(arrow, fillPaint);
            }

            var knob = new SKPoint(center.X + StickOffset.X, center.Y + StickOffset.Y);
            float knobRadius = r * 0.45f;
            fillPaint.Color = StickHeld ? colors.Accent : colors.Knob;
            canvas.DrawCircle(knob, knobRadius, fillPaint);
            canvas.DrawCircle(knob, knobRadius, edgePaint);
            // A ring on the knob, like a thumb grip.
            using var grip = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f * u, Color = StickHeld ? colors.OnAccent.WithAlpha(90) : colors.Edge };
            canvas.DrawCircle(knob, knobRadius * 0.6f, grip);
        }

        void DrawButton(Control control, bool down)
        {
            if (DrawImage(control, down)) return;
            var rect = control.Rect;
            string label = control.Element?.Label ?? control.Input switch
            {
                SkinInput.A => "A",
                SkinInput.B => "B",
                SkinInput.Select => "SELECT",
                SkinInput.Start => "START",
                SkinInput.AB => "A+B",
                SkinInput.L => "L",
                SkinInput.R => "R",
                _ => "",
            };
            fillPaint.Color = down ? colors.Accent : colors.Fill;
            textPaint.Color = down ? colors.OnAccent : colors.Ink;
            switch (control.Shape)
            {
                case SkinShape.Circle:
                    canvas.DrawOval(rect, fillPaint);
                    canvas.DrawOval(rect, edgePaint);
                    font.Size = control.Radius * (label.Length > 1 ? 0.5f : 0.8f);
                    break;
                default:
                    float corner = control.Shape == SkinShape.Pill ? rect.Height / 2 : Math.Min(rect.Width, rect.Height) * 0.2f;
                    canvas.DrawRoundRect(rect, corner, corner, fillPaint);
                    canvas.DrawRoundRect(rect, corner, corner, edgePaint);
                    font.Size = rect.Height * 0.42f;
                    break;
            }
            if (label.Length > 0) canvas.DrawText(label, rect.MidX, rect.MidY + font.Size * 0.36f, SKTextAlign.Center, font, textPaint);
        }

        // Pause: two bars in a circle.
        void DrawPause(SKRect pause)
        {
            fillPaint.Color = colors.Fill;
            canvas.DrawOval(pause, fillPaint);
            canvas.DrawOval(pause, edgePaint);
            fillPaint.Color = colors.Ink;
            float bar = pause.Width * 0.12f, barHeight = pause.Height * 0.4f;
            canvas.DrawRoundRect(SKRect.Create(pause.MidX - bar * 1.6f, pause.MidY - barHeight / 2, bar, barHeight), bar / 3, bar / 3, fillPaint);
            canvas.DrawRoundRect(SKRect.Create(pause.MidX + bar * 0.6f, pause.MidY - barHeight / 2, bar, barHeight), bar / 3, bar / 3, fillPaint);
        }

        // Fast-forward: two triangles pointing right, lit while held.
        void DrawFastForward(SKRect button)
        {
            fillPaint.Color = fastForward ? colors.Accent : colors.Fill;
            canvas.DrawOval(button, fillPaint);
            canvas.DrawOval(button, edgePaint);
            fillPaint.Color = fastForward ? colors.OnAccent : colors.Ink;
            float t = Math.Min(button.Width, button.Height) * 0.2f, cy = button.MidY;
            using var builder = new SKPathBuilder();
            for (int i = 0; i < 2; i++)
            {
                float x = button.MidX - t + i * t;
                builder.MoveTo(x, cy - t);
                builder.LineTo(x + t, cy);
                builder.LineTo(x, cy + t);
                builder.Close();
            }
            using var arrows = builder.Detach();
            canvas.DrawPath(arrows, fillPaint);
        }
    }
}
