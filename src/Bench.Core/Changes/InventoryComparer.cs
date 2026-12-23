using System.Text.RegularExpressions;

namespace Bench.Core.Changes;

public static class InventoryComparer
{
    /// <summary>How far back the first run trusts the install dates Windows kept.</summary>
    public static readonly TimeSpan FirstRunReach = TimeSpan.FromDays(30);

    private static readonly Regex VersionInName = new(@"\s*v?\d+(\.\d+)+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>There is nothing to compare with yet, so only what Windows dated itself is reported.</summary>
    public static List<SystemChange> FirstRun(IReadOnlyList<InventoryItem> current, DateTimeOffset now) => current
        .Where(i => i.Installed is { } w && w.From <= now && now - w.From <= FirstRunReach)
        .Select(i => new SystemChange(i.Kind, ChangeType.AddedOrUpdated, i.Name, "", i.Version, Clip(i.Installed!, i.Installed!.From, now), i.Location))
        .ToList();

    public static List<SystemChange> Compare(
        IReadOnlyList<InventoryItem> previous, IReadOnlyList<InventoryItem> current, DateTimeOffset lastCheck, DateTimeOffset now)
    {
        if (lastCheck > now) lastCheck = now; // the clock was set back
        var before = previous.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);
        var after = current.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);
        var added = current.Where(i => !before.ContainsKey(i.Id)).ToList();
        var removed = previous.Where(i => !after.ContainsKey(i.Id)).ToList();
        var updates = current.Where(i => before.ContainsKey(i.Id)).Select(i => (Old: before[i.Id], New: i)).ToList();

        // Many installers register every version under a new id, which looks like one program leaving and another arriving.
        var arrivals = added.ToLookup(ProductKey, StringComparer.OrdinalIgnoreCase);
        var departures = removed.ToLookup(ProductKey, StringComparer.OrdinalIgnoreCase);
        foreach (var product in arrivals.Where(g => g.Count() == 1 && departures[g.Key].Count() == 1).ToList())
        {
            var (old, fresh) = (departures[product.Key].Single(), product.Single());
            updates.Add((old, fresh));
            added.Remove(fresh);
            removed.Remove(old);
        }

        var changes = new List<SystemChange>();
        foreach (var (old, fresh) in updates)
            if (old.Version != fresh.Version && old.Version.Length > 0 && fresh.Version.Length > 0)
                changes.Add(new SystemChange(fresh.Kind, ChangeType.Updated, fresh.Name, old.Version, fresh.Version, Window(fresh), fresh.Location));
        changes.AddRange(added.Select(i => new SystemChange(i.Kind, ChangeType.Added, i.Name, "", i.Version, Window(i), i.Location)));
        changes.AddRange(removed.Select(i => new SystemChange(i.Kind, ChangeType.Removed, i.Name, i.Version, "", new TimeWindow(lastCheck, now), i.Location)));
        return changes;

        // The change happened between two checks. A date recorded by Windows narrows that down if it fits.
        TimeWindow Window(InventoryItem item) => item.Installed is { } w && w.To >= lastCheck && w.From <= now
            ? Clip(w, lastCheck, now)
            : new TimeWindow(lastCheck, now);
    }

    private static TimeWindow Clip(TimeWindow window, DateTimeOffset earliest, DateTimeOffset latest) =>
        new(window.From < earliest ? earliest : window.From, window.To > latest ? latest : window.To);

    private static string ProductKey(InventoryItem item) => VersionInName.Replace(item.Name, "").Trim();
}
