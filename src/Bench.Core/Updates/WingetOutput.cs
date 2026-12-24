using System.Text.Json;

namespace Bench.Core.Updates;

/// <summary>
/// Reads what winget prints. It has no machine-readable list of updates, so its table is read by the position of the
/// columns. Their names are translated, but their order is fixed: name, id, version, available version.
/// </summary>
public static class WingetOutput
{
    private const char Cut = '…';
    private const int Columns = 4;

    /// <summary>All tables in the output: packages that have to be updated by name come in a second one.</summary>
    /// <exception cref="FormatException">There is a table without a readable row. "Nothing to update" would be wrong then.</exception>
    public static IReadOnlyList<ProgramUpdate> ReadUpdates(string output)
    {
        // A progress indicator redraws its line, so only what follows the last carriage return was visible.
        var lines = output.Replace("\r\n", "\n").Split('\n').Select(l => l[(l.LastIndexOf('\r') + 1)..].TrimEnd()).ToList();
        var updates = new List<ProgramUpdate>();
        for (var i = 1; i < lines.Count; i++)
        {
            if (lines[i].Length < 10 || lines[i].Any(c => c != '-')) continue;
            var starts = Starts(lines[i - 1]);
            if (starts.Count < Columns) continue;
            var before = updates.Count;
            for (i++; i < lines.Count && Split(lines[i], starts) is { } cells; i++)
                updates.Add(new ProgramUpdate(cells[1], cells[0], cells[2], cells[3]));
            if (updates.Count == before) throw new FormatException("winget printed a table that cannot be read.");
            i--;
        }

        return updates.DistinctBy(u => u.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Ids that winget shortened to fit its table, completed from the list of installed packages.</summary>
    /// <returns>Without the updates whose id stays unclear: guessing would update the wrong program.</returns>
    public static IReadOnlyList<ProgramUpdate> Complete(IReadOnlyList<ProgramUpdate> updates, IReadOnlyCollection<string> installed) => updates.Select(u =>
    {
        if (!IsCut(u)) return u;
        var matches = installed.Where(id => id.StartsWith(u.Id.TrimEnd(Cut), StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
        return matches.Count == 1 ? u with { Id = matches[0] } : null;
    }).OfType<ProgramUpdate>().ToList();

    public static bool IsCut(ProgramUpdate update) => update.Id.EndsWith(Cut);

    /// <summary>Package ids in the file "winget export" writes.</summary>
    public static IReadOnlyCollection<string> ReadExport(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.TryGetProperty("Sources", out var sources)
            ? sources.EnumerateArray().SelectMany(s => s.GetProperty("Packages").EnumerateArray()).Select(p => p.GetProperty("PackageIdentifier").GetString() ?? "").ToList()
            : [];
    }

    /// <summary>Documented exit codes of winget.</summary>
    public static UpdateResult ReadResult(int code) => new(unchecked((uint)code) switch
    {
        0 => UpdateOutcome.Done,
        0x8A150109 or 0x8A15010B => UpdateOutcome.Restart,
        0x8A150101 or 0x8A150103 or 0x8A150111 => UpdateOutcome.InUse,
        0x8A150102 or 0x8A15010A => UpdateOutcome.Busy,
        0x8A15010C => UpdateOutcome.Cancelled,
        0x8A150105 => UpdateOutcome.NoSpace,
        0x8A150107 or 0x8A150008 => UpdateOutcome.NoNetwork,
        0x8A15010F or 0x8A15003A => UpdateOutcome.Blocked,
        0x8A15002B or 0x8A15010D => UpdateOutcome.NotApplicable,
        _ => UpdateOutcome.Failed,
    }, code);

    /// <summary>Positions, in character cells, at which the column names start. Only the Korean translation has blanks in its names.</summary>
    private static List<int> Starts(string header)
    {
        header = header.Replace("장치 ID", "장치_ID").Replace("사용 가능", "사용_가능");
        var starts = new List<int>();
        var cell = 0;
        for (var i = 0; i < header.Length; i++)
        {
            if (header[i] != ' ' && (i == 0 || header[i - 1] == ' ')) starts.Add(cell);
            cell += Width(header[i]);
        }

        return starts;
    }

    /// <summary>Null when the line is not a row of the table: in a row a word starts wherever a column does.</summary>
    private static string[]? Split(string line, List<int> starts)
    {
        var index = new List<int>();
        var cell = 0;
        for (var i = 0; i < line.Length && index.Count < starts.Count; i++)
        {
            if (cell == starts[index.Count])
            {
                if (line[i] == ' ' || (i > 0 && line[i - 1] != ' ')) return null;
                index.Add(i);
            }

            cell += Width(line[i]);
        }

        if (index.Count < Columns) return null;
        return index.Select((start, n) => line[start..(n + 1 < index.Count ? index[n + 1] : line.Length)].Trim()).ToArray();
    }

    /// <summary>East Asian characters take two cells.</summary>
    private static int Width(char c) => c is >= '\u1100' and <= '\u115F' or >= '\u2E80' and <= '\uA4CF' or >= '\uAC00' and <= '\uD7A3' or >= '\uF900' and <= '\uFAFF' or >= '\uFE30' and <= '\uFE6F' or >= '\uFF00' and <= '\uFF60' ? 2 : 1;
}
