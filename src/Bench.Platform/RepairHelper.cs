using System.Diagnostics;
using System.IO.Pipes;
using System.Management;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Bench.Core.Repair;

namespace Bench.Platform;

/// <summary>
/// The elevated side of <see cref="RepairService"/>: <c>--repair &lt;job&gt; &lt;drive|-&gt; &lt;pipe&gt;</c>. It runs only the fixed
/// Windows tools below, found by their full path, and takes nothing from its caller but a job and a drive letter.
/// </summary>
public static class RepairHelper
{
    public const string Switch = "--repair";
    internal const string PipePrefix = "Bench.Repair.";
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(1);

    internal static IReadOnlyList<RepairStage> Stages(RepairJob job) => job switch
    {
        RepairJob.CheckDisk => [RepairStage.Disk],
        RepairJob.ResetUpdates => [RepairStage.Updates],
        _ => [RepairStage.Image, RepairStage.Files],
    };

    public static int Run(string[] args)
    {
        if (args is not [Switch, var name, var volume, var pipeName] || !Enum.GetNames<RepairJob>().Contains(name)) return 2;
        if (!Regex.IsMatch(pipeName, @"^Bench\.Repair\.[0-9a-f]{32}\z")) return 2;
        var job = Enum.Parse<RepairJob>(name);
        if (job == RepairJob.CheckDisk ? !Regex.IsMatch(volume, @"^[A-Z]:\z") : volume != "-") return 2;
        if (!SystemProbe.IsElevated) return 5;

        // The caller has fewer rights than this process, so it may identify it but not act in its name.
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.None, TokenImpersonationLevel.Identification);
        using var stop = new CancellationTokenSource();
        try
        {
            pipe.Connect(10_000);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return 1;
        }

        var link = new Link(pipe, () =>
        {
            // Nobody listens any more. A check is pointless then; a repair is safer finished.
            if (job is not (RepairJob.RepairWindows or RepairJob.ResetUpdates)) stop.Cancel();
        });
        try
        {
            foreach (var stage in Stages(job)) RunStage(link, job, stage, volume, stop.Token);
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 3;
        }
    }

    private static void RunStage(Link link, RepairJob job, RepairStage stage, string volume, CancellationToken stop)
    {
        link.Send(new RepairMessage(stage, null));
        StageResult result;
        // Repeating the last message notices a closed pipe even while a tool stays silent for minutes.
        using (new Timer(_ => link.Repeat(), null, Heartbeat, Heartbeat))
        {
            void Report(int percent) => link.Send(new RepairMessage(stage, percent));
            try
            {
                result = stage switch
                {
                    RepairStage.Image => ComponentStore.Run(job == RepairJob.RepairWindows, Report, stop),
                    RepairStage.Files => CheckFiles(job == RepairJob.RepairWindows, Report, stop),
                    RepairStage.Updates => WindowsUpdateReset.Run(Report),
                    _ => CheckDisk(volume, Report, stop),
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One broken tool must not hide what the others find.
                result = new StageResult(stage, StageOutcome.Failed, ex.HResult);
            }
        }

        stop.ThrowIfCancellationRequested();
        link.Send(new RepairMessage(stage, 100, result));
    }

    private static StageResult CheckFiles(bool repair, Action<int> report, CancellationToken stop)
    {
        var started = DateTime.Now;
        RunTool("sfc.exe", repair ? "/scannow" : "/verifyonly", Encoding.Unicode, report, stop);
        return ToolOutput.ReadFileCheck(ServicingLog(started), started, repair);
    }

    /// <summary>The current log and any part of it that Windows moved aside while the check was running.</summary>
    private static IEnumerable<string> ServicingLog(DateTime since)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Logs", "CBS");
        foreach (var file in Directory.EnumerateFiles(folder, "*.log").Where(f => Path.GetFileName(f).Equals("CBS.log", StringComparison.OrdinalIgnoreCase) || File.GetLastWriteTime(f) >= since.AddSeconds(-1)))
        {
            using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            while (reader.ReadLine() is { } line) yield return line;
        }
    }

    private static StageResult CheckDisk(string volume, Action<int> report, CancellationToken stop)
    {
        var finished = false;
        var code = RunTool("chkdsk.exe", $"{volume} /scan", Encoding.Latin1, percent =>
        {
            finished |= percent == 100;
            report(percent);
        }, stop);
        return ToolOutput.ReadDiskCheck(code, VolumeHealth(volume[0]), finished);
    }

    /// <summary>What Windows itself remembers about the volume after the check; 0 is healthy.</summary>
    private static int? VolumeHealth(char letter)
    {
        try
        {
            using var search = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", $"SELECT HealthStatus FROM MSFT_Volume WHERE DriveLetter = '{letter}'");
            foreach (var row in search.Get())
                using (row) return Convert.ToInt32(row["HealthStatus"]);
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException)
        {
            // The exit code alone has to do.
        }

        return null;
    }

    private static int RunTool(string file, string arguments, Encoding encoding, Action<int> report, CancellationToken stop)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, file), arguments)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = encoding,
        };
        using var tool = Process.Start(start) ?? throw new InvalidOperationException($"{file} did not start.");
        using var kill = stop.Register(() =>
        {
            try
            {
                tool.Kill();
            }
            catch (InvalidOperationException)
            {
                // It has just finished by itself.
            }
        });

        // Progress lines end in a carriage return and arrive in pieces, so the tail is kept for the next read.
        var buffer = new char[4096];
        var tail = "";
        int read;
        while ((read = tool.StandardOutput.Read(buffer, 0, buffer.Length)) > 0)
        {
            tail += new string(buffer, 0, read);
            if (ToolOutput.LastPercent(tail) is { } percent) report(percent);
            tail = tail[Math.Max(tail.LastIndexOfAny(['\r', '\n']) + 1, tail.Length - 200)..];
        }

        tool.WaitForExit();
        stop.ThrowIfCancellationRequested();
        return tool.ExitCode;
    }

    /// <summary>Writes one message per line and notices when the other side is gone.</summary>
    private sealed class Link(Stream pipe, Action lost)
    {
        private readonly Lock _gate = new();
        private RepairMessage? _last;
        private bool _closed;

        public void Send(RepairMessage message)
        {
            lock (_gate)
            {
                if (message == _last) return;
                _last = message;
                Write(message);
            }
        }

        public void Repeat()
        {
            lock (_gate)
                if (_last is { Result: null } message) Write(message);
        }

        private void Write(RepairMessage message)
        {
            if (_closed) return;
            try
            {
                pipe.Write(Encoding.UTF8.GetBytes(message.ToLine() + "\n"));
                pipe.Flush();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                _closed = true;
                lost();
            }
        }
    }
}
