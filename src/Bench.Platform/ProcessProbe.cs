using System.ComponentModel;
using System.Diagnostics;
using Bench.Core.Processes;

namespace Bench.Platform;

/// <summary>
/// Reads every process with a single kernel call. No handle is opened per process, which keeps sampling
/// cheap and also covers protected processes that would refuse a handle.
/// </summary>
public sealed unsafe class ProcessProbe : IProcessProbe
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private byte[] _buffer = new byte[512 * 1024];

    public IReadOnlyList<ProcessSample> Sample()
    {
        lock (_gate)
        {
            while (true)
            {
                fixed (byte* start = _buffer)
                {
                    var status = Native.NtQuerySystemInformation(Native.SystemProcessInformation, start, (uint)_buffer.Length, out var needed);
                    if (status == 0) return Parse(start);
                    if (status != Native.StatusInfoLengthMismatch) throw new Win32Exception($"NtQuerySystemInformation failed: 0x{status:X8}");
                    // Leave headroom: more processes may start before the retry.
                    needed = Math.Max(needed, (uint)_buffer.Length) + 128 * 1024;
                    _buffer = new byte[needed];
                }
            }
        }
    }

    public ProcessIdentity Identify(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            var path = process.MainModule?.FileName;
            if (path is null) return new ProcessIdentity(null, null, null);
            var info = FileVersionInfo.GetVersionInfo(path);
            return new ProcessIdentity(path, Clean(info.FileDescription), Clean(info.CompanyName));
        }
        catch (Exception ex) when (ex is Win32Exception or ArgumentException or InvalidOperationException or IOException)
        {
            return new ProcessIdentity(null, null, null);
        }
    }

    public void Terminate(int pid, DateTimeOffset expectedStart)
    {
        using var process = Process.GetProcessById(pid);
        // The PID may have been handed to a different program since the list was drawn.
        if (Math.Abs((process.StartTime - expectedStart.LocalDateTime).TotalSeconds) > 1)
            throw new InvalidOperationException("The process has already exited.");
        process.Kill();
        process.WaitForExit(5000);
    }

    private List<ProcessSample> Parse(byte* cursor)
    {
        var samples = new List<ProcessSample>(300);
        while (true)
        {
            ref readonly var p = ref *(Native.ProcessInformation*)cursor;
            var pid = (int)p.UniqueProcessId;
            if (pid != 0) // PID 0 is the idle counter, not a program
            {
                samples.Add(new ProcessSample(
                    pid,
                    (int)p.InheritedFromUniqueProcessId,
                    Name(p),
                    p.CreateTime > 0 ? DateTimeOffset.FromFileTime(p.CreateTime) : DateTimeOffset.MinValue,
                    TimeSpan.FromTicks(p.UserTime + p.KernelTime),
                    // Some environments leave the private figure empty; the full working set is the closest measured value.
                    p.WorkingSetPrivateSize > 0 ? p.WorkingSetPrivateSize : (long)p.WorkingSetSize,
                    p.ReadTransferCount,
                    p.WriteTransferCount,
                    (int)p.HandleCount,
                    (int)p.NumberOfThreads) { HardFaults = p.HardFaultCount });
            }

            if (p.NextEntryOffset == 0) return samples;
            cursor += p.NextEntryOffset;
        }
    }

    /// <summary>Interns names so repeated sampling does not allocate a new string per process.</summary>
    private string Name(in Native.ProcessInformation p)
    {
        if (p.ImageNameBuffer == 0 || p.ImageNameLength == 0) return "System";
        var span = new ReadOnlySpan<char>((void*)p.ImageNameBuffer, p.ImageNameLength / sizeof(char));
        var lookup = _names.GetAlternateLookup<ReadOnlySpan<char>>();
        if (lookup.TryGetValue(span, out var name)) return name;
        name = span.ToString();
        _names[name] = name;
        return name;
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
