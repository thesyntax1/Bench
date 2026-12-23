using System.Net;
using System.Text;
using Bench.Core.Localization;
using Bench.Core.Machine;
using Bench.Core.Reports;

namespace Bench.Core.Comparison;

/// <summary>One page to hand over with the PC: what was wrong, what was done, what changed.</summary>
public static class ComparisonReport
{
    public static string ToHtml(ComparisonCase item, SystemInfo system, string preparedBy, string appVersion, bool hideIdentity)
    {
        var after = item.After ?? throw new ArgumentException("The second measurement is missing.", nameof(item));
        var result = Comparer.Compare(item.Before, after);
        var title = item.Title.Length > 0 ? item.Title : Loc.T("compare.report.title");
        var b = new StringBuilder(8 * 1024);
        b.Append($"<!doctype html><html lang=\"{Loc.Language}\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>{E(title)}</title><style>{ReportBuilder.Css}</style></head><body><main>");
        b.Append($"<header><h1>{E(title)}</h1><p>{E(Loc.T("compare.period", Format.DateTime(item.Before.Time), Format.DateTime(after.Time)))}</p></header>");

        var facts = new List<KeyValuePair<string, string>>
        {
            new(Loc.T("compare.pc"), system.MachineName),
            new("Windows", $"{system.OsName} ({system.OsBuild})"),
            new(Loc.T("health.cpu"), system.CpuName),
            new(Loc.T("health.memory"), Format.Bytes(system.MemoryTotal)),
        };
        if (preparedBy.Trim().Length > 0) facts.Add(new(Loc.T("compare.preparedby"), preparedBy.Trim()));
        ReportBuilder.Pairs(b, facts);
        if (item.Note.Trim().Length > 0)
        {
            ReportBuilder.Section(b, "compare.note");
            b.Append($"<p style=\"white-space:pre-line\">{E(item.Note.Trim())}</p>");
        }

        Findings(b, "compare.gone", result.Gone, "good");
        Findings(b, "compare.new", result.New, "bad");
        Findings(b, "compare.remaining", result.Remaining, "");

        ReportBuilder.Section(b, "compare.measurements");
        b.Append($"<table><thead><tr><th></th><th>{E(Loc.T("compare.before"))}</th><th>{E(Loc.T("compare.after"))}</th><th>{E(Loc.T("compare.change"))}</th></tr></thead><tbody>");
        foreach (var line in result.Lines)
        {
            var style = line.Verdict switch { ComparisonVerdict.Better => " class=\"good\"", ComparisonVerdict.Worse => " class=\"bad\"", _ => " class=\"muted\"" };
            b.Append($"<tr><td>{E(line.Label)}</td><td>{E(line.Before)}</td><td>{E(line.After)}</td><td{style}>{E(line.Change)}</td></tr>");
        }

        b.Append($"</tbody></table><p class=\"muted\">{E(Loc.T("compare.fair"))}</p>");

        if (item.Work.Count > 0)
        {
            ReportBuilder.Section(b, "compare.work");
            b.Append("<ul>");
            foreach (var w in item.Work) b.Append($"<li>{E(w.Text)} <span class=\"muted\">{E(Format.DateTime(w.Time))}{(w.ByBench ? "" : " · " + E(Loc.T("compare.noticed")))}</span></li>");
            b.Append("</ul>");
        }

        b.Append($"<footer>{E(Loc.T("compare.footer", appVersion))}</footer></main></body></html>");
        return ReportBuilder.Redact(b.ToString(), system.MachineName, hideIdentity, WebUtility.HtmlEncode);
    }

    private static void Findings(StringBuilder b, string key, IReadOnlyList<KnownFinding> findings, string style)
    {
        if (findings.Count == 0) return;
        ReportBuilder.Section(b, key);
        b.Append("<ul>");
        foreach (var f in findings) b.Append($"<li class=\"{style}\">{E(f.Title)}</li>");
        b.Append("</ul>");
    }

    private static string E(string text) => ReportBuilder.E(text);
}
