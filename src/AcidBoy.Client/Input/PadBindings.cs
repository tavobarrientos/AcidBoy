using AcidBoy.Core;

namespace AcidBoy.Client.Input;

/// <summary>
/// A controller input by position, not by the letter printed on it (the desktop's <c>PadInput</c>). The menu/home
/// button isn't here: it always opens the pause menu.
/// </summary>
public enum PadControl
{
    South, East, West, North,
    Select, Start,
    LeftShoulder, RightShoulder,
    LeftTrigger, RightTrigger,
    LeftStick, RightStick,
    DpadUp, DpadDown, DpadLeft, DpadRight,
    LeftStickUp, LeftStickDown, LeftStickLeft, LeftStickRight,
}

/// <summary>What a controller input can do: the console's buttons, in <see cref="Button"/>'s order, then the hotkeys.</summary>
public enum PadAction
{
    Right, Left, Up, Down,
    A, B, Select, Start,
    L, R,
    FastForward,
}

/// <summary>A set of held or bound <see cref="PadControl"/>s, one bit each.</summary>
public static class PadControls
{
    public const int Count = (int)PadControl.LeftStickRight + 1;

    public static int Bit(PadControl control) => 1 << (int)control;

    /// <summary>The control's name by position, since phones don't say what is printed on the buttons.</summary>
    public static string Describe(PadControl control) => control switch
    {
        PadControl.South => "Bottom button",
        PadControl.East => "Right button",
        PadControl.West => "Left button",
        PadControl.North => "Top button",
        PadControl.Select => "Select",
        PadControl.Start => "Start",
        PadControl.LeftShoulder => "Left shoulder",
        PadControl.RightShoulder => "Right shoulder",
        PadControl.LeftTrigger => "Left trigger",
        PadControl.RightTrigger => "Right trigger",
        PadControl.LeftStick => "Left stick press",
        PadControl.RightStick => "Right stick press",
        PadControl.DpadUp => "D-pad up",
        PadControl.DpadDown => "D-pad down",
        PadControl.DpadLeft => "D-pad left",
        PadControl.DpadRight => "D-pad right",
        PadControl.LeftStickUp => "Left stick up",
        PadControl.LeftStickDown => "Left stick down",
        PadControl.LeftStickLeft => "Left stick left",
        PadControl.LeftStickRight => "Left stick right",
        _ => control.ToString(),
    };
}

/// <summary>
/// Which controller inputs do what. Immutable. An input does one thing, except that fast-forward can share an input
/// with L or R: games that have them get the button, the others the hotkey (see <see cref="GamepadMapper"/>).
/// </summary>
public sealed class PadBindings : IEquatable<PadBindings>
{
    public const int ActionCount = (int)PadAction.FastForward + 1;

    /// <summary>
    /// By position, like the desktop: east = A, south and west = B, the D-pad and the left stick, the shoulders for L and
    /// R, and the right shoulder and trigger for fast-forward.
    /// </summary>
    public static PadBindings Default { get; } = new(
    [
        Mask(PadControl.DpadRight, PadControl.LeftStickRight),
        Mask(PadControl.DpadLeft, PadControl.LeftStickLeft),
        Mask(PadControl.DpadUp, PadControl.LeftStickUp),
        Mask(PadControl.DpadDown, PadControl.LeftStickDown),
        Mask(PadControl.East),
        Mask(PadControl.South, PadControl.West),
        Mask(PadControl.Select),
        Mask(PadControl.Start),
        Mask(PadControl.LeftShoulder),
        Mask(PadControl.RightShoulder),
        Mask(PadControl.RightShoulder, PadControl.RightTrigger),
    ]);

    private readonly int[] _masks; // per PadAction

    private PadBindings(int[] masks) => _masks = masks;

    /// <summary>The inputs bound to an action, one bit per <see cref="PadControl"/>.</summary>
    public int MaskOf(PadAction action) => _masks[(int)action];

    public IReadOnlyList<PadControl> ControlsOf(PadAction action) =>
        Enum.GetValues<PadControl>().Where(c => (MaskOf(action) & PadControls.Bit(c)) != 0).ToList();

    /// <summary>
    /// Binds <paramref name="control"/> to <paramref name="action"/>, in place of its inputs or, with
    /// <paramref name="add"/>, next to them. Actions that can't share the input lose it (<paramref name="movedFrom"/>).
    /// </summary>
    public PadBindings Bind(PadAction action, PadControl control, bool add, out IReadOnlyList<PadAction> movedFrom)
    {
        int bit = PadControls.Bit(control);
        int[] masks = [.. _masks];
        var moved = new List<PadAction>();
        for (int other = 0; other < ActionCount; other++)
        {
            if (other == (int)action || (masks[other] & bit) == 0 || CanShare((PadAction)other, action)) continue;
            masks[other] &= ~bit;
            moved.Add((PadAction)other);
        }
        masks[(int)action] = add ? masks[(int)action] | bit : bit;
        movedFrom = moved;
        return new PadBindings(masks);
    }

    /// <summary>Leaves an action with no input.</summary>
    public PadBindings Clear(PadAction action)
    {
        int[] masks = [.. _masks];
        masks[(int)action] = 0;
        return new PadBindings(masks);
    }

    private static bool CanShare(PadAction a, PadAction b) =>
        (a == PadAction.FastForward && b is PadAction.L or PadAction.R)
        || (b == PadAction.FastForward && a is PadAction.L or PadAction.R);

    /// <summary>For the settings: <c>A=East;B=South,West;L=</c> (nothing bound), by name so the enums can grow.</summary>
    public string Serialize() =>
        string.Join(';', Enum.GetValues<PadAction>().Select(a => $"{a}={string.Join(',', ControlsOf(a))}"));

    /// <summary>
    /// Reads <see cref="Serialize"/>'s text. Never fails: unknown names are skipped, an action that is missing (or whose
    /// inputs are all unknown) gets its defaults, less the inputs bound elsewhere, and of two actions that can't share
    /// an input the first keeps it.
    /// </summary>
    public static PadBindings Parse(string? text)
    {
        var read = new int?[ActionCount];
        foreach (string part in (text ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = part.IndexOf('=');
            if (equals < 0 || !TryName(part[..equals], out PadAction action) || read[(int)action] is not null) continue;
            string[] names = part[(equals + 1)..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            int mask = 0;
            foreach (string name in names)
                if (TryName(name, out PadControl control)) mask |= PadControls.Bit(control);
            if (mask != 0 || names.Length == 0) read[(int)action] = mask;
        }

        int[] masks = new int[ActionCount];
        for (int pass = 0; pass < 2; pass++) // what was stored first, then the defaults of what wasn't
        {
            for (int action = 0; action < ActionCount; action++)
            {
                if (read[action] is null != (pass == 1)) continue;
                int mask = read[action] ?? Default._masks[action];
                for (int other = 0; other < ActionCount; other++)
                    if (other != action && !CanShare((PadAction)action, (PadAction)other)) mask &= ~masks[other];
                masks[action] = mask;
            }
        }
        return new PadBindings(masks);
    }

    /// <summary>Only names: <see cref="Enum.TryParse{TEnum}(string, out TEnum)"/> alone also takes numbers.</summary>
    private static bool TryName<T>(string name, out T value) where T : struct, Enum =>
        Enum.TryParse(name.Trim(), ignoreCase: true, out value) && Enum.IsDefined(value) && !char.IsAsciiDigit(name.Trim()[0]);

    private static int Mask(params ReadOnlySpan<PadControl> controls)
    {
        int mask = 0;
        foreach (var control in controls) mask |= PadControls.Bit(control);
        return mask;
    }

    public bool Equals(PadBindings? other) => other is not null && _masks.AsSpan().SequenceEqual(other._masks);
    public override bool Equals(object? obj) => Equals(obj as PadBindings);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (int mask in _masks) hash.Add(mask);
        return hash.ToHashCode();
    }
}
