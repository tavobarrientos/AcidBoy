namespace AcidBoy.Desktop.Input;

/// <summary>Raw joystick state as reported by the driver, before any gamepad mapping.</summary>
internal interface IRawJoystick
{
    int ButtonCount { get; }
    int AxisCount { get; }
    int HatCount { get; }
    bool Button(int index);
    short Axis(int index);
    /// <summary>The axis value when untouched.</summary>
    short AxisRest(int index);
    int Hat(int index);
}

/// <summary>
/// Walks through <see cref="ControllerMapping.Steps"/>, recording which raw button, hat or axis
/// the user moves for each one. Every input must be released before the next one is accepted, and
/// an input can't be recorded twice, so a held or stuck button doesn't fill several steps.
/// </summary>
internal sealed class MappingRecorder(IRawJoystick joystick)
{
    private const int PressThreshold = 16000;
    private const int ReleaseThreshold = 10000;

    private readonly Dictionary<string, RawSource> _sources = [];
    private bool _waitForRelease = true;

    public int Step { get; private set; }
    public bool Done => Step >= ControllerMapping.Steps.Length;
    public MappingStep? Current => Done ? null : ControllerMapping.Steps[Step];
    public IReadOnlyDictionary<string, RawSource> Sources => _sources;

    /// <summary>Samples the joystick; returns true when the current step was recorded.</summary>
    public bool Update()
    {
        if (Current is not { } step) return false;
        if (_waitForRelease)
        {
            _waitForRelease = !AllReleased();
            return false;
        }
        if (Detect(step) is not { } source || IsUsed(source)) return false;

        _sources[step.Field] = source;
        Step++;
        _waitForRelease = true;
        return true;
    }

    public void Skip()
    {
        if (Done) return;
        _sources.Remove(ControllerMapping.Steps[Step].Field);
        Step++;
        _waitForRelease = true;
    }

    public void Back()
    {
        if (Step == 0) return;
        Step--;
        _sources.Remove(ControllerMapping.Steps[Step].Field);
        _waitForRelease = true;
    }

    private bool IsUsed(RawSource source) => _sources.Values.Any(u =>
        u == source || (u.Index == source.Index && u.Kind == source.Kind && u.Kind == RawSourceKind.FullAxis));

    private bool AllReleased()
    {
        for (int i = 0; i < joystick.ButtonCount; i++)
            if (joystick.Button(i)) return false;
        for (int i = 0; i < joystick.HatCount; i++)
            if (joystick.Hat(i) != 0) return false;
        for (int i = 0; i < joystick.AxisCount; i++)
            if (Math.Abs(joystick.Axis(i) - joystick.AxisRest(i)) > ReleaseThreshold) return false;
        return true;
    }

    private RawSource? Detect(MappingStep step)
    {
        if (!step.Axis)
        {
            for (int i = 0; i < joystick.ButtonCount; i++)
                if (joystick.Button(i)) return RawSource.Button(i);
        }
        if (!step.Axis && !step.Trigger)
        {
            for (int i = 0; i < joystick.HatCount; i++)
                if (joystick.Hat(i) is 1 or 2 or 4 or 8) return RawSource.Hat(i, joystick.Hat(i));
        }

        // The axis that moved furthest from where it rests.
        int best = -1, bestDelta = PressThreshold;
        for (int i = 0; i < joystick.AxisCount; i++)
        {
            int delta = Math.Abs(joystick.Axis(i) - joystick.AxisRest(i));
            if (delta > bestDelta) (best, bestDelta) = (i, delta);
        }
        if (best < 0) return null;

        int rest = joystick.AxisRest(best);
        int sign = joystick.Axis(best) > rest ? 1 : -1;
        if (step.Axis)
        {
            // The prompts ask for LEFT and UP, which are negative in SDL's convention.
            return Math.Abs(rest) > ReleaseThreshold ? null : RawSource.FullAxis(best, inverted: sign > 0);
        }
        if (step.Trigger && Math.Abs(rest) > ReleaseThreshold)
        {
            // Triggers that rest at one end of their range use the whole axis.
            return RawSource.FullAxis(best, inverted: rest > 0);
        }
        return RawSource.HalfAxis(best, sign);
    }
}
