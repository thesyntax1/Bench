namespace Bench.Core.Diagnostics;

public enum FindingSeverity { Info, Attention, Critical }

/// <summary>Where the user can act on a finding.</summary>
public enum FindingTarget { None, Health, Storage, Startup, Processes, Events, Crashes, Freezes, Performance, Stress, Network, Repair, Security, Updates, Drivers, Actions }

/// <summary>A conclusion together with the numbers it rests on and the reason it matters.</summary>
public sealed record Finding(
    string Id,
    FindingSeverity Severity,
    string Title,
    string Why,
    string Suggestion,
    IReadOnlyList<KeyValuePair<string, string>> Evidence,
    FindingTarget Target);
