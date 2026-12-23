using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Localization;
using Bench.Platform;

namespace Bench.App.ViewModels;

public sealed record Choice(string Id, string Label);

public sealed class SettingsViewModel : PageViewModel
{
    public SettingsViewModel(AppServices services, IShell shell) : base(services, shell)
    {
        Languages = [new("system", Loc.T("settings.language.system")), new("tr", "Türkçe"), new("en", "English")];
        Themes = [new("system", Loc.T("settings.theme.system")), new("light", Loc.T("settings.theme.light")), new("dark", Loc.T("settings.theme.dark"))];
        OpenData = new RelayCommand(() => AppServices.Open(services.DataFolder));
        RestartElevated = new RelayCommand(Elevate, () => !IsElevated);
    }

    public IReadOnlyList<Choice> Languages { get; }
    public IReadOnlyList<Choice> Themes { get; }
    public ICommand OpenData { get; }
    public ICommand RestartElevated { get; }
    public string VersionText => Loc.T("settings.version", AppServices.Version);
    public string DataFolder => Services.DataFolder;
    public bool IsElevated { get; } = SystemProbe.IsElevated;
    public string ElevationText => Loc.T(IsElevated ? "settings.admin.on" : "settings.admin.off");

    public string Language
    {
        get => Services.Settings.Language;
        set
        {
            if (value is null || value == Language) return;
            Services.Settings.Language = value;
            Loc.Use(value);
            Shell.Reload();
        }
    }

    public string Theme
    {
        get => Services.Settings.Theme;
        set
        {
            if (value is null || value == Theme) return;
            Services.Settings.Theme = value;
            ThemeService.Apply(value);
        }
    }

    public bool KeepRunning
    {
        get => Services.Settings.KeepRunning;
        set
        {
            Services.Settings.KeepRunning = value;
            Raise();
        }
    }

    public bool Notify
    {
        get => Services.Settings.Notify;
        set => Services.Settings.Notify = value;
    }

    public bool StartWithWindows
    {
        get => Services.Settings.StartWithWindows;
        set
        {
            try
            {
                Services.Settings.StartWithWindows = value;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
            {
                Fail(ex);
            }

            Raise();
        }
    }

    private void Elevate()
    {
        try
        {
            // The new instance waits for this one to release the single-instance lock.
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, Program.RestartSwitch) { UseShellExecute = true, Verb = "runas" })?.Dispose();
            Application.Current.Shutdown();
        }
        catch (Win32Exception)
        {
            // The UAC prompt was declined; nothing changed.
        }
    }
}
