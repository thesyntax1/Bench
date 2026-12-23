using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Bench.Core.Performance;

namespace Bench.Platform;

/// <summary>
/// Short, fixed workloads. The figures compare this PC with itself; they are not meant for a comparison with
/// other tools or other PCs. The work of a test must not change without raising the version of the results.
/// </summary>
public sealed unsafe class PerformanceProbe : IPerformanceProbe
{
    private const int Rounds = 3;
    private const int StepsPerBatch = 50_000;
    private const int Block = 1 << 20;
    private const int Page = 4096;
    private const long FileSize = 512L << 20;
    private const long FreeSpaceNeeded = 2L << 30;
    private const FileOptions Unbuffered = (FileOptions)0x20000000;
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan CpuRound = TimeSpan.FromSeconds(1.2);
    private static readonly TimeSpan SustainedTime = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan ShortRound = TimeSpan.FromSeconds(0.8);
    private static readonly TimeSpan DiskRound = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan WriteLimit = TimeSpan.FromSeconds(12);
    private static ulong _sink;

    public PerformanceResult Run(string folder, IProgress<PerformanceStage> progress, CancellationToken cancel)
    {
        var drive = Path.GetPathRoot(Path.GetFullPath(folder))!;
        if (new DriveInfo(drive).AvailableFreeSpace < FreeSpaceNeeded) throw new IOException(Bench.Core.Localization.Loc.T("perf.nospace", drive.TrimEnd('\\')));

        progress.Report(PerformanceStage.Preparing);
        var battery = Native.GetSystemPowerStatus(out var power) && power.AcLine == 0;
        var busy = Load(Settle, cancel);
        var results = new List<Measurement>();

        progress.Report(PerformanceStage.Cpu);
        Steps(StepsPerBatch); // compiles the method before the clock starts
        results.Add(Repeat(PerformanceMetric.CpuSingle, () => Single(CpuRound, cancel)));
        progress.Report(PerformanceStage.CpuAll);
        results.AddRange(AllCores(cancel));
        progress.Report(PerformanceStage.Memory);
        results.AddRange(Memory(cancel));
        results.AddRange(Disk(folder, progress, cancel));
        return new PerformanceResult(Guid.NewGuid().ToString("N"), DateTimeOffset.Now, drive.TrimEnd('\\'), PerformanceResult.CurrentVersion, battery, busy, results);
    }

    private static double Load(TimeSpan time, CancellationToken cancel)
    {
        Native.GetSystemTimes(out var idle, out var kernel, out var user);
        cancel.WaitHandle.WaitOne(time);
        cancel.ThrowIfCancellationRequested();
        Native.GetSystemTimes(out var idle2, out var kernel2, out var user2);
        var total = kernel2 + user2 - kernel - user;
        return total <= 0 ? 0 : Math.Clamp(100.0 * (total - (idle2 - idle)) / total, 0, 100);
    }

    /// <summary>Median of the rounds; one disturbed round does not count.</summary>
    private static Measurement Repeat(PerformanceMetric metric, Func<double> round)
    {
        var values = Enumerable.Range(0, Rounds).Select(_ => round()).Order().ToArray();
        var median = values[Rounds / 2];
        return new Measurement(metric, median, median > 0 ? 100 * (values[^1] - values[0]) / median : 0);
    }

    /// <returns>Million steps per second on one core.</returns>
    private static double Single(TimeSpan time, CancellationToken cancel)
    {
        var clock = Stopwatch.StartNew();
        long steps = 0;
        while (clock.Elapsed < time)
        {
            cancel.ThrowIfCancellationRequested();
            Steps(StepsPerBatch);
            steps += StepsPerBatch;
        }

        return steps / clock.Elapsed.TotalSeconds / 1e6;
    }

    /// <summary>Integer work, table lookups and floating point in the mix of ordinary programs. Without tiered compilation, so every run executes the same code.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization | MethodImplOptions.NoInlining)]
    private static void Steps(int count)
    {
        var table = stackalloc ulong[512];
        ulong x = 0x9E3779B97F4A7C15;
        for (var i = 0; i < 512; i++) table[i] = x *= 6364136223846793005;
        var sum = 1.0;
        for (var i = 0; i < count; i++)
        {
            x ^= x << 13;
            x ^= x >> 7;
            x ^= x << 17;
            ref var slot = ref table[x & 511];
            slot += x;
            sum = sum * 0.999999 + (slot >> 40) * 1e-6;
            if ((slot & 7) == 3) sum = Math.Sqrt(sum + 1);
        }

        _sink = x + (ulong)sum;
    }

    /// <summary>Full load on all cores long enough to show whether the processor can keep its speed.</summary>
    private static Measurement[] AllCores(CancellationToken cancel)
    {
        const int slices = 12;
        var done = new long[slices];
        var clock = Stopwatch.StartNew();
        var threads = Enumerable.Range(0, Environment.ProcessorCount).Select(_ =>
        {
            var thread = new Thread(() =>
            {
                while (!cancel.IsCancellationRequested)
                {
                    Steps(StepsPerBatch);
                    var slice = (int)(clock.Elapsed / SustainedTime * slices);
                    if (slice >= slices) return;
                    Interlocked.Add(ref done[slice], StepsPerBatch);
                }
            }) { IsBackground = true };
            thread.Start();
            return thread;
        }).ToList();
        foreach (var thread in threads) thread.Join();
        cancel.ThrowIfCancellationRequested();

        // The first second is left out: threads start one after another and the clock speed is still rising.
        var speeds = done.Select(d => d / (SustainedTime.TotalSeconds / slices) / 1e6).ToArray();
        var start = speeds[1..4].Order().ToArray();
        var end = speeds[^3..].Order().ToArray();
        var spread = 100 * (start[2] - start[0]) / start[1];
        return [new Measurement(PerformanceMetric.CpuMulti, start[1], spread), new Measurement(PerformanceMetric.CpuSustained, Math.Min(100, 100 * end[1] / start[1]), spread)];
    }

    private static Measurement[] Memory(CancellationToken cancel)
    {
        const int size = 64 << 20, line = 64, lines = size / line;
        var from = (byte*)NativeMemory.AlignedAlloc(size, Page);
        var to = (byte*)NativeMemory.AlignedAlloc(size, Page);
        try
        {
            NativeMemory.Fill(from, size, 1);
            NativeMemory.Fill(to, size, 2);
            var copy = Repeat(PerformanceMetric.MemoryCopy, () =>
            {
                var clock = Stopwatch.StartNew();
                long bytes = 0;
                while (clock.Elapsed < ShortRound)
                {
                    cancel.ThrowIfCancellationRequested();
                    Buffer.MemoryCopy(from, to, size, size);
                    bytes += size;
                }

                return bytes / clock.Elapsed.TotalSeconds;
            });

            // One closed random path through all lines, so no address can be guessed before the previous one arrived.
            var order = new int[lines];
            for (var i = 0; i < lines; i++) order[i] = i;
            new Random(1).Shuffle(order);
            for (var i = 0; i < lines; i++) *(int*)(from + (long)order[i] * line) = order[(i + 1) % lines];
            var position = 0;
            var latency = Repeat(PerformanceMetric.MemoryLatency, () =>
            {
                var clock = Stopwatch.StartNew();
                long reads = 0;
                while (clock.Elapsed < ShortRound)
                {
                    cancel.ThrowIfCancellationRequested();
                    position = Follow(from, position, StepsPerBatch);
                    reads += StepsPerBatch;
                }

                return clock.Elapsed.TotalNanoseconds / reads;
            });
            return [copy, latency];
        }
        finally
        {
            NativeMemory.AlignedFree(from);
            NativeMemory.AlignedFree(to);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization | MethodImplOptions.NoInlining)]
    private static int Follow(byte* memory, int position, int count)
    {
        for (var i = 0; i < count; i++) position = *(int*)(memory + (long)position * 64);
        return position;
    }

    private static List<Measurement> Disk(string folder, IProgress<PerformanceStage> progress, CancellationToken cancel)
    {
        // Past the Windows file cache, otherwise the test would measure memory. Windows deletes the file even if Bench is ended.
        using var file = File.OpenHandle(Path.Combine(folder, $"bench-test-{Guid.NewGuid():N}.tmp"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            FileOptions.DeleteOnClose | Unbuffered, FileSize);
        var buffer = (byte*)NativeMemory.AlignedAlloc(Block, Page);
        try
        {
            // Some disks compress, so the data must look random.
            var data = new Span<byte>(buffer, Block);
            new Random(2).NextBytes(data);

            progress.Report(PerformanceStage.DiskWrite);
            var clock = Stopwatch.StartNew();
            var parts = new List<double>();
            long length = 0, partStart = 0;
            var partTime = TimeSpan.Zero;
            while (length < FileSize && clock.Elapsed < WriteLimit)
            {
                cancel.ThrowIfCancellationRequested();
                RandomAccess.Write(file, data, length);
                length += Block;
                if (length % (FileSize / 4) != 0) continue;
                parts.Add((length - partStart) / (clock.Elapsed - partTime).TotalSeconds);
                (partStart, partTime) = (length, clock.Elapsed);
            }

            var speed = length / clock.Elapsed.TotalSeconds;
            var results = new List<Measurement> { new(PerformanceMetric.DiskWrite, speed, parts.Count > 1 ? 100 * (parts.Max() - parts.Min()) / speed : 0) };
            var random = new Random(3);
            var pages = length / Page;
            results.Add(Repeat(PerformanceMetric.DiskRandomWrite, () => PerSecond(() => RandomAccess.Write(file, new ReadOnlySpan<byte>(buffer, Page), random.NextInt64(pages) * Page))));

            progress.Report(PerformanceStage.DiskRead);
            results.Add(Repeat(PerformanceMetric.DiskRead, () =>
            {
                var time = Stopwatch.StartNew();
                long bytes = 0;
                while (bytes < length && time.Elapsed < DiskRound)
                {
                    cancel.ThrowIfCancellationRequested();
                    bytes += RandomAccess.Read(file, new Span<byte>(buffer, Block), bytes);
                }

                return bytes / time.Elapsed.TotalSeconds;
            }));
            results.Add(Repeat(PerformanceMetric.DiskRandomRead, () => PerSecond(() => RandomAccess.Read(file, new Span<byte>(buffer, Page), random.NextInt64(pages) * Page))));
            return results.OrderBy(r => r.Metric).ToList();
        }
        finally
        {
            NativeMemory.AlignedFree(buffer);
        }

        double PerSecond(Action operation)
        {
            var time = Stopwatch.StartNew();
            var count = 0;
            while (time.Elapsed < ShortRound)
            {
                cancel.ThrowIfCancellationRequested();
                operation();
                count++;
            }

            return count / time.Elapsed.TotalSeconds;
        }
    }
}
