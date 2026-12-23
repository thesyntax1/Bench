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
        services.Monitor.Start();
        _ = Task.Run(() => PurgeExpired(services));
        _ = Task.Run(() => WatchChangesAsync(services));

        if (_startHidden && services.Settings.KeepRunning) GoToTray();
        else ShowWindow();
    }

    private static void PurgeExpired(AppServices services)
    {
        try
        {
            services.Cleanup.PurgeExpired(DateTimeOffset.Now);
        }
        catch (Exception ex)
        {
            Log.Error("Quarantine maintenance failed", ex);
        }
    }

    private static async Task WatchChangesAsync(AppServices services)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        while (await timer.WaitForNextTickAsync().ConfigureAwait(false)) services.Diagnostics.CheckForChanges();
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
        if (_services is { Settings.KeepRunning: true }) GoToTray();
        else Shutdown();
    }

    /// <summary>The window is released rather than hidden, so background use costs only the sampler.</summary>
    private void GoToTray()
    {
        _services!.Monitor.IsActive = false;
        _tray ??= new TrayIcon(ShowWindow, Shutdown);
    }

    /// <summary>Texts are resolved when a view is created, so a new language needs a new window.</summary>
    private void RebuildWindow()
    {
        if (_window is not { } old || _services is null) return;
        old.Closed -= OnWindowClosed;
        var model = new MainViewModel(_services, () => Dispatcher.BeginInvoke(RebuildWindow));
        model.Selected = model.Items[^1];
        _window = new MainWindow { DataContext = model, WindowStartupLocation = WindowStartupLocation.Manual, Left = old.Left, Top = old.Top, Width = old.Width, Height = old.Height };
        _window.Closed += OnWindowClosed;
        _window.Show();
        (old.DataContext as MainViewModel)?.Detach();
        old.Close();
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
