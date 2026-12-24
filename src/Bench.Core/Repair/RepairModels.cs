using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bench.Core.Repair;

public enum RepairJob { CheckWindows, RepairWindows, CheckDisk, ResetUpdates }

public enum RepairStage { Image, Files, Disk, Updates }

/// <summary><see cref="Damaged"/> means a repair can be tried, <see cref="Unrepairable"/> that it was tried in vain.</summary>
public enum StageOutcome { Healthy, Damaged, Repaired, Unrepairable, Failed }

/// <param name="Files">Damaged files, where the tool names them.</param>
/// <param name="Code">Windows error code when the stage failed.</param>
[method: JsonConstructor]
public sealed record StageResult(RepairStage Stage, StageOutcome Outcome, IReadOnlyList<string> Files, int Code = 0)
{
    public StageResult(RepairStage stage, StageOutcome outcome, int code = 0) : this(stage, outcome, [], code)
    {
    }
}

/// <summary>One line from the elevated helper: either progress or the result of a stage.</summary>
/// <param name="Percent">Null while Windows reports none.</param>
public sealed record RepairMessage(RepairStage Stage, int? Percent, StageResult? Result = null)
{
    private static readonly JsonSerializerOptions Options = new() { Converters = { new JsonStringEnumConverter() } };

    public string ToLine() => JsonSerializer.Serialize(this, Options);

    public static RepairMessage? Parse(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<RepairMessage>(line, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public interface IRepairService
{
    /// <summary>Runs in an elevated helper. Throws <see cref="OperationCanceledException"/> when the user declines or stops it.</summary>
    /// <param name="volume">"C:" for a disk check, otherwise empty.</param>
    Task<IReadOnlyList<StageResult>> RunAsync(RepairJob job, string volume, IProgress<RepairMessage> progress, CancellationToken cancel);
}
