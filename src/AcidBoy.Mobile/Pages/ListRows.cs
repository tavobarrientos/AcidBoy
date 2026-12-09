namespace AcidBoy.Mobile.Pages;

/// <summary>
/// Grouped list rows for the online pages: a rounded panel of rows split by hairlines, each with a title, an optional
/// detail line and something on the right (a chevron, a tag or a small button). Quieter than a stack of big buttons.
/// </summary>
internal static class ListRows
{
    /// <summary>Rows in one rounded panel, with a hairline between them.</summary>
    public static Border Group(IEnumerable<View> rows)
    {
        var stack = new VerticalStackLayout { Spacing = 0 };
        foreach (var row in rows)
        {
            if (stack.Children.Count > 0) stack.Children.Add(Separator());
            stack.Children.Add(row);
        }
        var panel = new Border
        {
            Content = stack, StrokeThickness = 1, Padding = 0,
            StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 16 },
        };
        panel.SetAppThemeColor(VisualElement.BackgroundColorProperty, Theme.Light.Panel, Theme.Dark.Panel);
        panel.SetAppThemeColor(Border.StrokeProperty, Theme.Light.Line, Theme.Dark.Line);
        return panel;
    }

    /// <summary>
    /// One row. <paramref name="tap"/> makes the whole row a target (with a chevron unless <paramref name="trailing"/>
    /// is given); <paramref name="destructive"/> colors the title for actions such as signing out.
    /// </summary>
    public static Grid Row(string title, string? detail = null, View? trailing = null, Action? tap = null,
        bool destructive = false, bool dot = false)
    {
        var titleLabel = Theme.Text(title, 16, bold: true);
        if (destructive) titleLabel.TextColor = Colors.IndianRed;
        var text = new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center };
        if (dot)
        {
            // The one in use: a lime dot before the title.
            var mark = new Microsoft.Maui.Controls.Shapes.Ellipse
            {
                WidthRequest = 9, HeightRequest = 9, Fill = Theme.Lime, VerticalOptions = LayoutOptions.Center,
                Margin = new Thickness(0, 0, 8, 0),
            };
            text.Children.Add(new HorizontalStackLayout { Children = { mark, titleLabel } });
        }
        else text.Children.Add(titleLabel);
        if (detail is { Length: > 0 })
        {
            var detailLabel = Theme.Text(detail, 13, soft: true);
            detailLabel.LineBreakMode = LineBreakMode.TailTruncation;
            text.Children.Add(detailLabel);
        }

        var grid = new Grid
        {
            Padding = new Thickness(16, 12), ColumnSpacing = 12, MinimumHeightRequest = 56,
            ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)],
        };
        grid.Add(text);
        if ((trailing ?? (tap is not null ? Chevron() : null)) is { } right)
        {
            right.VerticalOptions = LayoutOptions.Center;
            grid.Add(right, 1);
        }
        if (tap is not null)
        {
            var gesture = new TapGestureRecognizer();
            gesture.Tapped += (_, _) => tap();
            grid.GestureRecognizers.Add(gesture);
            SemanticProperties.SetDescription(grid, detail is null ? title : $"{title}, {detail}");
        }
        return grid;
    }

    /// <summary>A short accent label for a row's right side ("IN USE").</summary>
    public static Label Tag(string text)
    {
        var label = Theme.Text(text.ToUpperInvariant(), 11, bold: true);
        label.SetAppThemeColor(Label.TextColorProperty, Theme.Light.Accent, Theme.Dark.Accent);
        return label;
    }

    /// <summary>A compact pill button, for a row's right side or next to a text box.</summary>
    public static Button SmallButton(string text, Action onClick, bool primary = false)
    {
        var button = new Button
        {
            Text = text, FontFamily = Theme.FontBold, FontSize = 14, CornerRadius = 18, HeightRequest = 36,
            Padding = new Thickness(16, 0), MinimumWidthRequest = 72,
        };
        if (primary)
        {
            button.BackgroundColor = Theme.Lime;
            button.TextColor = Theme.OnLime;
        }
        else
        {
            button.BorderWidth = 1.5;
            button.BackgroundColor = Colors.Transparent;
            button.SetAppThemeColor(Button.TextColorProperty, Theme.Light.Ink, Theme.Dark.Ink);
            button.SetAppThemeColor(Button.BorderColorProperty, Theme.Light.Line, Theme.Dark.Soft);
        }
        button.Clicked += (_, _) => onClick();
        return button;
    }

    /// <summary>A text box with a compact button beside it, in a panel like the rows.</summary>
    public static Border InputRow(Entry entry, Button button)
    {
        var grid = new Grid
        {
            Padding = new Thickness(16, 6, 10, 6), ColumnSpacing = 10,
            ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)],
        };
        entry.VerticalOptions = button.VerticalOptions = LayoutOptions.Center;
        grid.Add(Detach(entry));
        grid.Add(button, 1);
        return Group([grid]);
    }

    /// <summary>
    /// Takes a view out of the container it was in, so a page that keeps its text boxes across rebuilds (to keep
    /// what was typed) can put them in new rows: Android refuses a view that still has a parent.
    /// </summary>
    public static T Detach<T>(T view) where T : View
    {
        switch (view.Parent)
        {
            case Layout layout: layout.Remove(view); break;
            case ContentView content when content.Content == view: content.Content = null; break;
            case Border border when border.Content == view: border.Content = null; break;
        }
        return view;
    }

    private static Label Chevron()
    {
        var chevron = Theme.Text("›", 26, soft: true);
        chevron.Margin = new Thickness(0, -4, 0, 0);
        return chevron;
    }

    private static BoxView Separator()
    {
        var line = new BoxView { HeightRequest = 1, Margin = new Thickness(16, 0, 0, 0) };
        line.SetAppThemeColor(BoxView.ColorProperty, Theme.Light.Line, Theme.Dark.Line);
        return line;
    }
}
