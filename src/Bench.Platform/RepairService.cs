using System.IO.Pipes;
using Bench.Core.Repair;

namespace Bench.Platform;

/// <summary>
/// Starts the elevated helper and listens to it over a pipe that only carries messages back.
/// Stopping closes the pipe; the helper then ends a check, but never interrupts a repair half way.
/// </summary>
public sealed class RepairService : IRepairService
{
    public async Task<IReadOnlyList<StageResult>> RunAsync(RepairJob job, string volume, IProgress<RepairMessage> progress, CancellationToken cancel)
    {
        var name = RepairHelper.PipePrefix + Guid.NewGuid().ToString("N");
        await using var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var helper = await Task.Run(() => Elevation.Start(RepairHelper.Switch, job.ToString(), volume.Length > 0 ? volume : "-", name), cancel).ConfigureAwait(false);

        await Elevation.ConnectAsync(pipe, helper, cancel).ConfigureAwait(false);

        var results = new List<StageResult>();
        using var reader = new StreamReader(pipe);
        while (await reader.ReadLineAsync(cancel).ConfigureAwait(false) is { } line)
        {
            if (RepairMessage.Parse(line) is not { } message) continue;
            progress.Report(message);
            if (message.Result is { } result) results.Add(result);
        }

        if (results.Count < RepairHelper.Stages(job).Count) throw new InvalidOperationException("The repair helper ended before it was finished.");
        return results;
    }
}
