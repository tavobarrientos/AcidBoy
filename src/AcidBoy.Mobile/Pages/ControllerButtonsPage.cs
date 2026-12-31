using AcidBoy.Client.Input;
using AcidBoy.Mobile.Game;

namespace AcidBoy.Mobile.Pages;

/// <summary>
/// Settings > Controls > Controller buttons: what each controller input does (<see cref="MobileSettings.PadBindings"/>).
/// Tap an action, then press the button for it. The same bindings serve every controller and both players.
/// </summary>
internal sealed class ControllerButtonsPage : ContentPage
{
    private static readonly (string Title, PadAction[] Actions)[] Sections =
    [
        ("Game", [PadAction.Up, PadAction.Down, PadAction.Left, PadAction.Right, PadAction.A, PadAction.B, PadAction.Start, PadAction.Select]),
        ("Game Boy Advance games", [PadAction.L, PadAction.R]),
        ("Emulator", [PadAction.FastForward]),
    ];

    private readonly Label _message = Theme.Text("", 14, bold: true);
    private readonly VerticalStackLayout _rows = new() { Spacing = 10 };
    private PadAction? _waiting;
    private int _attempt; // a press reported after its wait ended is ignored
    private bool _choosing;

    public ControllerButtonsPage()
    {
        Title = "Controller buttons";
        Theme.Background(this);
        _message.IsVisible = false;

        var restore = Theme.SecondaryButton("Restore default buttons", async () =>
        {
            StopWaiting();
            if (!await DisplayAlertAsync("Restore default buttons?", "Every controller button goes back to what it did at first.", "Restore", "Cancel"))
                return;
            MobileSettings.PadBindings = PadBindings.Default;
            ShowMessage(null);
            Build();
        });
        restore.HorizontalOptions = LayoutOptions.Start;
        restore.Margin = new Thickness(0, 14, 0, 0);

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(20, 8, 20, 32), Spacing = 12,
                Children =
                {
                    Theme.Text("Tap an action, then press the button for it on your controller. Buttons are named by where they "
                        + "are, not by the letter on them. The menu (home) button always opens the pause menu.", 13, soft: true),
                    _message,
                    _rows,
                    Theme.Text("Fast-forward can share a button with L or R: games that have L and R get those, and the others "
                        + "fast-forward.", 13, soft: true),
                    restore,
                },
            },
        };
        Build();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Gamepads.ConnectionChanged += Build;
        Build();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        Gamepads.ConnectionChanged -= Build;
        StopWaiting();
    }

    private void Build()
    {
        var bindings = MobileSettings.PadBindings;
        _rows.Children.Clear();
        foreach (var (title, actions) in Sections)
        {
            _rows.Children.Add(SettingsPage.Section(title));
            _rows.Children.Add(ListRows.Group(actions.Select(action => ActionRow(action, bindings))));
        }
    }

    private View ActionRow(PadAction action, PadBindings bindings)
    {
        if (_waiting == action)
        {
            return ListRows.Row(Name(action), Gamepads.AnyConnected ? "Press a button..." : "Connect a controller, then press a button...",
                trailing: ListRows.SmallButton("Cancel", () => { StopWaiting(); Build(); }));
        }
        var controls = bindings.ControlsOf(action);
        string detail = controls.Count == 0 ? "Not set" : string.Join(", ", controls.Select(PadControls.Describe));
        return ListRows.Row(Name(action), detail, tap: () => _ = ChooseAsync(action));
    }

    private async Task ChooseAsync(PadAction action)
    {
        if (_choosing) return;
        _choosing = true;
        try
        {
            StopWaiting();
            ShowMessage(null);
            Build();
            if (MobileSettings.PadBindings.MaskOf(action) == 0)
            {
                Wait(action, add: false);
                return;
            }
            const string Change = "Change button", Add = "Add another button", Clear = "Clear";
            string choice = await DisplayActionSheetAsync(Name(action), "Cancel", null, Change, Add, Clear);
            if (choice == Change) Wait(action, add: false);
            else if (choice == Add) Wait(action, add: true);
            else if (choice == Clear)
            {
                MobileSettings.PadBindings = MobileSettings.PadBindings.Clear(action);
                Build();
            }
        }
        finally
        {
            _choosing = false;
        }
    }

    private void Wait(PadAction action, bool add)
    {
        if (Navigation.NavigationStack.LastOrDefault() != this) return; // left while the menu was open
        _waiting = action;
        int attempt = ++_attempt;
        Gamepads.CaptureNext(control =>
        {
            if (attempt != _attempt) return;
            _waiting = null;
            MobileSettings.PadBindings = MobileSettings.PadBindings.Bind(action, control, add, out var movedFrom);
            ShowMessage(movedFrom.Count == 0
                ? null
                : $"{PadControls.Describe(control)} moved from {string.Join(" and ", movedFrom.Select(Name))} to {Name(action)}.");
            Build();
        });
        Build();
    }

    private void StopWaiting()
    {
        _attempt++;
        _waiting = null;
        Gamepads.CaptureNext(null);
    }

    private void ShowMessage(string? text)
    {
        _message.Text = text ?? "";
        _message.IsVisible = text is not null;
    }

    private static string Name(PadAction action) => action == PadAction.FastForward ? "Fast-forward" : action.ToString();
}
