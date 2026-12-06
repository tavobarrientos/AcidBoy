using System.Numerics;
using Raylib_cs;

namespace AcidBoy.Desktop.Ui;

/// <summary>One row of a <see cref="MenuScreen"/>.</summary>
internal sealed class MenuItem
{
    public required string Label { get; init; }

    /// <summary>Optional value shown on the right (e.g. "On", "4x").</summary>
    public Func<string>? Value { get; init; }

    /// <summary>Run on Enter / click.</summary>
    public Action? Activate { get; init; }

    /// <summary>Run on Left/Right (-1/+1). Enter and click also adjust (+1) when there is no Activate.</summary>
    public Action<int>? Adjust { get; init; }

    public Func<bool>? Enabled { get; init; }

    /// <summary>Help text shown at the bottom while the item is selected.</summary>
    public string? Hint { get; init; }

    public bool IsEnabled => Enabled?.Invoke() ?? true;
}

/// <summary>
/// A scrollable list of <see cref="MenuItem"/>s with keyboard, gamepad and mouse navigation.
/// Subclasses can rebuild <see cref="Items"/> and intercept input (file browser, key capture).
/// </summary>
internal class MenuScreen
{
    private const int RowHeight = 34;
    private const int HeaderHeight = 64;
    private const int FooterHeight = 64;
    private const int MaxPanelWidth = 720;

    private int _scroll;

    public MenuScreen(string title) => Title = title;

    public string Title { get; protected set; }
    public List<MenuItem> Items { get; } = [];
    public int Selected { get; set; }

    /// <summary>Optional line drawn under the title (e.g. the current folder).</summary>
    public virtual string? Subtitle => Status?.Invoke();

    /// <summary>Optional live subtitle for plain screens (e.g. the link status).</summary>
    public Func<string?>? Status { get; init; }

    /// <summary>Shorten the subtitle from the start ("...older") instead of the end; for paths.</summary>
    protected virtual bool SubtitleIsPath => false;

    /// <summary>Called each time the screen becomes the top of the menu stack.</summary>
    public virtual void OnShow() { }

    /// <summary>Optional callback run when the screen is removed from the stack (e.g. save settings).</summary>
    public Action? Closing { get; init; }

    /// <summary>Called when the screen is removed from the stack.</summary>
    public virtual void OnHide() => Closing?.Invoke();

    /// <summary>Lets subclasses consume input first. Return true to skip the default handling.</summary>
    protected virtual bool HandleInput(MenuSystem menu, UiInput input) => false;

    public void Update(MenuSystem menu, UiInput input)
    {
        if (HandleInput(menu, input)) return;
        if (Items.Count == 0)
        {
            if (input.Back) menu.Pop();
            return;
        }

        Selected = Math.Clamp(Selected, 0, Items.Count - 1);
        int page = Math.Max(1, VisibleRows() - 1);

        if (input.Up) Move(-1);
        if (input.Down) Move(+1);
        if (input.PageUp) MoveTo(Math.Max(0, Selected - page), -1);
        if (input.PageDown) MoveTo(Math.Min(Items.Count - 1, Selected + page), +1);
        if (input.Home) MoveTo(0, +1);
        if (input.End) MoveTo(Items.Count - 1, -1);

        var item = Items[Selected];
        if (item.IsEnabled)
        {
            if (input.Left) item.Adjust?.Invoke(-1);
            if (input.Right) item.Adjust?.Invoke(+1);
            if (input.Confirm) Trigger(item, +1);
        }

        HandleMouse(input);

        if (input.Back) menu.Pop();
    }

    private static void Trigger(MenuItem item, int direction)
    {
        if (item.Activate is not null) item.Activate();
        else item.Adjust?.Invoke(direction);
    }

    private void HandleMouse(UiInput input)
    {
        var list = ListArea();
        if (input.Wheel != 0)
            _scroll = Math.Clamp(_scroll - (int)(input.Wheel * 3), 0, Math.Max(0, Items.Count - VisibleRows()));

        if (!Raylib.CheckCollisionPointRec(input.Mouse, list)) return;
        int row = _scroll + (int)((input.Mouse.Y - list.Y) / RowHeight);
        if (row < 0 || row >= Items.Count) return;

        if (input.MouseMoved || input.Click || input.RightClick) Selected = row;
        var item = Items[row];
        if (!item.IsEnabled) return;
        if (input.Click) Trigger(item, +1);
        else if (input.RightClick) item.Adjust?.Invoke(-1);
    }

    protected void Move(int direction)
    {
        for (int i = 0; i < Items.Count; i++)
        {
            Selected = (Selected + direction + Items.Count) % Items.Count;
            if (Items[Selected].IsEnabled) break;
        }
        EnsureVisible();
    }

    protected void MoveTo(int index, int searchDirection)
    {
        Selected = Math.Clamp(index, 0, Items.Count - 1);
        if (!Items[Selected].IsEnabled) Move(searchDirection);
        EnsureVisible();
    }

    protected void EnsureVisible()
    {
        int rows = VisibleRows();
        if (Selected < _scroll) _scroll = Selected;
        else if (Selected >= _scroll + rows) _scroll = Selected - rows + 1;
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, Items.Count - rows));
    }

    protected void ResetScroll() => _scroll = 0;

    // ------------------------------------------------------------------ layout & drawing

    /// <summary>The panel is at least this many rows tall (room for <see cref="DrawSide"/>).</summary>
    protected virtual int MinRows => 1;

    private Rectangle Panel(int itemCount)
    {
        int screenWidth = Raylib.GetRenderWidth();
        int screenHeight = Raylib.GetRenderHeight();
        float width = Math.Min(MaxPanelWidth, screenWidth - 32);
        float wanted = HeaderHeight + Math.Max(itemCount, MinRows) * RowHeight + FooterHeight + 16;
        float height = Math.Min(wanted, screenHeight - 32);
        return new Rectangle((screenWidth - width) / 2f, (screenHeight - height) / 2f, width, height);
    }

    private Rectangle ListArea()
    {
        var panel = Panel(Items.Count);
        float side = SideWidth(panel.Width);
        return new Rectangle(panel.X + 12, panel.Y + HeaderHeight, panel.Width - 24 - side,
            panel.Height - HeaderHeight - FooterHeight);
    }

    /// <summary>Width kept on the right of the list for <see cref="DrawSide"/> (0: none).</summary>
    protected virtual float SideWidth(float panelWidth) => 0;

    /// <summary>Draws beside the list, in the area <see cref="SideWidth"/> keeps (e.g. a picture of the selected item).</summary>
    protected virtual void DrawSide(Rectangle area) { }

    private int VisibleRows() => Math.Max(1, (int)(ListArea().Height / RowHeight));

    public virtual void Draw()
    {
        EnsureVisible();
        var panel = Panel(Items.Count);
        var list = ListArea();

        Raylib.DrawRectangleRounded(panel, 0.04f, 8, UiStyle.Panel);
        Raylib.DrawRectangleLinesEx(panel, 1, UiStyle.PanelEdge);

        UiText.Draw(Title, (int)panel.X + 20, (int)panel.Y + 14, 24, UiStyle.Title);
        if (Subtitle is { } subtitle)
        {
            int maxWidth = (int)panel.Width - 40;
            string shown = SubtitleIsPath ? UiStyle.FitStart(subtitle, 14, maxWidth) : UiStyle.Fit(subtitle, 14, maxWidth);
            UiText.Draw(shown, (int)panel.X + 20, (int)panel.Y + 42, 14, UiStyle.Dim);
        }

        int rows = VisibleRows();
        for (int i = 0; i < rows && _scroll + i < Items.Count; i++)
        {
            int index = _scroll + i;
            var item = Items[index];
            var row = new Rectangle(list.X, list.Y + i * RowHeight, list.Width, RowHeight - 2);
            bool selected = index == Selected;
            if (selected) Raylib.DrawRectangleRounded(row, 0.3f, 6, UiStyle.Highlight);

            Color color = !item.IsEnabled ? UiStyle.Disabled : selected ? UiStyle.SelectedText : UiStyle.Text;
            string? value = item.Value?.Invoke();
            int valueWidth = 0;
            if (value is not null)
            {
                string shown = item.Adjust is not null && item.IsEnabled ? $"< {value} >" : value;
                valueWidth = UiText.Measure(shown, 20);
                UiText.Draw(shown, (int)(row.X + row.Width - valueWidth - 12), (int)row.Y + 7, 20, color);
            }

            string label = UiStyle.Fit(item.Label, 20, (int)row.Width - valueWidth - 40);
            UiText.Draw(label, (int)row.X + 12, (int)row.Y + 7, 20, color);
        }

        // Scrollbar
        if (Items.Count > rows)
        {
            float trackHeight = list.Height;
            float thumbHeight = Math.Max(20, trackHeight * rows / Items.Count);
            float thumbY = list.Y + (trackHeight - thumbHeight) * _scroll / Math.Max(1, Items.Count - rows);
            Raylib.DrawRectangleRounded(new Rectangle(list.X + list.Width + 4, thumbY, 4, thumbHeight), 1f, 4, UiStyle.PanelEdge);
        }

        float side = SideWidth(panel.Width);
        if (side > 0) DrawSide(new Rectangle(list.X + list.Width + 12, list.Y, side - 12, list.Height));

        string? hint = Items.Count > 0 ? Items[Math.Clamp(Selected, 0, Items.Count - 1)].Hint : null;
        int footerY = (int)(panel.Y + panel.Height - FooterHeight + 10);
        if (hint is not null)
            UiText.Draw(UiStyle.Fit(hint, 16, (int)panel.Width - 40), (int)panel.X + 20, footerY, 16, UiStyle.Dim);
        UiText.Draw(UiStyle.Fit(HelpText, 14, (int)panel.Width - 40), (int)panel.X + 20, footerY + 24, 14, UiStyle.Disabled);
    }

    protected virtual string HelpText => "Arrows: move/change   Enter: select   Esc: back";
}

/// <summary>Shared colors and text helpers for the menu UI.</summary>
internal static class UiStyle
{
    public static readonly Color Backdrop = new(8, 8, 12, 200);
    public static readonly Color Panel = new(26, 27, 36, 245);
    public static readonly Color PanelEdge = new(70, 74, 96, 255);
    public static readonly Color Highlight = new(78, 196, 166, 255);
    public static readonly Color Title = new(240, 240, 245, 255);
    public static readonly Color Text = new(214, 216, 226, 255);
    public static readonly Color SelectedText = new(14, 18, 22, 255);
    public static readonly Color Dim = new(150, 154, 172, 255);
    public static readonly Color Disabled = new(96, 100, 116, 255);

    /// <summary>Shortens text with "..." so it fits <paramref name="maxWidth"/> pixels.</summary>
    public static string Fit(string text, int size, int maxWidth)
    {
        if (maxWidth <= 0 || UiText.Measure(text, size) <= maxWidth) return text;
        int length = text.Length;
        while (length > 1 && UiText.Measure(text[..length] + "...", size) > maxWidth) length--;
        return text[..length] + "...";
    }

    /// <summary>Shortens text from the start ("...end") so the most specific part stays visible.</summary>
    public static string FitStart(string text, int size, int maxWidth)
    {
        if (maxWidth <= 0 || UiText.Measure(text, size) <= maxWidth) return text;
        int start = 0;
        while (start < text.Length - 1 && UiText.Measure("..." + text[start..], size) > maxWidth) start++;
        return "..." + text[start..];
    }
}

/// <summary>A stack of menu screens drawn over the (paused) game.</summary>
internal sealed class MenuSystem
{
    private readonly Stack<MenuScreen> _screens = new();

    public bool IsOpen => _screens.Count > 0;
    public MenuScreen? Current => _screens.Count > 0 ? _screens.Peek() : null;

    /// <summary>Raised when the last screen closes.</summary>
    public event Action? Closed;

    public void Push(MenuScreen screen)
    {
        _screens.Push(screen);
        screen.OnShow();
    }

    public void Pop()
    {
        if (_screens.Count == 0) return;
        _screens.Pop().OnHide();
        if (_screens.Count == 0) Closed?.Invoke();
        else _screens.Peek().OnShow();
    }

    public void CloseAll()
    {
        if (_screens.Count == 0) return;
        while (_screens.Count > 0) _screens.Pop().OnHide();
        Closed?.Invoke();
    }

    public void Update(UiInput input) => Current?.Update(this, input);

    public void Draw()
    {
        if (Current is not { } screen) return;
        Raylib.DrawRectangle(0, 0, Raylib.GetRenderWidth(), Raylib.GetRenderHeight(), UiStyle.Backdrop);
        screen.Draw();
    }
}
