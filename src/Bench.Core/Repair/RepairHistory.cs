using System.Text.Json;
using Bench.Core.Data;

namespace Bench.Core.Repair;

public sealed record RepairRecord(DateTimeOffset Time, IReadOnlyList<StageResult> Results)
{
    public bool HasDamage => Results.Any(r => r.Outcome is StageOutcome.Damaged or StageOutcome.Unrepairable);
}

/// <summary>Remembers the latest result per target, so damage stays visible until it is gone.</summary>
public sealed class RepairHistory(SettingsStore store)
{
    /// <summary>In place of a drive: the last reset of Windows Update.</summary>
    public const string Updates = "updates";

    /// <param name="volume">"C:" for a drive, empty for Windows itself.</param>
    public RepairRecord? Read(string volume)
    {
        try
        {
            return store.Get(Key(volume)) is { } text ? JsonSerializer.Deserialize<RepairRecord>(text) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Save(string volume, RepairRecord record) => store.Set(Key(volume), JsonSerializer.Serialize(record));

    private static string Key(string volume) => "repair." + (volume.Length > 0 ? volume : "windows");
}
