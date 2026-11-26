namespace StreamStudio.Core.Common;

/// <summary>
/// How long to wait before trying again after failures in a row: after the first failure the first step, after the
/// second the second step, and so on; after that the last step repeats.
/// </summary>
internal sealed class BackoffSchedule
{
    private readonly TimeSpan[] _steps;

    public BackoffSchedule(IEnumerable<TimeSpan> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        _steps = [.. steps];
        if (_steps.Length == 0) throw new ArgumentException("A schedule needs at least one step.", nameof(steps));
    }

    /// <summary>A schedule in seconds, for example <c>FromSeconds(2, 5, 10, 20, 30)</c>.</summary>
    public static BackoffSchedule FromSeconds(params double[] seconds) => new(seconds.Select(s => TimeSpan.FromSeconds(s)));

    /// <summary>The wait after <paramref name="failuresInRow"/> failures in a row. The first failure is 1; less counts as 1.</summary>
    public TimeSpan Delay(int failuresInRow) => _steps[Math.Clamp(failuresInRow - 1, 0, _steps.Length - 1)];
}
