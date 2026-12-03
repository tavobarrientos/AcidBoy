namespace AcidBoy.Tests;

/// <summary>
/// A test that depends on wall-clock timing and needs a reasonably fast, idle machine: it is skipped where the
/// <c>CI</c> environment variable is set (GitHub Actions sets it), because shared runners are too slow for it.
/// </summary>
public sealed class NotOnCiFactAttribute : FactAttribute
{
    public NotOnCiFactAttribute()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI")))
            Skip = "Timing-dependent; too slow on CI runners. Runs locally.";
    }
}
