using System.Globalization;
using System.Text.RegularExpressions;

namespace Bench.Core.Repair;

/// <summary>
/// Reads what sfc and chkdsk say without depending on the Windows language. The exit code of sfc is 0 even when
/// it found damage it could not repair, so its result is taken from the servicing log, which is always in English.
/// </summary>
public static class ToolOutput
{
    // "23%" in most languages, "%23" in Turkish.
    private static readonly Regex Percent = new(@"(\d{1,3})(?:[.,]\d+)?\s*%|%\s*(\d{1,3})", RegexOptions.CultureInvariant);
    private static readonly Regex Repairable = new(@"\[SR\] Repairing file (.+) from store", RegexOptions.CultureInvariant);
    private static readonly Regex Lost = new(@"\[SR\] Could not reproject corrupted file (.+?);", RegexOptions.CultureInvariant);
    private static readonly Regex LostMember = new(@"\[SR\] Cannot repair member file \[[^\]]*\]['""]([^'""]+)['""]", RegexOptions.CultureInvariant);

    /// <summary>The last percentage in the text; chkdsk prints the total after the stage.</summary>
    public static int? LastPercent(string text)
    {
        var match = Percent.Matches(text).LastOrDefault();
        if (match is null) return null;
        var value = int.Parse(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value, CultureInfo.InvariantCulture);
        return value <= 100 ? value : null;
    }

    /// <param name="log">Lines of CBS.log, including those of earlier runs.</param>
    /// <param name="since">Local time at which sfc was started.</param>
    /// <param name="repaired">True when sfc was asked to repair and not only to check.</param>
    public static StageResult ReadFileCheck(IEnumerable<string> log, DateTime since, bool repaired)
    {
        var complete = false;
        var fixable = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var lost = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var members = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var start = since.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        foreach (var line in log)
        {
            if (line.Length < start.Length || !line.Contains("[SR]", StringComparison.Ordinal)) continue;
            if (string.CompareOrdinal(line, 0, start, 0, start.Length) < 0) continue;
            complete |= line.Contains("Verify complete", StringComparison.Ordinal);
            if (Repairable.Match(line) is { Success: true } r) fixable.Add(Clean(r.Groups[1].Value));
            else if (Lost.Match(line) is { Success: true } l) lost.Add(Clean(l.Groups[1].Value));
            else if (LostMember.Match(line) is { Success: true } m) members.Add(m.Groups[1].Value);
        }

        // Without this line the check never ran, for example because a restart is pending.
        if (!complete) return new StageResult(RepairStage.Files, StageOutcome.Failed);
        lost.UnionWith(members.Where(m => !lost.Any(p => p.EndsWith('\\' + m, StringComparison.OrdinalIgnoreCase))));
        if (repaired)
            return lost.Count > 0 ? new(RepairStage.Files, StageOutcome.Unrepairable, [.. lost])
                : fixable.Count > 0 ? new(RepairStage.Files, StageOutcome.Repaired, [.. fixable])
                : new(RepairStage.Files, StageOutcome.Healthy);
        fixable.UnionWith(lost);
        return fixable.Count > 0 ? new(RepairStage.Files, StageOutcome.Damaged, [.. fixable]) : new(RepairStage.Files, StageOutcome.Healthy);
    }

    // The log writes \??\C:\Windows\System32\\find.exe
    private static string Clean(string path) => path.Replace(@"\??\", "").Replace(@"\\", @"\");
}
