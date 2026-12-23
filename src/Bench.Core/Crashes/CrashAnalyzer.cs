using Bench.Core.Events;

namespace Bench.Core.Crashes;

/// <summary>A driver that several dumps have in common.</summary>
public sealed record CommonSuspect(CrashSuspect Suspect, int Dumps, int Total);

/// <summary>
/// Looks for drivers from outside Microsoft in a dump. Windows files are left out: they appear in every crash and
/// are almost never the cause. The rules are documented in docs/diagnostics.md.
/// </summary>
public static class CrashAnalyzer
{
    private const int MaxSuspects = 3;

    /// <summary>Codes whose parameters hold the address of the failing instruction or, for the display codes, of the display driver.</summary>
    private static readonly Dictionary<uint, int> AddressParameter = new()
    {
        [0x0A] = 3, [0xD1] = 3, [0xC5] = 3, [0x1E] = 1, [0x3B] = 1, [0x7E] = 1, [0x8E] = 1,
        [0x50] = 2, [0xCE] = 2, [0xD5] = 2, [0xD6] = 2, [0x116] = 1, [0x117] = 1,
    };

    private static readonly HashSet<string> Kernel = new(["ntoskrnl.exe", "ntkrnlmp.exe", "hal.dll"], StringComparer.OrdinalIgnoreCase);

    /// <param name="find">Looks a driver up on this PC; null when its file is gone.</param>
    public static CrashDump Analyze(Minidump dump, string id, DateTimeOffset written, Func<string, DriverFile?> find)
    {
        var suspects = new List<CrashSuspect>();
        var code = StopCodes.Normalize(dump.Code);
        var address = AddressParameter.TryGetValue(code, out var parameter) ? dump.Parameters[parameter] : dump.ExceptionAddress;
        Add(address, SuspectStrength.AtFault);

        // These codes are raised by broken hardware or memory. Whatever was running then is on the stack by accident.
        if (suspects.Count == 0 && StopCodes.Hint(code) is not ("hardware" or "disk" or "memory"))
            foreach (var word in dump.Stack)
            {
                Add(word, SuspectStrength.OnStack);
                if (suspects.Count == MaxSuspects) break;
            }

        return new CrashDump(id, dump.Time ?? written, dump.Code, suspects);

        void Add(ulong value, SuspectStrength strength)
        {
            if (dump.Modules.FirstOrDefault(m => m.Contains(value)) is not { } module || suspects.Any(s => s.Driver.Equals(module.Name, StringComparison.OrdinalIgnoreCase))) return;
            // Windows loads "dump_*" copies of the storage drivers only to write the dump itself.
            if (Kernel.Contains(module.Name) || module.Name.StartsWith("dump_", StringComparison.OrdinalIgnoreCase)) return;
            var file = find(module.Name);
            if (file?.Company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) == true) return;
            suspects.Add(new CrashSuspect(module.Name, strength, file?.Company ?? "", file?.Description ?? "", file?.Version ?? "",
                Replaced: file is not null && file.Stamp != module.Stamp, Missing: file is null));
        }
    }

    /// <summary>
    /// The driver to look at first: one that was at fault, preferably repeatedly, or one that was on the stack of
    /// at least two crashes. A single mention on a stack is not enough to name anybody.
    /// </summary>
    public static CommonSuspect? Common(IReadOnlyList<CrashDump> dumps) => dumps
        .SelectMany(d => d.Suspects).GroupBy(s => s.Driver, StringComparer.OrdinalIgnoreCase)
        .Where(g => g.Count() >= 2 || g.Any(s => s.Strength == SuspectStrength.AtFault))
        .OrderByDescending(g => g.Count(s => s.Strength == SuspectStrength.AtFault)).ThenByDescending(g => g.Count())
        .Select(g => new CommonSuspect(g.MaxBy(s => s.Strength)!, g.Count(), dumps.Count)).FirstOrDefault();

    /// <summary>Ever changing errors without a common driver are typical of faulty memory.</summary>
    public static bool SuggestsMemory(IReadOnlyList<CrashDump> dumps) =>
        dumps.Count >= 3 && dumps.Select(d => StopCodes.Normalize(d.Code)).Distinct().Count() >= 3 && Common(dumps) is null;
}
