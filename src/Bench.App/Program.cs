using System.IO;
using System.Windows;
using Bench.App.Services;
using Bench.Core.Localization;
using Bench.Platform;

namespace Bench.App;

public static class Program
{
    public const string RestartSwitch = "--restart";
    public const string UninstallSwitch = "--forget-startup";
    private const string ReportSwitch = "--report";
    private const string NamesSwitch = "--with-names";
    private const string InstanceName = @"Local\Bench.SingleInstance";
    private const string ShowEventName = @"Local\Bench.Show";

    [STAThread]
    public static int Main(string[] args)
    {
        // The elevated helper performs one registry change and never shows a window.
        if (args.Length > 0 && args[0] == StartupStore.HelperSwitch) return StartupStore.RunHelper(args);
        if (args.Length > 0 && args[0] == RepairHelper.Switch) return RepairHelper.Run(args);
        if (args.Length > 0 && args[0] == DriverHelper.Switch) return DriverHelper.Run(args);
        if (args.Length > 0 && args[0] == DumpHelper.Switch) return DumpHelper.Run(args);
        if (args.Length > 0 && args[0] == ReportSwitch) return SaveReport(args);
        if (args.Length > 0 && args[0] == UninstallSwitch)
        {
            AppSettings.ForgetStartup();
            return 0;
        }

        using var instance = new Mutex(false, InstanceName);
        if (!Acquire(instance, args.Contains(RestartSwitch) ? TimeSpan.FromSeconds(10) : TimeSpan.Zero))
        {
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out var running))
            {
                running.Set();
                running.Dispose();
            }

            return 0;
        }

        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        try
        {
            var app = new App(show, startHidden: args.Contains(AppSettings.HiddenSwitch));
            app.InitializeComponent();
            return app.Run();
        }
        finally
        {
            instance.ReleaseMutex();
        }
    }

    /// <summary><c>--report &lt;file.html|file.pdf|file.json&gt; [--with-names]</c>, for scripts and remote support. Runs beside an open window.</summary>
    private static int SaveReport(string[] args)
    {
        var file = args.Length is 2 || (args.Length is 3 && args[2] == NamesSwitch) ? args[1] : "";
        if (Path.GetExtension(file).ToLowerInvariant() is not (".html" or ".pdf" or ".json"))
        {
            Console.Error.WriteLine($"Bench.exe {ReportSwitch} <file.html|file.pdf|file.json> [{NamesSwitch}]");
            return 2;
        }

        try
        {
            using var services = AppServices.CreateDefault();
            Loc.Use(services.Settings.Language);
            Task.Run(() => ReportService.SaveAsync(services, Path.GetFullPath(file), hideIdentity: args.Length == 2)).GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static bool Acquire(Mutex mutex, TimeSpan wait)
    {
        try
        {
            return mutex.WaitOne(wait);
        }
        catch (AbandonedMutexException)
        {
            // The previous instance was killed. The lock is ours now.
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
