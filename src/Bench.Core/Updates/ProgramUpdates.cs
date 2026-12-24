using Bench.Core.Localization;

namespace Bench.Core.Updates;

public sealed record ProgramUpdate(string Id, string Name, string Installed, string Available)
{
    /// <summary>From this number on a program counts its monthly releases, like browsers do, and a step means nothing.</summary>
    private const int CountsReleases = 40;

    /// <summary>The first number goes up, 7.0 to 9.0. Such a step can break files, add-ons or databases of the old version.</summary>
    public bool IsMajor => First(Installed) is { } from && First(Available) is { } to && to > from && from < CountsReleases;

    private static int? First(string version)
    {
        var digits = new string(version.SkipWhile(c => !char.IsAsciiDigit(c)).TakeWhile(char.IsAsciiDigit).ToArray());
        return int.TryParse(digits, out var number) ? number : null;
    }
}

public enum UpdateOutcome { Done, Restart, InUse, Busy, Cancelled, NoSpace, NoNetwork, Blocked, NotApplicable, Failed }

public sealed record UpdateResult(UpdateOutcome Outcome, int Code = 0)
{
    public bool IsDone => Outcome is UpdateOutcome.Done or UpdateOutcome.Restart;
    public string Text => Loc.T("prog.outcome." + Outcome, $"0x{Code:X8}");
}

/// <summary>Finds and installs newer versions of programs through winget, the package manager of Windows.</summary>
public interface IProgramUpdater
{
    /// <summary>False when winget is not on this PC.</summary>
    bool IsAvailable { get; }

    Task<IReadOnlyList<ProgramUpdate>> FindAsync(CancellationToken cancel);

    /// <summary>Installs one update. The setup program of the publisher asks for administrator rights itself where it needs them.</summary>
    Task<UpdateResult> InstallAsync(ProgramUpdate update, CancellationToken cancel);
}
