using System.IO;
using System.Windows;
using System.Windows.Threading;
using Bench.App.Services;
using Bench.App.ViewModels;
using Bench.App.Views;
using Bench.Core.Localization;
using Microsoft.Win32;

namespace Bench.App;

public partial class App : Application
{
    private static readonly TimeSpan WatchInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan BusyInterval = TimeSpan.FromMinutes(1);
    private readonly EventWaitHandle _show;
    private readonly bool _startHidden;
    private AppServices? _services;
    private MainWindow? _window;
    private TrayIcon? _tray;
    private RegisteredWaitHandle? _showRegistration;

    public App(EventWaitHandle show, bool startHidden)
    {
        _show = show;
        _startHidden = startHidden;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Directory.CreateDirectory(AppServices.DefaultDataFolder);
        Log.Initialize(AppServices.DefaultDataFolder);
        DispatcherUnhandledException += OnUnhandled;
        try
        {
            Start(AppServices.CreateDefault());
        }
        catch (Exception ex)
        {
            // Without the local database there is nothing to show; say so instead of vanishing.
            Log.Error("Startup failed", ex);
            Loc.Use(null);
            MessageBox.Show(Loc.T("error.start", ex.Message), "Bench", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        _showRegistration?.Unregister(null!);
        _tray?.Dispose();
        _services?.Dispose();
        base.OnExit(e);
    }

    private void Start(AppServices services)
    {
        _services = services;
        Loc.Use(services.Settings.Language);
        ThemeService.Apply(services.Settings.Theme);
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        _showRegistration = ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => Dispatcher.BeginInvoke(ShowWindow), null, Timeout.Infinite, false);
        services.Repairs.Finished += (message, good) => OnJobFinished("nav.repair", message, good);
        services.Updates.Finished += (message, good) => OnJobFinished("nav.updates", message, good);
        services.Stress.Finished += (message, good) => OnJobFinished("stress.title", message, good);
        services.Monitor.Start();
        _ = Task.Run(() => PurgeExpired(services));
        _ = WatchAsync(services);

        if (_startHidden && services.Settings.KeepRunning) GoToTray();
        else ShowWindow();
    }

    private static void PurgeExpired(AppServices services)
    {
        try
        {
            services.Journal.MarkInterrupted();
            services.Cleanup.PurgeExpired(DateTimeOffset.Now);
        }
        catch (Exception ex)
        {
            Log.Error("Quarantine maintenance failed", ex);
        }
    }

    /// <summary>
    /// With the window open only changes are recorded; in the notification area new problems are announced. Once a
    /// week there is a summary in both cases.
    /// </summary>
    private async Task WatchAsync(AppServices services)
    {
        // Right after sign-in the PC is busy and its readings say little.
        var wait = TimeSpan.FromMinutes(_startHidden ? 5 : 2);
        while (true)
        {
            await Task.Delay(wait);
            // Readings under the load of a test or a repair would say nothing about the week.
            if (services.IsBusy || services.Freezes.Paused)
            {
                wait = BusyInterval;
                continue;
            }

            wait = WatchInterval;
            try
            {
                var review = await services.Reviews.CheckAsync();
                if (_tray is null)
                {
                    await Task.Run(services.Diagnostics.CheckForChanges);
                    continue;
                }

                await services.Diagnostics.RefreshAsync();
                var news = services.Alerts.Update(services.Diagnostics.Evaluate(), DateTimeOffset.Now);
                // The summary names the new problems too, and a second notification would push it aside.
                if (review is not null)
                    _tray?.Notify($"{Loc.T("review.title")}: {review.Headline}", string.Join(Environment.NewLine, review.Lines.Take(4).Select(l => l.Text)), review.HasNews);
                else if (news.Count > 0 && services.Settings.Notify)
                    _tray?.Notify(Loc.T("alert.title"), string.Join(Environment.NewLine, news.Take(3).Select(f => f.Title)), warning: true);
            }
            catch (Exception ex)
            {
                Log.Error("Background check failed", ex);
            }
        }
    }

    private void ShowWindow()
    {
        if (_services is null) return;
        _tray?.Dispose();
        _tray = null;
        _services.Monitor.IsActive = true;
        if (_window is null)
        {
            _window = new MainWindow { DataContext = new MainViewModel(_services, () => Dispatcher.BeginInvoke(RebuildWindow)) };
            _window.Closed += OnWindowClosed;
            _window.Show();
        }

        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        (_window?.DataContext as MainViewModel)?.Detach();
        _window = null;
        // Nobody wants a PC at full load after closing the program that causes it.
        _services?.Stress.Stop();
        // A repair or update that is under way still has to be recorded and reported.
        var busy = _services is { IsBusy: true };
        if (!busy && _services is not { Settings.KeepRunning: true })
        {
            Shutdown();
            return;
        }

        // Whatever the window has just shown is no news.
        _services!.Alerts.Update(_services.Diagnostics.Evaluate(), DateTimeOffset.Now);
        GoToTray();
        if (_services.Repairs.IsRunning || _services.Updates.IsRunning) _tray!.Notify(Loc.T(_services.Updates.IsRunning ? "nav.updates" : "nav.repair"), Loc.T("alert.repairing"), warning: false);
    }

    private async void OnJobFinished(string title, string? message, bool good)
    {
        if (message is not null && _window?.DataContext is MainViewModel model) model.Notify(message, good ? NoticeKind.Success : NoticeKind.Error);
        if (_tray is null) return;
        if (message is not null) _tray.Notify(Loc.T(title), message, warning: !good);
        if (_services!.Settings.KeepRunning) return;

        // The notification disappears together with the icon, so leave time to read and click it.
        if (message is not null) await Task.Delay(TimeSpan.FromMinutes(1));
        if (_window is null && !_services.IsBusy) Shutdown();
    }

    /// <summary>The window is released rather than hidden, so background use costs only the sampler.</summary>
    private void GoToTray()
    {
        _services!.Monitor.IsActive = false;
        _tray ??= new TrayIcon(ShowWindow, ReportFreeze, Shutdown);
    }

    /// <summary>From the notification area, so the answer comes as a notification too.</summary>
    private async void ReportFreeze()
    {
        try
        {
            var record = await _services!.Freezes.ReportAsync();
            _tray?.Notify(record?.Title ?? Loc.T("nav.freezes"), record is null ? Loc.T("freeze.toosoon") : record.Clues.Count > 0 ? record.Clues[0].Why : Loc.T("freeze.none.why"), warning: false);
        }
        catch (Exception ex)
        {
            Log.Error("Freeze report failed", ex);
        }
    }

    /// <summary>Texts are resolved when a view is created, so a new language needs a new window.</summary>
    private async void RebuildWindow()
    {
        if (_window is not { } old || _services is null) return;
        old.Closed -= OnWindowClosed;
        var model = new MainViewModel(_services, () => Dispatcher.BeginInvoke(RebuildWindow));
        model.Selected = model.Items[^1];
        // The bounds of a maximized window are those it had before.
        var place = old.WindowState == WindowState.Normal ? new Rect(old.Left, old.Top, old.Width, old.Height) : old.RestoreBounds;
        _window = new MainWindow { DataContext = model, WindowStartupLocation = WindowStartupLocation.Manual, Left = place.Left, Top = place.Top, Width = place.Width, Height = place.Height, WindowState = old.WindowState };
        _window.Closed += OnWindowClosed;
        _window.Show();
        (old.DataContext as MainViewModel)?.Detach();
        old.Close();
        // Findings and results were worded in the old language.
        await _services.Diagnostics.RefreshAsync();
    }

    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Accessibility or UserPreferenceCategory.Color)
            Dispatcher.BeginInvoke(() => ThemeService.Apply(_services!.Settings.Theme));
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception", e.Exception);
        if (_window?.DataContext is not MainViewModel model) return;
        model.Notify(Loc.T("error.action", e.Exception.Message), NoticeKind.Error);
        e.Handled = true;
    }
}
