using AcidBoy.Core;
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
/// Portrait puts the screen on top and the controls below it; landscape puts the screen in the middle with the D-pad
/// on the left and A/B on the right.
/// <para>
/// It lays out inside a <see cref="Region"/> of the canvas: the whole canvas for one player, or half of it for each
/// player of two linked games. A region can be <see cref="Rotated"/> by 180 degrees, so a second player sitting
/// opposite sees their Game Boy the right way up. The layout rectangles (<see cref="Screen"/>, ...) are in the
/// region's own coordinates: draw them after <see cref="ApplyTransform"/>. Hit tests take canvas points.
/// </para>
/// </summary>
public sealed class TouchControls
{
    private float _unit = 1; // one density-independent point in pixels
    private DirectionControl _directions;
    private long? _stickTouch; // the touch holding the joystick, wherever it has moved since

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

    public SKRect Screen { get; private set; }
    public SKPoint DPad { get; private set; }
    public float DPadRadius { get; private set; }
    public SKPoint A { get; private set; }
    public SKPoint B { get; private set; }
    public float ButtonRadius { get; private set; }
    public SKRect Select { get; private set; }
    public SKRect Start { get; private set; }
    public SKRect Pause { get; private set; }
    /// <summary>Held to fast-forward; next to <see cref="Pause"/>, shown with the other buttons.</summary>
    public SKRect FastForward { get; private set; }
    public bool ButtonsVisible { get; private set; } = true;

    /// <summary>Lays out one player's controls over the whole canvas.</summary>
    public void Layout(float width, float height, int frameWidth, int frameHeight, float density, bool buttonsVisible) =>
        Layout(SKRect.Create(width, height), rotated: false, frameWidth, frameHeight, density, buttonsVisible);

    /// <summary>
    /// Lays out inside <paramref name="region"/>. <paramref name="portrait"/> forces the portrait layout (each half of a
    /// landscape screen is about square, and the portrait layout suits it best).
    /// </summary>
    public void Layout(SKRect region, bool rotated, int frameWidth, int frameHeight, float density, bool buttonsVisible,
                       bool portrait = false, bool showPause = true, bool showFastForward = true)
    {
        Region = region;
        Rotated = rotated;
        ShowPause = showPause;
        ShowFastForward = showFastForward;
        float width = region.Width, height = region.Height;
        float u = _unit = Math.Max(density, 1);
        ButtonsVisible = buttonsVisible;
        float pauseSize = 40 * u;
        Pause = SKRect.Create(width - pauseSize - 10 * u, 10 * u, pauseSize, pauseSize);
        FastForward = SKRect.Create(Pause.Left - pauseSize - 12 * u, Pause.Top, pauseSize, pauseSize);

        if (portrait || width <= height) LayoutPortrait(width, height, frameWidth, frameHeight, u, pauseSize);
        else LayoutLandscape(width, height, frameWidth, frameHeight, u, pauseSize);
    }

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

    private void LayoutPortrait(float width, float height, int frameWidth, int frameHeight, float u, float pauseSize)
    {
        float top = Pause.Bottom + 14 * u;
        float maxHeight = ButtonsVisible ? height * 0.52f - top : height - top - 16 * u;
        var (w, h) = Fit(frameWidth, frameHeight, width - 16 * u, maxHeight);
        Screen = SKRect.Create((width - w) / 2, ButtonsVisible ? top : top + (maxHeight - h) / 2, w, h);

        float areaTop = Screen.Bottom + 20 * u, areaBottom = height - 16 * u;
        float area = Math.Max(areaBottom - areaTop, 1);
        float r = DPadRadius = Math.Min(width * 0.17f, area * 0.28f);
        DPad = new SKPoint(width * 0.25f, areaTop + area * 0.42f);
        ButtonRadius = r * 0.55f;
        A = new SKPoint(width * 0.84f, DPad.Y - r * 0.35f);
        B = new SKPoint(A.X - ButtonRadius * 2.3f, DPad.Y + r * 0.3f);

        float pillWidth = 72 * u, pillHeight = 26 * u, pillY = Math.Min(areaBottom - pillHeight, DPad.Y + r * 1.25f);
        Select = SKRect.Create(width / 2 - pillWidth - 10 * u, pillY, pillWidth, pillHeight);
        Start = SKRect.Create(width / 2 + 10 * u, pillY, pillWidth, pillHeight);
    }

    private void LayoutLandscape(float width, float height, int frameWidth, int frameHeight, float u, float pauseSize)
    {
        float side = ButtonsVisible ? Math.Min(width * 0.24f, height * 0.62f) : pauseSize + 20 * u;
        var (w, h) = Fit(frameWidth, frameHeight, width - 2 * side, height - 16 * u);
        Screen = SKRect.Create((width - w) / 2, (height - h) / 2, w, h);

        float r = DPadRadius = Math.Min(side * 0.4f, height * 0.22f);
        float centerY = height * 0.52f;
        DPad = new SKPoint(side / 2, centerY);
        ButtonRadius = r * 0.5f;
        float right = width - side / 2;
        A = new SKPoint(right + ButtonRadius * 1.2f, centerY - r * 0.3f);
        B = new SKPoint(right - ButtonRadius * 1.2f, centerY + r * 0.3f);

        float pillWidth = 72 * u, pillHeight = 26 * u, pillY = height - pillHeight - 14 * u;
        Select = SKRect.Create(side / 2 - pillWidth / 2, pillY, pillWidth, pillHeight);
        Start = SKRect.Create(right - pillWidth / 2, pillY, pillWidth, pillHeight);
    }

    /// <summary>Whole-number scaling keeps every pixel the same size; it is used when it fills at least 2x.</summary>
    private static (float Width, float Height) Fit(int frameWidth, int frameHeight, float maxWidth, float maxHeight)
    {
        float scale = Math.Min(maxWidth / frameWidth, maxHeight / frameHeight);
        if (MathF.Floor(scale) >= 2) scale = MathF.Floor(scale);
        scale = Math.Max(scale, 0.1f);
        return (frameWidth * scale, frameHeight * scale);
    }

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
        if (Directions == DirectionControl.Joystick)
        {
            if (_stickTouch is { } held && !local.Exists(t => t.Id == held)) ReleaseStick();
            if (_stickTouch is null)
                foreach (var (id, p) in local)
                    if (Distance(p, DPad) <= DPadRadius * 1.45f)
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
        float dx = p.X - DPad.X, dy = p.Y - DPad.Y;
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
        float dx = p.X - DPad.X, dy = p.Y - DPad.Y;
        float distance = MathF.Sqrt(dx * dx + dy * dy);
        if (distance <= DPadRadius * 1.45f)
        {
            // A second thumb on the joystick does nothing; the D-pad ignores its very middle.
            if (Directions == DirectionControl.Joystick || distance < DPadRadius * 0.15f) return 0;
            return DirectionBits(dx, dy, distance);
        }

        var between = new SKPoint((A.X + B.X) / 2, (A.Y + B.Y) / 2);
        if (Distance(p, between) <= ButtonRadius * 0.5f) return Bit(Button.A) | Bit(Button.B); // a thumb across both
        if (Distance(p, A) <= ButtonRadius * 1.35f && Distance(p, A) <= Distance(p, B)) return Bit(Button.A);
        if (Distance(p, B) <= ButtonRadius * 1.35f) return Bit(Button.B);

        float slack = 12 * _unit;
        if (Inflate(Select, slack).Contains(p)) return Bit(Button.Select);
        if (Inflate(Start, slack).Contains(p)) return Bit(Button.Start);
        return 0;
    }

    /// <summary>The canvas point lies on the game's picture (tapping the other player's picture switches the sound to it).</summary>
    public bool HitScreen(SKPoint p) => Region.Contains(p) && Screen.Contains(ToLocal(p));

    public bool HitPause(SKPoint p) => ShowPause && Inflate(Pause, 8 * _unit).Contains(ToLocal(p));

    public bool HitFastForward(SKPoint p) => ButtonsVisible && ShowFastForward && Inflate(FastForward, 6 * _unit).Contains(ToLocal(p));

    private static int Bit(Button button) => 1 << (int)button;
    private static bool Has(int mask, Button button) => (mask & Bit(button)) != 0;
    private static float Distance(SKPoint a, SKPoint b) => SKPoint.Distance(a, b);
    private static SKRect Inflate(SKRect rect, float by) => SKRect.Inflate(rect, by, by);

    // ------------------------------------------------------------------ drawing

    private static readonly SKColor Lime = SKColor.Parse("#C5F802");
    private static readonly SKColor OnLime = SKColor.Parse("#121212");

    /// <param name="fastForwardLocked">Fast-forward stays on without holding (double-tapped): a ring around its button.</param>
    public void Draw(SKCanvas canvas, int pressed, bool fastForward, float opacity, bool dark, bool fastForwardLocked = false)
    {
        var fill = dark ? SKColor.Parse("#25262B") : SKColor.Parse("#E9E1C9");
        var edge = dark ? SKColor.Parse("#4A4B50") : SKColor.Parse("#BFB699");
        var ink = dark ? SKColor.Parse("#F5F5F2") : SKColor.Parse("#161515");
        float u = _unit;

        canvas.Save();
        ApplyTransform(canvas);
        using var layer = new SKPaint { Color = SKColors.White.WithAlpha((byte)(Math.Clamp(opacity, 0, 1) * 255)) };
        canvas.SaveLayer(layer);
        using var fillPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        using var edgePaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f * u, Color = edge };
        using var font = new SKFont(SKTypeface.FromFamilyName("sans-serif", SKFontStyle.Bold), 18 * u);
        using var textPaint = new SKPaint { IsAntialias = true };

        if (ButtonsVisible && Directions == DirectionControl.Joystick) DrawJoystick();
        else if (ButtonsVisible)
        {
            // D-pad: a rounded cross; each pressed arm lights up.
            float r = DPadRadius, arm = r * 0.62f;
            var horizontal = SKRect.Create(DPad.X - r, DPad.Y - arm / 2, 2 * r, arm);
            var vertical = SKRect.Create(DPad.X - arm / 2, DPad.Y - r, arm, 2 * r);
            // The outline: both arms a little larger in the edge color, then the fill on top (no seam where they cross).
            float outline = edgePaint.StrokeWidth;
            fillPaint.Color = edge;
            canvas.DrawRoundRect(SKRect.Inflate(horizontal, outline, outline), 9 * u, 9 * u, fillPaint);
            canvas.DrawRoundRect(SKRect.Inflate(vertical, outline, outline), 9 * u, 9 * u, fillPaint);
            fillPaint.Color = fill;
            canvas.DrawRoundRect(horizontal, 8 * u, 8 * u, fillPaint);
            canvas.DrawRoundRect(vertical, 8 * u, 8 * u, fillPaint);
            fillPaint.Color = Lime;
            float armLength = r - arm / 2;
            if (Has(pressed, Button.Left)) canvas.DrawRoundRect(SKRect.Create(DPad.X - r, DPad.Y - arm / 2, armLength, arm), 8 * u, 8 * u, fillPaint);
            if (Has(pressed, Button.Right)) canvas.DrawRoundRect(SKRect.Create(DPad.X + arm / 2, DPad.Y - arm / 2, armLength, arm), 8 * u, 8 * u, fillPaint);
            if (Has(pressed, Button.Up)) canvas.DrawRoundRect(SKRect.Create(DPad.X - arm / 2, DPad.Y - r, arm, armLength), 8 * u, 8 * u, fillPaint);
            if (Has(pressed, Button.Down)) canvas.DrawRoundRect(SKRect.Create(DPad.X - arm / 2, DPad.Y + arm / 2, arm, armLength), 8 * u, 8 * u, fillPaint);
        }

        if (ButtonsVisible)
        {
            DrawRound(canvas, A, "A", Has(pressed, Button.A));
            DrawRound(canvas, B, "B", Has(pressed, Button.B));

            font.Size = 11 * u;
            DrawPill(canvas, Select, "SELECT", Has(pressed, Button.Select));
            DrawPill(canvas, Start, "START", Has(pressed, Button.Start));
        }

        if (ShowPause)
        {
            // Pause: two bars in a circle.
            fillPaint.Color = fill;
            canvas.DrawOval(Pause, fillPaint);
            canvas.DrawOval(Pause, edgePaint);
            fillPaint.Color = ink;
            float bar = Pause.Width * 0.12f, barHeight = Pause.Height * 0.4f;
            canvas.DrawRoundRect(SKRect.Create(Pause.MidX - bar * 1.6f, Pause.MidY - barHeight / 2, bar, barHeight), bar / 3, bar / 3, fillPaint);
            canvas.DrawRoundRect(SKRect.Create(Pause.MidX + bar * 0.6f, Pause.MidY - barHeight / 2, bar, barHeight), bar / 3, bar / 3, fillPaint);
        }

        if (ButtonsVisible && ShowFastForward)
        {
            // Fast-forward: two triangles pointing right, lit while held.
            fillPaint.Color = fastForward ? Lime : fill;
            canvas.DrawOval(FastForward, fillPaint);
            canvas.DrawOval(FastForward, edgePaint);
            fillPaint.Color = fastForward ? OnLime : ink;
            float t = FastForward.Width * 0.2f, cy = FastForward.MidY;
            using var builder = new SKPathBuilder();
            for (int i = 0; i < 2; i++)
            {
                float x = FastForward.MidX - t + i * t;
                builder.MoveTo(x, cy - t);
                builder.LineTo(x + t, cy);
                builder.LineTo(x, cy + t);
                builder.Close();
            }
            using var arrows = builder.Detach();
            canvas.DrawPath(arrows, fillPaint);
            if (fastForwardLocked)
            {
                using var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.5f * u, Color = Lime };
                canvas.DrawOval(SKRect.Inflate(FastForward, 4 * u, 4 * u), ring);
            }
        }

        canvas.Restore(); // the layer
        canvas.Restore(); // the transform

        // Joystick: a round base with an arrow at each side, lit while the stick leans that way, and the knob on top.
        void DrawJoystick()
        {
            float r = DPadRadius;
            fillPaint.Color = fill;
            canvas.DrawCircle(DPad, r, fillPaint);
            canvas.DrawCircle(DPad, r, edgePaint);

            float tip = r * 0.92f, depth = r * 0.16f, half = r * 0.13f;
            (Button Button, float X, float Y)[] arrows = [(Button.Up, 0, -1), (Button.Down, 0, 1), (Button.Left, -1, 0), (Button.Right, 1, 0)];
            foreach (var (button, x, y) in arrows)
            {
                fillPaint.Color = Has(pressed, button) ? Lime : edge;
                var point = new SKPoint(DPad.X + x * tip, DPad.Y + y * tip);
                var back = new SKPoint(DPad.X + x * (tip - depth), DPad.Y + y * (tip - depth));
                using var builder = new SKPathBuilder();
                builder.MoveTo(point.X, point.Y);
                builder.LineTo(back.X + y * half, back.Y + x * half);
                builder.LineTo(back.X - y * half, back.Y - x * half);
                builder.Close();
                using var arrow = builder.Detach();
                canvas.DrawPath(arrow, fillPaint);
            }

            var knob = new SKPoint(DPad.X + StickOffset.X, DPad.Y + StickOffset.Y);
            float knobRadius = r * 0.45f;
            fillPaint.Color = StickHeld ? Lime : (dark ? SKColor.Parse("#33343A") : SKColor.Parse("#F6F1E2"));
            canvas.DrawCircle(knob, knobRadius, fillPaint);
            canvas.DrawCircle(knob, knobRadius, edgePaint);
            // A ring on the knob, like a thumb grip.
            using var grip = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f * u, Color = StickHeld ? OnLime.WithAlpha(90) : edge };
            canvas.DrawCircle(knob, knobRadius * 0.6f, grip);
        }

        void DrawRound(SKCanvas c, SKPoint center, string label, bool down)
        {
            fillPaint.Color = down ? Lime : fill;
            c.DrawCircle(center, ButtonRadius, fillPaint);
            c.DrawCircle(center, ButtonRadius, edgePaint);
            font.Size = ButtonRadius * 0.8f;
            textPaint.Color = down ? OnLime : ink;
            c.DrawText(label, center.X, center.Y + font.Size * 0.36f, SKTextAlign.Center, font, textPaint);
        }

        void DrawPill(SKCanvas c, SKRect rect, string label, bool down)
        {
            fillPaint.Color = down ? Lime : fill;
            c.DrawRoundRect(rect, rect.Height / 2, rect.Height / 2, fillPaint);
            c.DrawRoundRect(rect, rect.Height / 2, rect.Height / 2, edgePaint);
            textPaint.Color = down ? OnLime : ink;
            c.DrawText(label, rect.MidX, rect.MidY + font.Size * 0.36f, SKTextAlign.Center, font, textPaint);
        }
    }
}
