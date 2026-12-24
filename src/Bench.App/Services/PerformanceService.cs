using System.IO;
using Bench.Core.Data;
using Bench.Core.Localization;
using Bench.Core.Performance;

namespace Bench.App.Services;

/// <summary>Runs the speed test and keeps its results.</summary>
/// <param name="testGate">Two tests at the same time would measure each other.</param>
public sealed class PerformanceService(IPerformanceProbe probe, RecordStore<PerformanceResult> store, SemaphoreSlim testGate, FreezeService freezes)
{
    public IReadOnlyList<PerformanceResult> Read() => store.Read();

    public void Delete(string id) => store.Delete(id);

    public async Task<PerformanceResult> RunAsync(string folder, IProgress<PerformanceStage> progress, CancellationToken cancel)
    {
        if (!testGate.Wait(0, cancel)) throw new InvalidOperationException(Loc.T("perf.testbusy"));
        freezes.Paused = true;
        try
        {
            Directory.CreateDirectory(folder);
            return await Task.Factory.StartNew(() =>
            {
                var result = probe.Run(folder, progress, cancel);
                store.Save(result);
                return result;
            }, cancel, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        finally
        {
            freezes.Paused = false;
            testGate.Release();
        }
    }
}
