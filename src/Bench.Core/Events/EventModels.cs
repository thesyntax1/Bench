namespace Bench.Core.Events;

/// <summary>An event exactly as Windows recorded it, before any interpretation.</summary>
public sealed record RawEvent(DateTimeOffset Time, string Provider, int EventId, IReadOnlyList<string> Data)
{
    public string Field(int index) => index < Data.Count ? Data[index].Trim() : "";
}

public enum IncidentKind { AppCrash, AppHang, UnexpectedShutdown, BlueScreen, HardwareError, DiskError, ServiceFailure, DisplayReset }

public enum IncidentSeverity { Minor, Major, Critical }

public sealed record Incident(
    DateTimeOffset Time,
    IncidentKind Kind,
    IncidentSeverity Severity,
    string Subject,
    string Title,
    string Explanation,
    IReadOnlyList<KeyValuePair<string, string>> Details);

public sealed record BootRecord(DateTimeOffset Time, double TotalMs, double MainPathMs, double PostBootMs);

public sealed record StartupDelay(DateTimeOffset Time, string FileName, double TotalMs, double DegradationMs);

/// <summary>Null boots means the performance log was not readable (it needs administrator rights).</summary>
public sealed record BootPerformance(IReadOnlyList<BootRecord>? Boots, IReadOnlyList<StartupDelay> Delays)
{
    public static readonly BootPerformance Unavailable = new(null, []);
}

public interface IEventSource
{
    /// <summary>Reads the crash-related events since the given moment. Throws when the log cannot be read.</summary>
    IReadOnlyList<RawEvent> ReadIncidentEvents(DateTimeOffset since);

    BootPerformance ReadBootPerformance();
}
