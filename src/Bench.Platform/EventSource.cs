using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Xml.Linq;
using Bench.Core.Events;

namespace Bench.Platform;

public sealed class EventSource : IEventSource
{
    private static readonly (string Log, string Filter)[] Queries =
    [
        ("Application", """
            (Provider[@Name='Application Error'] and EventID=1000) or
            (Provider[@Name='Application Hang'] and EventID=1002)
            """),
        ("System", """
            (Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41) or
            (Provider[@Name='EventLog'] and EventID=6008) or
            (Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001) or
            (Provider[@Name='BugCheck'] and EventID=1001) or
            (Provider[@Name='Microsoft-Windows-WHEA-Logger'] and (Level=1 or Level=2 or Level=3)) or
            (Provider[@Name='disk'] and (EventID=7 or EventID=11 or EventID=51 or EventID=153)) or
            (Provider[@Name='Ntfs' or @Name='Microsoft-Windows-Ntfs'] and EventID=55) or
            (Provider[@Name='Service Control Manager'] and (EventID=7031 or EventID=7034)) or
            (Provider[@Name='Display'] and EventID=4101)
            """),
    ];

    public IReadOnlyList<RawEvent> ReadIncidentEvents(DateTimeOffset since)
    {
        var events = new List<RawEvent>();
        foreach (var (log, filter) in Queries)
        {
            var query = $"*[System[({filter}) and TimeCreated[@SystemTime>='{since.UtcDateTime:yyyy-MM-ddTHH:mm:ss.fffZ}']]]";
            foreach (var record in Read(log, query))
            {
                using (record)
                {
                    if (record.TimeCreated is not { } time) continue;
                    var data = record.Properties.Select(p => Convert.ToString(p.Value, CultureInfo.InvariantCulture) ?? "").ToList();
                    events.Add(new RawEvent(new DateTimeOffset(time), record.ProviderName, record.Id, data));
                }
            }
        }

        return events;
    }

    public BootPerformance ReadBootPerformance()
    {
        try
        {
            var boots = new List<BootRecord>();
            var delays = new List<StartupDelay>();
            foreach (var record in Read("Microsoft-Windows-Diagnostics-Performance/Operational", "*[System[EventID=100 or EventID=101]]"))
            {
                using (record)
                {
                    if (record.TimeCreated is not { } time) continue;
                    var data = NamedData(record.ToXml());
                    if (record.Id == 100)
                        boots.Add(new BootRecord(new DateTimeOffset(time), Number(data, "BootTime"), Number(data, "MainPathBootTime"), Number(data, "BootPostBootTime")));
                    else if (data.TryGetValue("Name", out var name) && name.Length > 0)
                        delays.Add(new StartupDelay(new DateTimeOffset(time), data.GetValueOrDefault("Path") is { Length: > 0 } path ? path : name, Number(data, "TotalTime"), Number(data, "DegradationTime")));
                }
            }

            return new BootPerformance(boots, delays);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or EventLogException)
        {
            return BootPerformance.Unavailable;
        }
    }

    public DateTimeOffset? ReadLogStart()
    {
        // Both logs must reach back that far, so the shorter one decides.
        DateTimeOffset? start = null;
        foreach (var log in new[] { "Application", "System" })
        {
            using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName));
            using var oldest = reader.ReadEvent();
            if (oldest?.TimeCreated is not { } time) return null;
            if (start is null || time > start.Value.LocalDateTime) start = new DateTimeOffset(time);
        }

        return start;
    }

    private static IEnumerable<EventRecord> Read(string log, string query)
    {
        using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, query) { ReverseDirection = true });
        for (var i = 0; i < IEventSource.MaxEventsPerLog && reader.ReadEvent() is { } record; i++) yield return record;
    }

    private static Dictionary<string, string> NamedData(string xml)
    {
        var data = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var element in XElement.Parse(xml).Descendants().Where(e => e.Name.LocalName == "Data"))
            if (element.Attribute("Name")?.Value is { } name) data[name] = element.Value;
        return data;
    }

    private static double Number(Dictionary<string, string> data, string name) =>
        data.TryGetValue(name, out var text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
}
