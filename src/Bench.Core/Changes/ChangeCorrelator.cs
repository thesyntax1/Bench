using Bench.Core.Events;

namespace Bench.Core.Changes;

/// <summary>
/// Finds changes that immediately preceded a run of failures. A match is a lead, not proof, so the rules are
/// strict: the failures must be new, repeated and close to the change (docs/diagnostics.md).
/// </summary>
public static class ChangeCorrelator
{
    /// <summary>Error-free time that must have been observed before the change.</summary>
    public static readonly TimeSpan QuietPeriod = TimeSpan.FromDays(7);

    public static readonly TimeSpan Reach = TimeSpan.FromDays(3);

    /// <param name="incidents">Every failure of one kind that the log holds, not only the recent ones.</param>
    /// <param name="logStart">Where the log begins. Silence before that point means nothing.</param>
    public static IReadOnlyList<SystemChange> Suspects(IReadOnlyList<Incident> incidents, IReadOnlyList<SystemChange> changes, DateTimeOffset? logStart)
    {
        if (incidents.Count < 2 || logStart is not { } start) return [];
        var first = incidents.Min(i => i.Time);
        return changes.Where(c => c.Type != ChangeType.Removed
                && c.When.IsWithinOneDay
                && c.When.From <= first && first - c.When.To <= Reach
                && c.When.From - start >= QuietPeriod
                && incidents.All(i => CouldAffect(c, i)))
            .OrderByDescending(c => c.When.To).Take(3).ToList();
    }

    private static bool CouldAffect(SystemChange change, Incident incident) => incident.Kind switch
    {
        IncidentKind.AppCrash or IncidentKind.AppHang => change.Kind == InventoryKind.Program && Owns(change.Location, incident.Path),
        IncidentKind.BlueScreen => change.Kind is InventoryKind.Driver or InventoryKind.Windows && !IncidentClassifier.IsHardwareStop(incident.Subject),
        _ => false,
    };

    private static bool Owns(string? folder, string? file)
    {
        if (folder is null || file is null) return false;
        folder = folder.TrimEnd('\\');
        // "C:\Program Files" alone would claim every program on the PC.
        return folder.Count(c => c == '\\') >= 2 && file.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);
    }
}
