using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Bench.Core.Stress;

namespace Bench.Platform;

/// <summary>
/// Keeps processor, memory, disk and graphics cards busy at the same time and compares every result with the
/// expected one. The threads that calculate run below normal priority, so the PC stays usable and the test can be stopped.
/// </summary>
public sealed class StressProbe : IStressProbe
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    public StressProgress Run(StressPlan plan, Action<StressProgress> report, CancellationToken cancel)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var cpu = plan.Parts.Contains(StressPart.Cpu) ? new CpuLoad() : null;
        var loads = new List<StressLoad>();
        if (cpu is not null) loads.Add(cpu);
        if (plan.Parts.Contains(StressPart.Memory)) loads.Add(new MemoryLoad());
        if (plan.Parts.Contains(StressPart.Disk)) loads.Add(new DiskLoad(plan.Folder));
        if (plan.Parts.Contains(StressPart.Graphics)) loads.AddRange(GraphicsLoad.ForAllCards());

        // The PC must not go to sleep in the middle of the test. The request ends together with this thread's work.
        Native.SetThreadExecutionState(Native.KeepAwake);
        var threads = loads.SelectMany(l => Enumerable.Range(0, l.Threads).Select(i => Start(l, i, stop.Token))).ToList();
        try
        {
            var clock = Stopwatch.StartNew();
            var speeds = new List<double>();
            var (lastTime, lastSteps) = (TimeSpan.Zero, 0L);
            while (clock.Elapsed < plan.Duration && !cancel.WaitHandle.WaitOne(Second))
            {
                if (cpu is not null)
                {
                    var (time, steps) = (clock.Elapsed, cpu.Steps);
                    speeds.Add((steps - lastSteps) / (time - lastTime).TotalSeconds);
                    (lastTime, lastSteps) = (time, steps);
                }

                report(new StressProgress(loads.Select(l => l.Result()).ToList(), Sustained(speeds)));
            }

            stop.Cancel();
            foreach (var thread in threads) thread.Join();
            return new StressProgress(loads.Select(l => l.Result()).ToList(), Sustained(speeds));
        }
        finally
        {
            stop.Cancel();
            foreach (var thread in threads) thread.Join();
            foreach (var load in loads) load.Dispose();
            Native.SetThreadExecutionState(Native.AllowSleep);
        }
    }

    /// <summary>Median of the last half minute against the one after the start. Null before both are independent of each other.</summary>
    private static double? Sustained(List<double> speeds)
    {
        const int settle = 5, window = 30;
        if (speeds.Count < 120) return null;
        var start = Median(speeds.GetRange(settle, window));
        return start <= 0 ? null : Math.Min(100, 100 * Median(speeds.GetRange(speeds.Count - window, window)) / start);

        static double Median(List<double> values) => values.Order().ElementAt(values.Count / 2);
    }

    private static Thread Start(StressLoad load, int index, CancellationToken stop)
    {
        var thread = new Thread(() =>
        {
            try
            {
                load.Work(index, stop);
            }
            catch (Exception ex)
            {
                // One part that cannot be tested must not end the test of the others.
                load.Fail(ex);
            }
        }) { IsBackground = true, Priority = load.Priority };
        thread.Start();
        return thread;
    }
}

/// <summary>One part of the PC under load.</summary>
internal abstract class StressLoad(StressPart part) : IDisposable
{
    private long _checks, _errors;
    private int _code, _skip;

    public virtual int Threads => 1;

    /// <summary>Disk and graphics card mostly wait; next to busy processors they would otherwise hardly get any work.</summary>
    public virtual ThreadPriority Priority => ThreadPriority.BelowNormal;
    protected virtual string Name => "";
    protected abstract long Bytes { get; }

    public StressPartResult Result() => new(part, Name, Interlocked.Read(ref _checks), Interlocked.Read(ref _errors), Bytes, (StressSkip)Volatile.Read(ref _skip), Volatile.Read(ref _code));

    public abstract void Work(int index, CancellationToken stop);

    public virtual void Dispose()
    {
    }

    /// <summary>An error before the first check means that the test could not start; afterwards the device has failed.</summary>
    public void Fail(Exception exception)
    {
        if (exception is OutOfMemoryException) Skip(StressSkip.NoMemory);
        else if (Interlocked.Read(ref _checks) == 0) Skip(StressSkip.Failed);
        else Volatile.Write(ref _code, exception.HResult);
    }

    protected void Skip(StressSkip reason)
    {
        if (Interlocked.Read(ref _checks) == 0) Volatile.Write(ref _skip, (int)reason);
    }

    protected void Checked(long errors)
    {
        Interlocked.Increment(ref _checks);
        if (errors > 0) Interlocked.Add(ref _errors, errors);
    }
}

/// <summary>Whole numbers, table lookups and wide floating point on every core. Each result is known in advance.</summary>
internal sealed class CpuLoad : StressLoad
{
    private const int Seeds = 16;
    private readonly ulong[] _expected = new ulong[Seeds];
    private long _steps;

    public CpuLoad() : base(StressPart.Cpu)
    {
        for (var i = 0; i < Seeds; i++) _expected[i] = Calculate((ulong)i);
    }

    public override int Threads => Environment.ProcessorCount;
    public long Steps => Interlocked.Read(ref _steps);
    protected override long Bytes => 0;

    public override void Work(int index, CancellationToken stop)
    {
        for (var i = index; !stop.IsCancellationRequested; i++)
        {
            Checked(Calculate((ulong)(i % Seeds)) == _expected[i % Seeds] ? 0 : 1);
            Interlocked.Increment(ref _steps);
        }
    }

    /// <summary>Takes about a millisecond. The same machine code every time, so equal input gives bit for bit equal output.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization | MethodImplOptions.NoInlining)]
    private static unsafe ulong Calculate(ulong seed)
    {
        var table = stackalloc ulong[512];
        var x = 0x9E3779B97F4A7C15 ^ (seed * 0xD1B54A32D192ED03);
        for (var i = 0; i < 512; i++) table[i] = x *= 6364136223846793005;

        var factor = new Vector<double>(0.999999);
        var (a, b, c, d) = (new Vector<double>(1.0 + seed), new Vector<double>(2.0 + seed), new Vector<double>(3.0 + seed), new Vector<double>(4.0 + seed));
        var (e, f, g, h) = (a * factor, b * factor, c * factor, d * factor);
        for (var i = 0; i < 100_000; i++)
        {
            x ^= x << 13;
            x ^= x >> 7;
            x ^= x << 17;
            table[x & 511] += x;
            a = a * factor + b;
            b = b * factor - a;
            c = c * factor + d;
            d = d * factor - c;
            e = e * factor + f;
            f = f * factor - e;
            g = g * factor + h;
            h = h * factor - g;
            // Keeps rounding from ever driving the numbers to zero or infinity, where every result would look right.
            if ((i & 63) != 63) continue;
            (a, b, c, d) = (Fold(a), Fold(b), Fold(c), Fold(d));
            (e, f, g, h) = (Fold(e), Fold(f), Fold(g), Fold(h));
        }

        for (var i = 0; i < 512; i++) x = BitOperations.RotateLeft(x, 5) ^ table[i];
        var sum = Hash(a) ^ (Hash(b) << 1) ^ (Hash(c) << 2) ^ (Hash(d) << 3) ^ (Hash(e) << 4) ^ (Hash(f) << 5) ^ (Hash(g) << 6) ^ (Hash(h) << 7);
        return x ^ sum;
    }

    /// <summary>Brings every number back between 1 and 2 and keeps all of its digits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector<double> Fold(Vector<double> v) =>
        Vector.AsVectorDouble((Vector.AsVectorUInt64(v) & new Vector<ulong>(0x000FFFFFFFFFFFFF)) | new Vector<ulong>(0x3FF0000000000000));

    private static ulong Hash(Vector<double> v)
    {
        var bits = Vector.AsVectorUInt64(v);
        ulong hash = 0;
        for (var i = 0; i < Vector<ulong>.Count; i++) hash = hash * 31 + bits[i];
        return hash;
    }
}

/// <summary>Writes and reads back more than half of the free memory, over and over.</summary>
internal sealed unsafe class MemoryLoad : StressLoad
{
    private const long Block = 64L << 20;

    /// <summary>What Windows and the open programs keep, so that they do not have to be moved to the disk.</summary>
    private const ulong Reserve = 1UL << 30;
    private const int Words = (int)(Block / sizeof(ulong));
    private readonly int _blocks;
    private long _bytes;

    public MemoryLoad() : base(StressPart.Memory)
    {
        var free = Free();
        _blocks = free < Reserve ? 0 : (int)Math.Min((free - Reserve) / (ulong)Block, free * 6 / 10 / (ulong)Block);
    }

    public override int Threads => Math.Clamp(Environment.ProcessorCount / 4, 1, Math.Max(1, _blocks));
    protected override long Bytes => Interlocked.Read(ref _bytes);

    public override void Work(int index, CancellationToken stop)
    {
        var count = _blocks / Threads + (index < _blocks % Threads ? 1 : 0);
        if (count == 0)
        {
            Skip(StressSkip.NoMemory);
            return;
        }

        var blocks = new List<nint>();
        try
        {
            for (var pass = 2UL; !stop.IsCancellationRequested; pass++)
            {
                for (var i = 0; i < Math.Max(count, blocks.Count) && !stop.IsCancellationRequested; i++)
                {
                    if (i == blocks.Count)
                    {
                        try
                        {
                            blocks.Add((nint)NativeMemory.AlignedAlloc((nuint)Block, 4096));
                        }
                        catch (OutOfMemoryException) when (i > 0)
                        {
                            // Another program was faster. What there is still makes a test.
                            count = i;
                            break;
                        }

                        Interlocked.Add(ref _bytes, Block);
                    }

                    Fill((ulong*)blocks[i], Seed(pass, i));
                }

                // Read back only now, when everything else has been written in between.
                for (var i = 0; i < blocks.Count && !stop.IsCancellationRequested; i++) Checked(Verify((ulong*)blocks[i], Seed(pass, i)));
                if (Free() > Reserve / 3 || blocks.Count < 2) continue;

                // Somebody else needs the memory now.
                NativeMemory.AlignedFree((void*)blocks[^1]);
                blocks.RemoveAt(blocks.Count - 1);
                Interlocked.Add(ref _bytes, -Block);
                count = blocks.Count;
            }
        }
        finally
        {
            foreach (var block in blocks) NativeMemory.AlignedFree((void*)block);
        }

        // Every bit is written as 0 and as 1: the next pass uses the opposite.
        ulong Seed(ulong pass, int block) => (((pass / 2) * 0x9E3779B97F4A7C15) ^ ((ulong)(index * 4096 + block) * 0xD1B54A32D192ED03)) ^ (pass % 2 == 0 ? 0 : ulong.MaxValue);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization | MethodImplOptions.NoInlining)]
    private static void Fill(ulong* block, ulong seed)
    {
        for (var i = 0; i < Words; i++) block[i] = ((ulong)i * 0x9E3779B97F4A7C15) ^ seed;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization | MethodImplOptions.NoInlining)]
    private static long Verify(ulong* block, ulong seed)
    {
        long errors = 0;
        for (var i = 0; i < Words; i++)
            if (block[i] != (((ulong)i * 0x9E3779B97F4A7C15) ^ seed)) errors++;
        return errors;
    }

    private static ulong Free()
    {
        var status = new Native.MemoryStatus { Length = (uint)Marshal.SizeOf<Native.MemoryStatus>() };
        return Native.GlobalMemoryStatusEx(ref status) ? Math.Min(status.AvailPhys, status.AvailPageFile) : 0;
    }
}

/// <summary>Reads one test file again and again, past the cache of Windows. It is rewritten only every ten minutes to spare the disk.</summary>
internal sealed unsafe class DiskLoad(string folder) : StressLoad(StressPart.Disk)
{
    private const int Block = 1 << 20;
    private const int Blocks = 1024;
    private const long FreeSpaceNeeded = 4L << 30;
    private const FileOptions Unbuffered = (FileOptions)0x20000000;
    private static readonly TimeSpan Rewrite = TimeSpan.FromMinutes(10);
    private long _bytes;

    public override ThreadPriority Priority => ThreadPriority.Normal;
    protected override long Bytes => Interlocked.Read(ref _bytes);

    public override void Work(int index, CancellationToken stop)
    {
        if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace < FreeSpaceNeeded)
        {
            Skip(StressSkip.NoSpace);
            return;
        }

        // Windows deletes the file even if Bench is ended.
        using var file = File.OpenHandle(Path.Combine(folder, $"bench-test-{Guid.NewGuid():N}.tmp"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            FileOptions.DeleteOnClose | Unbuffered, (long)Block * Blocks);
        var written = (byte*)NativeMemory.AlignedAlloc(Block, 4096);
        var read = (byte*)NativeMemory.AlignedAlloc(Block, 4096);
        try
        {
            var random = new Random();
            for (var pass = 0UL; !stop.IsCancellationRequested; pass++)
            {
                var clock = Stopwatch.StartNew();
                for (var i = 0; i < Blocks && !stop.IsCancellationRequested; i++)
                {
                    Pattern((ulong*)written, pass, i);
                    RandomAccess.Write(file, new ReadOnlySpan<byte>(written, Block), (long)i * Block);
                }

                // First in order, then at random places, which moves the heads of a hard disk.
                for (var n = 0; (n < Blocks || clock.Elapsed < Rewrite) && !stop.IsCancellationRequested; n++)
                {
                    var i = n / Blocks % 2 == 0 ? n % Blocks : random.Next(Blocks);
                    var target = new Span<byte>(read, Block);
                    target.Clear();
                    var length = RandomAccess.Read(file, target, (long)i * Block);
                    Pattern((ulong*)written, pass, i);
                    Interlocked.Add(ref _bytes, length);
                    Checked(target.SequenceEqual(new ReadOnlySpan<byte>(written, Block)) ? 0 : 1);
                }
            }
        }
        finally
        {
            NativeMemory.AlignedFree(written);
            NativeMemory.AlignedFree(read);
        }
    }

    /// <summary>Looks random, because some disks compress, and names its place, so that a block from the wrong place is noticed too.</summary>
    private static void Pattern(ulong* block, ulong pass, int index)
    {
        var x = (pass * 1_000_003 + (ulong)index + 1) * 0x9E3779B97F4A7C15;
        for (var i = 0; i < Block / sizeof(ulong); i++)
        {
            x ^= x << 13;
            x ^= x >> 7;
            x ^= x << 17;
            block[i] = x;
        }
    }
}
