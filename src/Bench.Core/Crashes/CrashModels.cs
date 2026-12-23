using System.Text.Json.Serialization;
using Bench.Core.Data;
using Bench.Core.Events;
using Bench.Core.Localization;

namespace Bench.Core.Crashes;

/// <summary>How closely a driver is tied to the crash.</summary>
public enum SuspectStrength { OnStack, AtFault }

/// <summary>A driver file as it is on the PC now. <paramref name="Stamp"/> identifies the exact build.</summary>
public sealed record DriverFile(string Company, string Description, string Version, uint Stamp);

/// <param name="Replaced">The file was updated after the crash, so the version is not the one that was running.</param>
/// <param name="Missing">The file is no longer on this PC.</param>
public sealed record CrashSuspect(string Driver, SuspectStrength Strength, string Company, string Description, string Version, bool Replaced, bool Missing)
{
    [JsonIgnore]
    public string Suggestion => Missing ? Loc.T("dump.do.missing", Driver)
        : Replaced ? Loc.T("dump.do.replaced", Driver)
        : Loc.T("dump.do.driver", Description.Length > 0 ? $"{Driver} ({Description})" : Driver);

    public string Describe() => string.Join(" · ", new[] { Driver, Description, Company, Version }.Where(t => t.Length > 0));
}

/// <summary>The result of reading one dump.</summary>
public sealed record CrashDump(string Id, DateTimeOffset Time, uint Code, IReadOnlyList<CrashSuspect> Suspects) : IRecord
{
    public const string Kind = "dump";

    [JsonIgnore]
    public string CodeName => StopCodes.Name(Code);

    [JsonIgnore]
    public string Why => Suspects switch
    {
        [{ Strength: SuspectStrength.AtFault } first, ..] => Loc.T("dump.why.fault", first.Driver),
        [_, ..] => Loc.T("dump.why.stack", string.Join(", ", Suspects.Select(s => s.Driver))),
        _ => Loc.T(StopCodes.Hint(Code) is "hardware" or "disk" or "memory" ? "dump.why.hardware" : "dump.why.none"),
    };

    [JsonIgnore]
    public string Suggestion => Suspects is [var first, ..] ? first.Suggestion : Loc.T("incident.bsod.why." + StopCodes.Hint(Code));
}

public interface IDumpSource
{
    /// <summary>False when Windows is set to keep no dumps, so there will never be anything to read.</summary>
    bool Records { get; }

    /// <summary>Reads the newest dumps. Asks for administrator rights; throws <see cref="OperationCanceledException"/> when they are declined.</summary>
    Task<IReadOnlyList<CrashDump>> ReadAsync(CancellationToken cancel);
}
