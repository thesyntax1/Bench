using System.Net;
using System.Text;
using Bench.Core.Localization;
using Bench.Core.Machine;
using Bench.Core.Reports;
using Bench.Core.Stress;

namespace Bench.Core.Comparison;

/// <summary>One page to hand over with the PC: what was wrong, what was done, what changed.</summary>
public static class ComparisonReport
{
    /// <summary>Cannot occur in the text, where every bracket is encoded.</summary>
    private const string LogoMark = "<!--logo-->";

    /// <param name="stress">Endurance test made in the course of the work.</param>
    public static string ToHtml(ComparisonCase item, SystemInfo system, ServiceProfile profile, StressResult? stress, string appVersion, bool hideIdentity)
    {
        var after = item.After ?? throw new ArgumentException("The second measurement is missing.", nameof(item));
        var result = Comparer.Compare(item.Before, after);
        var business = profile.Business.Trim();
        var title = item.Title.Length > 0 ? item.Title : Loc.T(business.Length > 0 ? "compare.report.service" : "compare.report.title");
        var b = new StringBuilder(8 * 1024);
        b.Append($"<!doctype html><html lang=\"{Loc.Language}\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>{E(title)}</title><style>{ReportBuilder.Css}{Css}</style></head><body><main>");
        if (business.Length > 0 || profile.Logo is not null || profile.Contact.Trim().Length > 0)
            b.Append($"<div class=\"business\"><div><b>{E(business)}</b><p>{E(profile.Contact.Trim())}</p></div>{(profile.Logo is null ? "" : LogoMark)}</div>");
        b.Append($"<header><h1>{E(title)}</h1><p>{E(Loc.T("compare.period", Format.DateTime(item.Before.Time), Format.DateTime(after.Time)))}</p></header>");

        var facts = new List<KeyValuePair<string, string>>();
        if (item.Customer.Trim().Length > 0) facts.Add(new(Loc.T("compare.customer"), item.Customer.Trim()));
        if (item.Reference.Trim().Length > 0) facts.Add(new(Loc.T("compare.reference"), item.Reference.Trim()));
        if (!hideIdentity) facts.Add(new(Loc.T("compare.pc"), system.MachineName));
        facts.AddRange(
        [
            new("Windows", $"{system.OsName} ({system.OsBuild})"),
            new(Loc.T("health.cpu"), system.CpuName),
            new(Loc.T("health.memory"), Format.Bytes(system.MemoryTotal)),
        ]);
        if (profile.PreparedBy.Trim().Length > 0) facts.Add(new(Loc.T("compare.preparedby"), profile.PreparedBy.Trim()));
        ReportBuilder.Pairs(b, facts);
        if (item.Note.Trim().Length > 0)
        {
            ReportBuilder.Section(b, "compare.note");
            b.Append($"<p style=\"white-space:pre-line\">{E(item.Note.Trim())}</p>");
        }

        if (item.Work.Count > 0)
        {
            ReportBuilder.Section(b, "compare.work");
            b.Append("<ul>");
            foreach (var w in item.Work) b.Append($"<li>{E(w.Text)} <span class=\"muted\">{E(Format.DateTime(w.Time))}{(w.ByBench ? "" : " · " + E(Loc.T("compare.noticed")))}</span></li>");
            b.Append("</ul>");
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

        if (stress is not null) ReportBuilder.Endurance(b, stress);
        // Only a workshop hands something over; for oneself there is nobody to sign.
        if (business.Length > 0) b.Append($"<div class=\"sign\"><div>{E(Loc.T("compare.sign.business"))}</div><div>{E(Loc.T("compare.sign.customer"))}</div></div>");
        b.Append($"<footer>{E(Loc.T("compare.footer", appVersion))}</footer></main></body></html>");
        var html = ReportBuilder.Redact(b.ToString(), system.MachineName, hideIdentity, WebUtility.HtmlEncode);
        // Added last, because a short PC name could also occur inside the encoded image.
        return profile.Logo is null ? html : html.Replace(LogoMark, $"<img alt=\"{E(business)}\" src=\"data:image/png;base64,{Convert.ToBase64String(profile.Logo)}\">");
    }

    private const string Css = """

        .business{display:flex;justify-content:space-between;align-items:flex-start;gap:24px;border-bottom:1px solid var(--line);padding-bottom:16px;margin-bottom:28px}
        .business b{font-size:17px}.business p{margin:4px 0 0;color:var(--mut);white-space:pre-line}.business img{max-width:240px;max-height:80px}
        .sign{display:flex;gap:48px;padding-top:72px;break-inside:avoid}.sign div{flex:1;border-top:1px solid var(--fg);padding-top:6px;color:var(--mut)}
        @media print{body{font-size:11px;line-height:1.3}main{padding:0}h1{font-size:19px}h2{font-size:13px;margin:9px 0 3px;break-after:avoid}h3{font-size:12px}th,td{padding:2px 10px 2px 0}table{margin:3px 0 6px}dl{gap:0 16px;margin:4px 0}article{margin:0 0 8px}.business{padding-bottom:6px;margin-bottom:10px}.business img{max-height:60px}.sign{padding-top:30px}footer{margin-top:8px;padding-top:4px;break-before:avoid}}
        """;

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
