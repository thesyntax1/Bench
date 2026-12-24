using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Bench.Core.Actions;
using Bench.Core.Changes;
using Bench.Core.Crashes;
using Bench.Core.Diagnostics;
using Bench.Core.Events;
using Bench.Core.Freezes;
using Bench.Core.Localization;
using Bench.Core.Machine;
using Bench.Core.Performance;
using Bench.Core.Processes;
using Bench.Core.Security;
using Bench.Core.Startup;
using Bench.Core.Stress;

namespace Bench.Core.Reports;

public sealed record ReportData
{
    public required DateTimeOffset Created { get; init; }
    public required string AppVersion { get; init; }
    public required SystemInfo System { get; init; }
    public SystemSample? Sample { get; init; }
    public IReadOnlyList<VolumeInfo> Volumes { get; init; } = [];
    public HardwareSnapshot Hardware { get; init; } = HardwareSnapshot.Unavailable;
    public IReadOnlyList<Finding> Findings { get; init; } = [];
    public IReadOnlyList<ProcessGroup> TopProcesses { get; init; } = [];
    public IReadOnlyList<StartupItem> Startup { get; init; } = [];
    public IReadOnlyList<Incident>? Incidents { get; init; }
    public IReadOnlyList<SystemChange> Changes { get; init; } = [];
    public IReadOnlyList<CrashDump> Dumps { get; init; } = [];
    public IReadOnlyList<SecurityCheck> Security { get; init; } = [];
    public IReadOnlyList<FreezeRecord> Freezes { get; init; } = [];
    public IReadOnlyList<PerformanceResult> Performances { get; init; } = [];
    public IReadOnlyList<StressResult> Stresses { get; init; } = [];
    public IReadOnlyList<ActionRecord> Actions { get; init; } = [];
}

/// <summary>Writes the report as one self-contained HTML file or as JSON. No scripts, no remote resources.</summary>
public static class ReportBuilder
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string ToJson(ReportData data, bool hideIdentity) => Redact(JsonSerializer.Serialize(new
    {
        data.Created,
        data.AppVersion,
        data.System,
        data.Sample,
        data.Volumes,
        data.Hardware,
        data.Findings,
        TopProcesses = data.TopProcesses.Select(p => new { p.Name, Processes = p.Processes.Count, p.CpuPercent, p.MemoryBytes, p.IoBytesPerSecond }),
        Startup = data.Startup.Select(s => new { s.Entry.DisplayName, s.Entry.Source, s.Entry.Command, s.Entry.IsEnabled, Impact = s.Impact.Level, s.Impact.Evidence }),
        data.Incidents,
        Changes = data.Changes.Select(c => new { c.Kind, c.Type, c.Name, c.OldVersion, c.NewVersion, c.When.From, c.When.To }),
        Dumps = data.Dumps.Take(50).Select(d => new { d.Id, d.Time, Code = d.CodeName, d.Suspects }),
        // Other people's account names are personal too, not only the name of the current user.
        Security = data.Security.Select(c => new { c.Topic, c.Level, c.Status, c.Detail, Accounts = hideIdentity ? null : c.Accounts }),
        Freezes = data.Freezes.Take(50).Select(f => new { f.Time, f.Trigger, f.Seconds, Clues = f.Clues.Select(c => new { c.Cause, c.App, c.Value, c.Seconds, Text = c.Why }) }),
        Performances = data.Performances.Take(50),
        Stresses = data.Stresses.Take(20).Select(s => new { s.Time, s.PlannedMinutes, Seconds = Math.Round(s.Duration.TotalSeconds), s.End, Verdict = StressAnalyzer.Judge(s), s.Parts, s.MaxTemperature, s.SustainedPercent, s.Events }),
        Actions = data.Actions.Select(a => new { a.Created, a.Kind, Title = a.Describe(), a.State, a.Bytes }),
    }, JsonOptions), data.System.MachineName, hideIdentity, JavaScriptEncoder.UnsafeRelaxedJsonEscaping.Encode);

    public static string ToHtml(ReportData d, bool hideIdentity)
    {
        var b = new StringBuilder(16 * 1024);
        b.Append($"<!doctype html><html lang=\"{Loc.Language}\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>{E(Loc.T("report.title"))}</title><style>{Css}</style></head><body><main>");
        b.Append($"<header><h1>{E(Loc.T("report.title"))}</h1><p>{E(d.System.MachineName)} · {E(Format.DateTime(d.Created))}</p></header>");

        Section(b, "report.findings");
        if (d.Findings.Count == 0) b.Append($"<p>{E(Loc.T("overview.clear"))}</p>");
        foreach (var f in d.Findings)
        {
            b.Append($"<article class=\"{f.Severity.ToString().ToLowerInvariant()}\"><h3>{E(f.Title)}</h3><p>{E(f.Why)}</p><p><b>{E(Loc.T("finding.suggestion"))}</b> {E(f.Suggestion)}</p>");
            Pairs(b, f.Evidence);
            b.Append("</article>");
        }

        Section(b, "report.system");
        var system = new List<KeyValuePair<string, string>>
        {
            new("Windows", $"{d.System.OsName} ({d.System.OsBuild})"),
            new(Loc.T("health.cpu"), $"{d.System.CpuName} · {Loc.T("health.cores", d.System.LogicalCores)}"),
            new(Loc.T("health.memory"), Format.Bytes(d.System.MemoryTotal)),
            new(Loc.T("health.uptime"), Format.Duration(d.Created - d.System.BootTime)),
        };
        if (d.Sample is { } s)
        {
            system.Add(new(Loc.T("report.cpunow"), Format.Percent(s.CpuPercent)));
            system.Add(new(Loc.T("report.memorynow"), $"{Format.Bytes(s.MemoryUsed)} ({Format.Percent(s.MemoryPercent)})"));
        }

        Pairs(b, system);

        Section(b, "report.disks");
        Table(b, ["report.col.volume", "report.col.capacity", "report.col.free"],
            d.Volumes.Select(v => new[] { $"{v.Root} {v.Label}".Trim(), Format.Bytes(v.TotalBytes), $"{Format.Bytes(v.FreeBytes)} ({Format.Percent(v.FreePercent)})" }));
        if (d.Hardware.Disks is { Count: > 0 } disks)
            Table(b, ["report.col.disk", "report.col.type", "report.col.health"],
                disks.Select(p => new[] { p.Name, Loc.T("disk.media." + p.Media), Loc.T("disk.health." + p.Health) }));
        else
            b.Append($"<p class=\"muted\">{E(Loc.T("health.disks.unavailable"))}</p>");

        if (d.Security.Count > 0)
        {
            Section(b, "nav.security");
            Table(b, ["report.col.setting", "report.col.state", "report.col.value"],
                d.Security.Select(c => new[] { c.Name, c.Status, string.Join(" · ", new[] { c.Detail, hideIdentity ? "" : c.Accounts }.Where(t => t.Length > 0)) }));
        }

        Section(b, "report.processes");
        Table(b, ["report.col.app", "report.col.cpu", "report.col.memory", "report.col.count"],
            d.TopProcesses.Select(p => new[] { p.Name, Format.Percent(p.CpuPercent, 1), Format.Bytes(p.MemoryBytes), Format.Count(p.Processes.Count) }));

        Section(b, "report.startup");
        Table(b, ["report.col.app", "report.col.state", "report.col.impact", "report.col.evidence"],
            d.Startup.Select(i => new[] { i.Entry.DisplayName, Loc.T(i.Entry.IsEnabled ? "startup.enabled" : "startup.disabled"), Loc.T("impact." + i.Impact.Level), i.Impact.Evidence }));

        Section(b, "report.events");
        if (d.Incidents is null) b.Append($"<p class=\"muted\">{E(Loc.T("events.unavailable"))}</p>");
        else if (d.Incidents.Count == 0) b.Append($"<p>{E(Loc.T("events.none"))}</p>");
        else
            Table(b, ["report.col.time", "report.col.event", "report.col.explanation"],
                d.Incidents.Take(100).Select(i => new[] { Format.DateTime(i.Time), i.Title, i.Explanation }));

        if (d.Dumps.Count > 0)
        {
            Section(b, "report.dumps");
            Table(b, ["report.col.time", "report.col.event", "report.col.driver", "report.col.explanation"],
                d.Dumps.Take(50).Select(c => new[] { Format.DateTime(c.Time), c.CodeName, string.Join("; ", c.Suspects.Select(s => s.Describe())), c.Why }));
        }

        if (d.Changes.Count > 0)
        {
            Section(b, "report.changes");
            Table(b, ["report.col.time", "report.col.change"], d.Changes.Take(100).Select(c => new[] { c.DescribeTime(), c.Describe() }));
        }

        if (d.Freezes.Count > 0)
        {
            Section(b, "nav.freezes");
            Table(b, ["report.col.time", "report.col.event", "report.col.explanation"],
                d.Freezes.Take(50).Select(f => new[] { Format.DateTime(f.Time), f.Title, f.Clues.Count > 0 ? f.Clues[0].Why : Loc.T("freeze.none.why") }));
        }

        if (d.Performances.MaxBy(p => p.Time) is { } speed)
        {
            Section(b, "nav.performance");
            b.Append($"<p class=\"muted\">{E(Loc.T("perf.measured", Format.DateTime(speed.Time), speed.Drive))}</p>");
            Table(b, ["report.col.metric", "report.col.value", "report.col.baseline"],
                PerformanceAnalyzer.Compare(speed, d.Performances).Select(m => new[] { m.Name, m.Text, m.BaselineText }));
        }

        if (d.Stresses.Where(s => s.End != StressEnd.Running).MaxBy(s => s.Time) is { } stress) Endurance(b, stress);

        if (d.Actions.Count > 0)
        {
            Section(b, "report.actions");
            Table(b, ["report.col.time", "report.col.action", "report.col.state"],
                d.Actions.Take(50).Select(a => new[] { Format.DateTime(a.Created), a.Describe(), Loc.T("action.state." + a.State) }));
        }

        b.Append($"<footer>{E(Loc.T("report.footer", d.AppVersion))}</footer></main></body></html>");
        return Redact(b.ToString(), d.System.MachineName, hideIdentity, WebUtility.HtmlEncode);
    }

    /// <summary>
    /// Masks the PC name and the account folder in paths. Names are only replaced as whole words or path
    /// segments; a plain text replacement would damage ordinary words when the user name is short.
    /// </summary>
    internal static string Redact(string text, string machineName, bool hide, Func<string, string?> encode)
    {
        if (!hide) return text;
        text = UserFolder.Replace(text, "$1user");
        return encode(machineName) is { Length: > 0 } name
            ? Regex.Replace(text, $@"(?<!\w){Regex.Escape(name)}(?!\w)", "PC", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            : text;
    }

    // Matches both plain and JSON-escaped separators.
    private static readonly Regex UserFolder = new(@"(\\{1,2}Users\\{1,2})[^\\/<""]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static void Endurance(StringBuilder b, StressResult stress)
    {
        Section(b, "stress.title");
        b.Append($"<p class=\"{StressAnalyzer.Judge(stress) switch { StressVerdict.Passed => "good", StressVerdict.Failed => "bad", _ => "" }}\">{E(StressAnalyzer.Headline(stress))}</p><p class=\"muted\">{E(Format.DateTime(stress.Time))}</p>");
        foreach (var issue in StressAnalyzer.Issues(stress)) b.Append($"<p><b>{E(issue.Title)}</b> {E(issue.Why)} {E(issue.Suggestion)}</p>");
        Pairs(b, stress.Parts.Select(p => new KeyValuePair<string, string>(StressAnalyzer.Name(p), StressAnalyzer.Describe(p))));
    }

    internal static string E(string text) => WebUtility.HtmlEncode(text);

    internal static void Section(StringBuilder b, string key) => b.Append($"<h2>{E(Loc.T(key))}</h2>");

    internal static void Pairs(StringBuilder b, IEnumerable<KeyValuePair<string, string>> pairs)
    {
        b.Append("<dl>");
        foreach (var (key, value) in pairs) b.Append($"<dt>{E(key)}</dt><dd>{E(value)}</dd>");
        b.Append("</dl>");
    }

    private static void Table(StringBuilder b, string[] headers, IEnumerable<string[]> rows)
    {
        b.Append("<table><thead><tr>");
        foreach (var h in headers) b.Append($"<th>{E(Loc.T(h))}</th>");
        b.Append("</tr></thead><tbody>");
        foreach (var row in rows)
        {
            b.Append("<tr>");
            foreach (var cell in row) b.Append($"<td>{E(cell)}</td>");
            b.Append("</tr>");
        }

        b.Append("</tbody></table>");
    }

    internal const string Css = """
        :root{color-scheme:light dark;--fg:#1b1f23;--mut:#5f6b76;--line:#dfe3e8;--bg:#fff}
        @media(prefers-color-scheme:dark){:root{--fg:#e6e9ec;--mut:#9aa5b1;--line:#30363d;--bg:#16191d}}
        body{margin:0;background:var(--bg);color:var(--fg);font:14px/1.55 "Segoe UI",system-ui,sans-serif}
        main{max-width:920px;margin:0 auto;padding:40px 24px}
        h1{font-size:26px;margin:0}h2{font-size:17px;margin:36px 0 10px}h3{font-size:15px;margin:0 0 4px}
        header p,footer,.muted{color:var(--mut)}
        article{border-left:3px solid #4a7d8c;padding:4px 0 4px 14px;margin:0 0 18px}article p{margin:4px 0}
        article.attention{border-color:#c98a1b}article.critical{border-color:#c5483d}
        dl{display:grid;grid-template-columns:max-content 1fr;gap:4px 20px;margin:8px 0}dt{color:var(--mut)}dd{margin:0;overflow-wrap:anywhere}
        table{width:100%;border-collapse:collapse;margin:8px 0 16px}th{text-align:left;color:var(--mut);font-weight:600}
        th,td{padding:7px 12px 7px 0;border-bottom:1px solid var(--line);vertical-align:top;overflow-wrap:anywhere}
        .good{color:#2c7a4b;font-weight:600}.bad{color:#c5483d;font-weight:600}ul{padding-left:20px;margin:6px 0}
        footer{margin-top:40px;border-top:1px solid var(--line);padding-top:14px}
        @media print{:root{color-scheme:light;--fg:#111;--mut:#555;--line:#ccc;--bg:#fff}main{padding:0;max-width:none}article,tr,li{break-inside:avoid}h2{break-after:avoid}}
        """;
}
