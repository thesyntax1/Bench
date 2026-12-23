using Bench.Core.Localization;

namespace Bench.Core.Changes;

public enum InventoryKind { Program, Driver, Windows, Startup }

/// <summary><see cref="AddedOrUpdated"/> is used when only the date Windows recorded is known, not what was there before.</summary>
public enum ChangeType { Added, Updated, Removed, AddedOrUpdated }

/// <summary>A period in which something happened. Windows records some moments exactly and others only as a day.</summary>
public sealed record TimeWindow(DateTimeOffset From, DateTimeOffset To)
{
    public static TimeWindow Exact(DateTimeOffset time) => new(time, time);

    public static TimeWindow Day(DateOnly day)
    {
        var start = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local));
        return new TimeWindow(start, start.AddDays(1).AddSeconds(-1));
    }

    public bool IsWithinOneDay => To - From <= TimeSpan.FromDays(1);
}

/// <param name="Id">Stable for as long as the same thing stays installed.</param>
/// <param name="Location">Install folder, used to tell which program a crashing file belongs to.</param>
public sealed record InventoryItem(InventoryKind Kind, string Id, string Name, string Version, TimeWindow? Installed = null, string? Location = null);

public interface IInventoryProbe
{
    /// <summary>Null means the list could not be read. It must never be reported as empty, or everything would look removed.</summary>
    IReadOnlyList<InventoryItem>? Read(InventoryKind kind);
}

public sealed record SystemChange(
    InventoryKind Kind,
    ChangeType Type,
    string Name,
    string OldVersion,
    string NewVersion,
    TimeWindow When,
    string? Location = null)
{
    public string Describe() => Loc.T($"change.{Kind}.{Type}", WithVersion(), OldVersion, NewVersion, Name);

    public string DescribeTime() => When switch
    {
        { From: var from, To: var to } when from == to => Format.DateTime(from),
        { IsWithinOneDay: true } w when w.From.ToLocalTime().Date == w.To.ToLocalTime().Date => Format.Date(w.From),
        _ => Loc.T("change.between", Format.DateTime(When.From), Format.DateTime(When.To)),
    };

    // Many programs already carry the version in their name.
    private string WithVersion() => NewVersion.Length == 0 || Name.Contains(NewVersion, StringComparison.OrdinalIgnoreCase) ? Name : $"{Name} {NewVersion}";
}
