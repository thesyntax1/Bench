namespace Bench.Core.Actions;

public enum ActionKind { StartupDisabled, StartupEnabled, Cleanup, RecycleBinEmptied, DnsFlushed, ProcessEnded }

public enum ActionState { Pending, Completed, Undone, Expired, Failed }

public sealed record ActionRecord(
    string Id,
    ActionKind Kind,
    DateTimeOffset Created,
    string Title,
    ActionState State,
    string Payload,
    long Bytes,
    DateTimeOffset? UndoUntil)
{
    public bool CanUndo(DateTimeOffset now) => State == ActionState.Completed
        && Kind is ActionKind.StartupDisabled or ActionKind.StartupEnabled or ActionKind.Cleanup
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
