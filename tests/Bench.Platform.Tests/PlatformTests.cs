using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Bench.Core.Changes;
using Bench.Core.Startup;
using Bench.Core.Stress;
using Bench.Core.Updates;
using Bench.Platform;
using Microsoft.Win32;

namespace Bench.Platform.Tests;

/// <summary>These run against the real machine, so they check plausibility rather than exact values.</summary>
public class PlatformTests
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    [Fact]
    public void System_readings_are_plausible()
    {
        var probe = new SystemProbe();
        var info = probe.GetSystemInfo();
        Assert.NotEqual("", info.OsName);
        Assert.True(info.LogicalCores > 0);
        Assert.InRange(info.BootTime, DateTimeOffset.Now.AddYears(-2), DateTimeOffset.Now);
        probe.Sample();
        Thread.Sleep(300);
        var sample = probe.Sample();
        Assert.InRange(sample.CpuPercent, 0, 100);
        Assert.InRange(sample.MemoryPercent, 1, 100);
        Assert.Contains(probe.GetVolumes(), v => v.IsSystem && v.TotalBytes > 0);
    }

    [Fact]
    public void Hardware_that_cannot_be_read_is_null_not_an_error() => Assert.NotNull(new SystemProbe().GetHardware());

    [Fact]
    public void Process_list_contains_this_process_with_its_start_time()
    {
        using var self = Process.GetCurrentProcess();
        var sample = Assert.Single(new ProcessProbe().Sample(), p => p.Pid == Environment.ProcessId);
        Assert.InRange((sample.StartTime.LocalDateTime - self.StartTime).TotalSeconds, -2, 2);
        Assert.True(sample.CpuTime > TimeSpan.Zero);
    }

    [Fact]
    public void Process_with_a_different_start_time_is_never_ended()
    {
        using var child = Process.Start(new ProcessStartInfo("cmd.exe", "/c pause") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true })!;
        try
        {
            var probe = new ProcessProbe();
            Assert.Throws<InvalidOperationException>(() => probe.Terminate(child.Id, child.StartTime.AddMinutes(-5)));
            Assert.False(child.HasExited);
            probe.Terminate(child.Id, child.StartTime);
            Assert.True(child.WaitForExit(5000));
        }
        finally
        {
            if (!child.HasExited) child.Kill();
        }
    }

    [Fact]
    public void Startup_entry_is_switched_without_touching_its_command()
    {
        const string name = "BenchTestEntry";
        const string command = "\"C:\\Windows\\System32\\cmd.exe\" /c exit";
        using var run = Registry.CurrentUser.CreateSubKey(RunPath, writable: true);
        run.SetValue(name, command);
        try
        {
            var store = new StartupStore();
            StartupEntry Entry() => store.Read().Single(e => e.Source == StartupSource.UserRegistry && e.ValueName == name);
            Assert.True(Entry().IsEnabled && Entry().TargetExists);
            store.SetEnabled(Entry().Id, false);
            Assert.False(Entry().IsEnabled);
            Assert.Equal(command, run.GetValue(name));
            store.SetEnabled(Entry().Id, true);
            Assert.True(Entry().IsEnabled);
        }
        finally
        {
            run.DeleteValue(name, throwOnMissingValue: false);
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedPath, writable: true);
            approved?.DeleteValue(name, throwOnMissingValue: false);
        }
    }

    [Theory]
    [InlineData("--set-startup")]
    [InlineData("--set-startup", "MachineRegistry|X", "maybe")]
    [InlineData("--set-startup", "..\\..\\Other", "on")]
    public void Elevated_helper_rejects_malformed_requests(params string[] args) => Assert.Equal(2, StartupStore.RunHelper(args));

    [Fact]
    public void Recycle_bin_can_be_measured() => Assert.True(new RecycleBin().Query().Bytes >= 0);

    [Fact]
    public void Installed_programs_and_the_Windows_build_are_listed()
    {
        const string path = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BenchTestProgram";
        var probe = new InventoryProbe(new StartupStore());
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(path, writable: true))
            {
                key.SetValue("DisplayName", "Bench test program");
                key.SetValue("DisplayVersion", "1.2.3");
                key.SetValue("InstallDate", "20260301");
                key.SetValue("DisplayIcon", "\"C:\\Tools\\Bench test\\app.exe\",0");
            }

            var program = Assert.Single(probe.Read(InventoryKind.Program)!, i => i.Id == "BenchTestProgram");
            Assert.Equal(("Bench test program", "1.2.3", @"C:\Tools\Bench test"), (program.Name, program.Version, program.Location));
            Assert.Equal(TimeWindow.Day(new DateOnly(2026, 3, 1)), program.Installed);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
        }

        Assert.NotEqual("", Assert.Single(probe.Read(InventoryKind.Windows)!).Version);
    }

    [Theory]
    [InlineData("Format", "-", "Bench.Repair.0123456789abcdef0123456789abcdef")]
    [InlineData("0", "-", "Bench.Repair.0123456789abcdef0123456789abcdef")]
    [InlineData("CheckDisk", "C: /f", "Bench.Repair.0123456789abcdef0123456789abcdef")]
    [InlineData("CheckDisk", "-", "Bench.Repair.0123456789abcdef0123456789abcdef")]
    [InlineData("CheckWindows", "C:", "Bench.Repair.0123456789abcdef0123456789abcdef")]
    [InlineData("CheckWindows", "-", "other")]
    public void Repair_helper_accepts_only_its_fixed_jobs(string job, string volume, string pipe) =>
        Assert.Equal(2, RepairHelper.Run([RepairHelper.Switch, job, volume, pipe]));

    [Fact]
    public void Drivers_are_named_and_versioned_or_unavailable() =>
        Assert.All(new InventoryProbe(new StartupStore()).Read(InventoryKind.Driver) ?? [], d => Assert.True(d.Name.Length > 0 && d.Version.Length > 0));

    [Fact]
    public void Activity_counters_move_forward()
    {
        var probe = new ActivityProbe();
        var first = probe.Read();
        Thread.Sleep(300);
        var second = probe.Read();
        Assert.InRange((second.Awake - first.Awake).TotalSeconds, 0.2, 5);
        Assert.Equal(Environment.ProcessorCount, second.Cores.Count);
        Assert.All(second.Cores.Zip(first.Cores), c => Assert.True(c.First.Kernel + c.First.User >= c.Second.Kernel + c.Second.User));
        // Null is allowed: some virtual machines have no disk Windows can count.
        Assert.All(second.Disks ?? [], d => Assert.True(d.QueryTime > 0 && d.Bytes >= 0));
    }

    [Fact]
    public void Performance_test_measures_everything_and_leaves_no_file()
    {
        var folder = Directory.CreateTempSubdirectory("bench-perf-").FullName;
        try
        {
            var result = new PerformanceProbe().Run(folder, new Progress<Core.Performance.PerformanceStage>(), CancellationToken.None);
            Assert.Equal(Enum.GetValues<Core.Performance.PerformanceMetric>(), result.Measurements.Select(m => m.Metric));
            Assert.All(result.Measurements, m => Assert.True(m.Value > 0, m.Metric.ToString()));
            Assert.InRange(result[Core.Performance.PerformanceMetric.CpuSustained]!.Value, 1, 100);
            Assert.Empty(Directory.GetFiles(folder));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Cancelled_performance_test_stops_at_once_and_leaves_no_file()
    {
        var folder = Directory.CreateTempSubdirectory("bench-perf-").FullName;
        try
        {
            using var cancel = new CancellationTokenSource(500);
            var clock = Stopwatch.StartNew();
            Assert.ThrowsAny<OperationCanceledException>(() => new PerformanceProbe().Run(folder, new Progress<Core.Performance.PerformanceStage>(), cancel.Token));
            Assert.InRange(clock.Elapsed.TotalSeconds, 0, 5);
            Assert.Empty(Directory.GetFiles(folder));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Endurance_test_loads_every_part_without_false_errors()
    {
        var folder = Directory.CreateTempSubdirectory("bench-stress-").FullName;
        try
        {
            var reports = 0;
            var result = new StressProbe().Run(new StressPlan(TimeSpan.FromSeconds(30), Enum.GetValues<StressPart>(), folder), _ => reports++, CancellationToken.None);
            Assert.InRange(reports, 10, 31);
            Assert.Null(result.SustainedPercent);
            Assert.All(result.Parts, p => Assert.Equal((0L, 0), (p.Errors, p.Code)));
            Assert.DoesNotContain(result.Parts, p => p.Skip == StressSkip.Failed);
            Assert.True(result.Parts.Single(p => p.Part == StressPart.Cpu).Checks > 100);
            // Large memory may still be written to when the time is over.
            Assert.All(result.Parts.Where(p => p.Part != StressPart.Memory), p => Assert.True(p.WasTested || p.Skip != StressSkip.None, p.ToString()));
            Assert.Empty(Directory.GetFiles(folder));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Cancelled_endurance_test_ends_quickly()
    {
        using var cancel = new CancellationTokenSource(1500);
        var clock = Stopwatch.StartNew();
        new StressProbe().Run(new StressPlan(TimeSpan.FromMinutes(5), [StressPart.Cpu, StressPart.Memory], Path.GetTempPath()), _ => { }, cancel.Token);
        Assert.InRange(clock.Elapsed.TotalSeconds, 1, 10);
    }

    [Fact]
    public async Task Shader_and_processor_calculate_the_same()
    {
        // Machines without a graphics card have the one that Windows calculates itself.
        using var load = GraphicsLoad.Software();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var work = Task.Run(() => load.Work(0, stop.Token));
        while (!work.IsCompleted && load.Result().Checks < 20) await Task.Delay(100);
        stop.Cancel();
        await work;
        var result = load.Result();
        Assert.True(result is { WasTested: true, Errors: 0, Code: 0 }, result.ToString());
    }

    [Fact]
    public async Task Report_becomes_a_pdf()
    {
        if (!PdfPrinter.IsAvailable) return;
        var file = Path.Combine(Path.GetTempPath(), $"bench-{Guid.NewGuid():N}.pdf");
        try
        {
            Assert.True(await PdfPrinter.PrintAsync("<!doctype html><html><head><meta charset=\"utf-8\"></head><body><h1>Ölçüm raporu</h1></body></html>", file));
            Assert.InRange(new FileInfo(file).Length, 1000, 10_000_000);
            Assert.Equal("A4", PdfPrinter.Paper(new RegionInfo("TR")));
            var width = PdfPrinter.Paper(RegionInfo.CurrentRegion) == "A4" ? "59" : "612";
            Assert.Contains($"/MediaBox [0 0 {width}", System.Text.Encoding.Latin1.GetString(await File.ReadAllBytesAsync(file)));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Security_state_is_plausible()
    {
        var state = new SecurityProbe().Read();
        Assert.True(state.Build > 10000);
        // The support dates are those of the desktop editions, so a server is reported without one.
        using var version = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        Assert.Equal(version?.GetValue("InstallationType") as string == "Client", state.Edition.Length > 0);
        Assert.NotNull(state.AsksBeforeChanges);
        Assert.NotNull(state.RemoteDesktop);
        if (state.Accounts is { } accounts) Assert.All(accounts, a => Assert.NotEqual("", a.Name));
    }

    [Fact]
    public void Windows_Update_is_read_without_starting_anything()
    {
        var state = new WindowsUpdateProbe().Read();
        Assert.True(state.FreeBytes > 0);
        Assert.All(state.DisabledServices, s => Assert.DoesNotContain(' ', s));
        Assert.True(state.LastSearch is null || state.LastSearch <= DateTimeOffset.Now.AddMinutes(5));
        Assert.All(state.History ?? [], u => Assert.InRange(u.Time, DateTimeOffset.Now.AddYears(-20), DateTimeOffset.Now.AddMinutes(5)));
    }

    [Fact]
    public void Drivers_are_listed_with_packages_of_their_own() => Assert.All(new DriverStore().Read(), d =>
    {
        Assert.NotEmpty(d.Devices);
        Assert.DoesNotContain(d.Others, o => o.Inf == d.Current.Inf);
    });

    [Theory]
    [InlineData("--driver", "oem1.inf")]
    [InlineData("--driver", @"C:\Temp\evil.inf", @"PCI\1")]
    [InlineData("--driver", "machine.inf", @"PCI\1")]
    [InlineData("--driver", "oem1.inf\n", @"PCI\1")]
    public void Driver_helper_refuses_anything_but_stored_packages(params string[] arguments) => Assert.Equal(87, DriverHelper.Run(arguments));

    [Theory]
    [InlineData("--all")]
    [InlineData("a b")]
    [InlineData("")]
    public async Task Program_id_can_never_become_an_option(string id) =>
        await Assert.ThrowsAsync<ArgumentException>(() => new ProgramUpdater().InstallAsync(new ProgramUpdate(id, "", "1", "2"), CancellationToken.None));

    [Fact]
    public void Foreign_files_among_the_dumps_are_skipped()
    {
        var folder = Directory.CreateTempSubdirectory("bench-dumps").FullName;
        try
        {
            Assert.Empty(DumpHelper.ReadAll(Path.Combine(folder, "missing")));
            File.WriteAllBytes(Path.Combine(folder, "empty.dmp"), []);
            File.WriteAllBytes(Path.Combine(folder, "other.dmp"), new byte[100_000]);
            Assert.Empty(DumpHelper.ReadAll(folder));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Files_of_Windows_are_told_from_others()
    {
        Assert.True(DumpHelper.BelongsToWindows(Path.Combine(Environment.SystemDirectory, "drivers", "ntfs.sys")));
        var file = Path.GetTempFileName();
        Assert.False(DumpHelper.BelongsToWindows(file));
        File.Delete(file);
        Assert.False(DumpHelper.BelongsToWindows(file));
    }

    [Theory]
    [InlineData("--dumps")]
    [InlineData("--dumps", "other")]
    [InlineData("--dumps", "Bench.Dumps.0123456789abcdef0123456789abcdef\\x")]
    public void Dump_helper_accepts_only_its_own_pipe(params string[] args) => Assert.Equal(2, DumpHelper.Run(args));

    [Fact]
    public void A_window_that_handles_no_messages_is_noticed()
    {
        const uint visible = 0x10000000;
        using var done = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            var window = CreateWindowEx(0, "STATIC", "Bench test", visible, 0, 0, 200, 100, 0, 0, 0, 0);
            PeekMessage(out _, 0, 0, 0, 0);
            done.Wait();
            DestroyWindow(window);
        });
        thread.Start();
        try
        {
            var probe = new ActivityProbe();
            Assert.DoesNotContain(Environment.ProcessId, probe.Read().NotResponding);
            Assert.True(SpinWait.SpinUntil(() =>
            {
                Thread.Sleep(500);
                return probe.Read().NotResponding.Contains(Environment.ProcessId);
            }, TimeSpan.FromSeconds(15)));

            // By now Windows has covered the window with a copy that belongs to dwm.exe.
            Thread.Sleep(3000);
            var frozen = probe.Read().NotResponding;
            Assert.Contains(Environment.ProcessId, frozen);
            Assert.DoesNotContain(Process.GetProcessesByName("dwm"), p => frozen.Contains(p.Id));
        }
        finally
        {
            done.Set();
            thread.Join();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam, LParam;
        public uint Time;
        public int X, Y;
    }

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowEx(uint extendedStyle, string type, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint module, nint parameter);

    [DllImport("user32.dll", EntryPoint = "PeekMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(out Message message, nint window, uint first, uint last, uint remove);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint window);
}
