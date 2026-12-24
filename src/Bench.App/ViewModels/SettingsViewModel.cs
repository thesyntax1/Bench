using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Localization;
using Bench.Platform;
using Microsoft.Win32;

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
        ChooseLogo = new RelayCommand(PickLogo);
        RemoveLogo = new RelayCommand(() => SetLogo(null));
        Logo = LogoImage.Show(services.Settings.Logo);
    }

    public IReadOnlyList<Choice> Languages { get; }
    public IReadOnlyList<Choice> Themes { get; }
    public ICommand OpenData { get; }
    public ICommand RestartElevated { get; }
    public ICommand ChooseLogo { get; }
    public ICommand RemoveLogo { get; }
    public ImageSource? Logo { get; private set => Set(ref field, value); }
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

    public bool WeeklyReview
    {
        get => Services.Settings.WeeklyReview;
        set => Services.Settings.WeeklyReview = value;
    }

    public string Business
    {
        get => Services.Settings.Business;
        set => Services.Settings.Business = value ?? "";
    }

    public string BusinessContact
    {
        get => Services.Settings.BusinessContact;
        set => Services.Settings.BusinessContact = value ?? "";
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

    private void PickLogo()
    {
        var dialog = new OpenFileDialog { Filter = "PNG, JPG, BMP, GIF|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
        if (dialog.ShowDialog() != true) return;
        if (LogoImage.Read(dialog.FileName) is { } png) SetLogo(png);
        else Shell.Notify(Loc.T("settings.business.logo.bad"), NoticeKind.Error);
    }

    private void SetLogo(byte[]? png)
    {
        Services.Settings.Logo = png;
        Logo = LogoImage.Show(png);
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
