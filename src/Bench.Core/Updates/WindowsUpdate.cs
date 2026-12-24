using Bench.Core.Localization;

namespace Bench.Core.Updates;

public enum UpdateAttempt { Succeeded, Failed, Other }

/// <summary>One entry of the update history of Windows.</summary>
public sealed record UpdateRecord(DateTimeOffset Time, string Title, UpdateAttempt Result, uint Code);

/// <summary>What Windows says about its own updates. Null always means "could not be read".</summary>
public sealed record WindowsUpdateState
{
    public DateTimeOffset? LastSearch { get; init; }
    public DateTimeOffset? LastInstall { get; init; }
    public bool RestartPending { get; init; }
    public DateTimeOffset? PausedUntil { get; init; }

    /// <summary>Updates are switched off by a policy of an organisation or a tuning program.</summary>
    public bool SwitchedOff { get; init; }

    /// <summary>Address of the update server of an organisation; empty on private PCs.</summary>
    public string Server { get; init; } = "";

    /// <summary>Services that updates need and that are set to never start.</summary>
    public IReadOnlyList<string> DisabledServices { get; init; } = [];
    public IReadOnlyList<UpdateRecord>? History { get; init; }
    public long? FreeBytes { get; init; }
}

public interface IWindowsUpdateProbe
{
    WindowsUpdateState Read();
}

public enum UpdateIssueKind { Services, SwitchedOff, Failing, NoSearch, Space, Restart, Paused, Managed }

/// <summary>The likely reason for a failed update, from its error code.</summary>
public enum UpdateCause { None, Space, Damaged, Cache, Network, Clock, InUse, Installer, Partition, Unknown }

/// <summary>What the user can do about it from here.</summary>
public enum UpdateRemedy { None, Reset, RepairWindows, Settings, Storage, Network, Clock }

/// <param name="Detail">The measured value: an update and its error code, a date, a list of services.</param>
public sealed record UpdateIssue(UpdateIssueKind Kind, bool IsProblem, UpdateRemedy Remedy, string Detail = "", UpdateCause Cause = UpdateCause.None)
{
    public string Title => Loc.T("wu.title." + Kind);
    public string Why => Loc.T(Kind == UpdateIssueKind.Failing ? "wu.cause." + Cause : "wu.why." + Kind);
    public string Suggestion => Loc.T(Kind == UpdateIssueKind.Failing ? "wu.do.cause." + Cause : "wu.do." + Kind);
}

/// <summary>Finds out why Windows does not get its updates. The rules are documented in docs/diagnostics.md.</summary>
public static class WindowsUpdateAudit
{
    public static readonly TimeSpan FailureWindow = TimeSpan.FromDays(30);
    public static readonly TimeSpan SearchDue = TimeSpan.FromDays(14);
    public const long NeededSpace = 10L << 30;

    private const uint CancelledByUser = 0x8024000B;

    /// <summary>Problems first, then what is only good to know.</summary>
    public static IReadOnlyList<UpdateIssue> Evaluate(WindowsUpdateState s, DateTimeOffset now)
    {
        var issues = new List<UpdateIssue>();
        if (s.SwitchedOff) issues.Add(new(UpdateIssueKind.SwitchedOff, true, UpdateRemedy.None));
        if (s.DisabledServices.Count > 0) issues.Add(new(UpdateIssueKind.Services, true, UpdateRemedy.Reset, string.Join(", ", s.DisabledServices)));
        issues.AddRange(Failing(s, now).Select(f =>
        {
            var cause = Cause(f.Code);
            return new UpdateIssue(UpdateIssueKind.Failing, true, Remedy(cause), $"{f.Title} · 0x{f.Code:X8}", cause);
        }));

        var paused = s.PausedUntil > now;
        // Updates that are paused, switched off or without a service are not searched for; that is no second problem.
        if (!paused && issues.Count == 0 && s.LastSearch is { } search && now - search > SearchDue)
            issues.Add(new(UpdateIssueKind.NoSearch, true, UpdateRemedy.Reset, Format.Date(search)));
        if (s.FreeBytes < NeededSpace && issues.All(i => i.Cause != UpdateCause.Space))
            issues.Add(new(UpdateIssueKind.Space, true, UpdateRemedy.Storage, Format.Bytes(s.FreeBytes.Value)));

        if (s.RestartPending) issues.Add(new(UpdateIssueKind.Restart, false, UpdateRemedy.Settings));
        if (paused) issues.Add(new(UpdateIssueKind.Paused, false, UpdateRemedy.Settings, Format.Date(s.PausedUntil!.Value)));
        if (s.Server.Length > 0) issues.Add(new(UpdateIssueKind.Managed, false, UpdateRemedy.None, s.Server));
        return issues;
    }

    /// <summary>The latest attempt of every update that has failed lately and has not succeeded since.</summary>
    public static IReadOnlyList<UpdateRecord> Failing(WindowsUpdateState s, DateTimeOffset now) => (s.History ?? [])
        .Where(u => u.Result != UpdateAttempt.Other && u.Title.Length > 0)
        .GroupBy(u => Key(u.Title), StringComparer.OrdinalIgnoreCase).Select(g => g.MaxBy(u => u.Time)!)
        .Where(u => u.Result == UpdateAttempt.Failed && u.Code != CancelledByUser && now - u.Time <= FailureWindow)
        .OrderByDescending(u => u.Time).ToList();

    /// <summary>The same update changes its title a little between attempts, but keeps its KB number.</summary>
    private static string Key(string title)
    {
        var at = title.IndexOf("KB", StringComparison.Ordinal);
        if (at < 0) return title;
        var digits = title[(at + 2)..].TakeWhile(char.IsAsciiDigit).Count();
        // The definitions of Microsoft Defender share one number for years. A later version replaces the one that failed, so that fits too.
        return digits >= 6 ? title.Substring(at, digits + 2) : title;
    }

    public static UpdateCause Cause(uint code) => code switch
    {
        0x80070070 => UpdateCause.Space,
        0x80073712 or 0x80073701 or 0x800F081F or 0x800F0831 or 0x800F0982 or 0x800F0983 or 0x800F0984 or 0x800F0986 or 0x800F0991 or 0x800F0900
            or 0x800F0905 or 0x800F0906 or 0x800F0907 or 0x80070490 or 0x800706BE or 0x800F0845 or 0x800F0988 or 0x8007371B => UpdateCause.Damaged,
        0x80070002 or 0x80070003 or 0x80246007 or 0x80248007 or 0x80240034 or 0x8007000D or 0x80070570 or 0x80242006 or 0x80246008
            or (>= 0x80248000 and <= 0x80248FFF) => UpdateCause.Cache,
        0x80072F8F => UpdateCause.Clock,
        (>= 0x80072EE0 and <= 0x80072F8E) or (>= 0x80244000 and <= 0x80244FFF) or 0x80D02002 or 0x80D05001 => UpdateCause.Network,
        0x80070020 or 0x80070005 or 0x80240016 or 0x80242016 or 0x8007045B => UpdateCause.InUse,
        0x80070643 or 0x80070641 or 0x80070652 or 0x80070663 => UpdateCause.Installer,
        0x800F0922 => UpdateCause.Partition,
        _ => UpdateCause.Unknown,
    };

    private static UpdateRemedy Remedy(UpdateCause cause) => cause switch
    {
        UpdateCause.Space => UpdateRemedy.Storage,
        UpdateCause.Damaged => UpdateRemedy.RepairWindows,
        UpdateCause.Network => UpdateRemedy.Network,
        UpdateCause.Clock => UpdateRemedy.Clock,
        UpdateCause.Cache or UpdateCause.Unknown => UpdateRemedy.Reset,
        _ => UpdateRemedy.Settings,
    };
}
