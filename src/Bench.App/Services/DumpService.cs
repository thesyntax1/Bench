using Bench.Core.Crashes;
using Bench.Core.Data;

namespace Bench.App.Services;

/// <summary>Reads crash dumps on request and remembers the results, so administrator rights are needed only once per crash.</summary>
public sealed class DumpService(IDumpSource source, RecordStore<CrashDump> store)
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(365);

    /// <summary>False when Windows is set to keep no dumps.</summary>
    public bool Records => source.Records;

    public IReadOnlyList<CrashDump> Read() => store.Read();

    /// <summary>Number of readable dumps Windows has kept.</summary>
    public async Task<int> RefreshAsync()
    {
        var dumps = await source.ReadAsync(CancellationToken.None);
        foreach (var dump in dumps) store.Save(dump);
        store.Prune(DateTimeOffset.Now - Retention);
        return dumps.Count;
    }
}
