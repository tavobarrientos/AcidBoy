namespace AcidBoy.Desktop.Ui;

/// <summary>
/// A menu whose items are rebuilt whenever <see cref="Version"/> changes (for lists that change on
/// their own, like the players in a lobby). The selection follows the selected item's label.
/// </summary>
internal sealed class LiveMenuScreen(string title, Func<int> version, Action<List<MenuItem>> build) : MenuScreen(title)
{
    private int _built = int.MinValue;

    /// <summary>Changes that the items depend on.</summary>
    public Func<int> Version { get; } = version;

    /// <summary>Run each time the screen is shown (e.g. to refresh data from the server).</summary>
    public Action? Shown { get; init; }

    /// <summary>Closes the screen when this becomes true (e.g. the lobby it shows was left).</summary>
    public Func<bool>? CloseWhen { get; init; }

    /// <summary>Live title, e.g. the lobby name.</summary>
    public Func<string>? LiveTitle { get; init; }

    public override void OnShow()
    {
        Shown?.Invoke();
        Rebuild();
    }

    protected override bool HandleInput(MenuSystem menu, UiInput input)
    {
        if (CloseWhen?.Invoke() == true)
        {
            menu.Pop();
            return true;
        }
        if (Version() != _built) Rebuild();
        return false;
    }

    private void Rebuild()
    {
        string? selectedLabel = Selected >= 0 && Selected < Items.Count ? Items[Selected].Label : null;
        Items.Clear();
        build(Items);
        _built = Version();
        if (LiveTitle is not null) Title = LiveTitle();
        if (Items.Count == 0) return;

        int index = selectedLabel is null ? -1 : Items.FindIndex(i => i.Label == selectedLabel);
        if (index < 0) index = Math.Clamp(Selected, 0, Items.Count - 1);
        MoveTo(index, +1);
    }
}
