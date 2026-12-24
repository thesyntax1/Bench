using Bench.Core.Localization;

namespace Bench.Core.Updates;

public sealed record ProgramUpdate(string Id, string Name, string Installed, string Available);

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
