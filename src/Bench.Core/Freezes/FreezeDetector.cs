namespace Bench.Core.Freezes;

public sealed record DetectedFreeze(FreezeTrigger Trigger, DateTimeOffset Start, DateTimeOffset End)
{
    public double Seconds => (End - Start).TotalSeconds;
}

/// <summary>Notices freezes by itself: a program whose window stops reacting, or a PC on which even Bench gets no turn.</summary>
public sealed class FreezeDetector
{
    public const double StallSeconds = 4;

    /// <summary>Windows calls a window unresponsive only after this time.</summary>
    private static readonly TimeSpan WindowsDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(60);

    private readonly Dictionary<string, (DateTimeOffset Start, bool Reported)> _hanging = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _quietUntil;

    /// <returns>A freeze that has just ended, or a program that has not reacted for a minute.</returns>
    public DetectedFreeze? Add(Moment moment)
    {
        DetectedFreeze? found = null;
        if (moment.Late >= StallSeconds)
            found = new DetectedFreeze(FreezeTrigger.SystemStalled, moment.Time.AddSeconds(-moment.Seconds), moment.Time);

        foreach (var app in moment.NotResponding)
        {
            if (!_hanging.TryGetValue(app, out var hang)) _hanging[app] = hang = (moment.Time - WindowsDelay, false);
            if (hang.Reported || moment.Time - hang.Start < LongestWait) continue;
            _hanging[app] = hang with { Reported = true };
            found ??= new DetectedFreeze(FreezeTrigger.AppNotResponding, hang.Start, moment.Time);
        }

        foreach (var (app, hang) in _hanging.Where(h => !moment.NotResponding.Contains(h.Key, StringComparer.OrdinalIgnoreCase)).ToList())
        {
            _hanging.Remove(app);
            if (!hang.Reported) found ??= new DetectedFreeze(FreezeTrigger.AppNotResponding, hang.Start, moment.Time);
        }

        // One disturbance often makes several programs stop one after another.
        if (found is null || moment.Time < _quietUntil) return null;
        _quietUntil = moment.Time + Pause;
        return found;
    }
}
