using System.Windows;
using Bench.App.Services;
using Bench.Platform;

namespace Bench.App;

public static class Program
{
    public const string RestartSwitch = "--restart";
    public const string UninstallSwitch = "--forget-startup";
    private const string InstanceName = @"Local\Bench.SingleInstance";
    private const string ShowEventName = @"Local\Bench.Show";

    [STAThread]
    public static int Main(string[] args)
    {
        // The elevated helper performs one registry change and never shows a window.
        if (args.Length > 0 && args[0] == StartupStore.HelperSwitch) return StartupStore.RunHelper(args);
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
