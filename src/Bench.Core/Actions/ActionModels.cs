using System.Text.Json;
using Bench.Core.Localization;

namespace Bench.Core.Actions;

public enum ActionKind { StartupDisabled, StartupEnabled, Cleanup, RecycleBinEmptied, DnsFlushed, ProcessEnded, WindowsRepaired, DiskChecked, DriverChanged, ProgramUpdated, UpdatesReset }

public enum ActionState { Pending, Completed, Undone, Expired, Failed }

/// <param name="Subject">Name of the program that was changed; empty when the kind says it all.</param>
public sealed record ActionRecord(
    string Id,
    ActionKind Kind,
    DateTimeOffset Created,
    string Subject,
    ActionState State,
    string Payload,
    long Bytes,
    DateTimeOffset? UndoUntil)
{
    /// <summary>What was done, in the current language. Only facts are stored, never a finished sentence.</summary>
    public string Describe() => Loc.T("action.kind." + Kind, Kind == ActionKind.Cleanup
        ? string.Join(", ", (JsonSerializer.Deserialize<string[]>(Payload) ?? []).Select(id => Loc.T("cleanup." + id)))
        : Subject);

    public bool CanUndo(DateTimeOffset now) => State == ActionState.Completed
        && Kind is ActionKind.StartupDisabled or ActionKind.StartupEnabled or ActionKind.Cleanup or ActionKind.DriverChanged
        && (UndoUntil is null || UndoUntil > now);
}

/// <summary>What the user sees before anything changes. No action runs without one of these being confirmed.</summary>
public sealed record ActionPlan(
    string Title,
    string Reason,
    IReadOnlyList<string> Steps,
    IReadOnlyList<string> Unaffected,
    string UndoNote,
    bool IsReversible,
    bool RequiresAdmin,
    string ConfirmLabel);
