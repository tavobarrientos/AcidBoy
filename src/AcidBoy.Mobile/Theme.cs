namespace AcidBoy.Mobile;

/// <summary>The website's colors (site/src/styles): near-black and lime when dark, cream when light.</summary>
public static class Theme
{
    public const string Font = "OpenSans";
    public const string FontBold = "OpenSansSemibold";

    public sealed record Palette(Color Background, Color Panel, Color Ink, Color Soft, Color Accent, Color Line);

    public static readonly Palette Dark = new(
        Color.FromArgb("#0E0F11"), Color.FromArgb("#17181B"), Color.FromArgb("#F5F5F2"),
        Color.FromArgb("#C3C4BD"), Color.FromArgb("#C5F802"), Color.FromArgb("#2C2D32"));

    public static readonly Palette Light = new(
        Color.FromArgb("#F6F1E2"), Color.FromArgb("#FCF8EC"), Color.FromArgb("#161515"),
        Color.FromArgb("#5B5850"), Color.FromArgb("#4B7A00"), Color.FromArgb("#D8D0B6"));

    /// <summary>Lime with dark text reads well on both themes; used for the main action.</summary>
    public static readonly Color Lime = Color.FromArgb("#C5F802");
    public static readonly Color OnLime = Color.FromArgb("#121212");

    public static bool IsDark => Application.Current?.RequestedTheme != AppTheme.Light;
    public static Palette Current => IsDark ? Dark : Light;

    public static T Background<T>(T view) where T : VisualElement
    {
        view.SetAppThemeColor(VisualElement.BackgroundColorProperty, Light.Background, Dark.Background);
        return view;
    }

    public static Label Text(string text, double size = 16, bool bold = false, bool soft = false)
    {
        var label = new Label { Text = text, FontSize = size, FontFamily = bold ? FontBold : Font, LineBreakMode = LineBreakMode.WordWrap };
        label.SetAppThemeColor(Label.TextColorProperty, soft ? Light.Soft : Light.Ink, soft ? Dark.Soft : Dark.Ink);
        return label;
    }

    public static Button PrimaryButton(string text, Action onClick)
    {
        var button = new Button
        {
            Text = text, FontFamily = FontBold, FontSize = 16, CornerRadius = 22, HeightRequest = 48, Padding = new Thickness(22, 0),
            BackgroundColor = Lime, TextColor = OnLime,
        };
        button.Clicked += (_, _) => onClick();
        return button;
    }

    public static Button SecondaryButton(string text, Action onClick)
    {
        var button = new Button
        {
            Text = text, FontFamily = FontBold, FontSize = 16, CornerRadius = 22, HeightRequest = 48, Padding = new Thickness(22, 0),
            BorderWidth = 1.5, BackgroundColor = Colors.Transparent,
        };
        button.SetAppThemeColor(Button.TextColorProperty, Light.Ink, Dark.Ink);
        button.SetAppThemeColor(Button.BorderColorProperty, Light.Line, Dark.Soft);
        button.Clicked += (_, _) => onClick();
        return button;
    }
}
