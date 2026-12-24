using Bench.Core.Comparison;
using Bench.Core.Data;
using Microsoft.Win32;

namespace Bench.App.Services;

public sealed class AppSettings(SettingsStore store)
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "Bench";
    public const string HiddenSwitch = "--hidden";

    /// <summary>"system", "tr" or "en".</summary>
    public string Language
    {
        get => store.Get("language") ?? "system";
        set => store.Set("language", value);
    }

    /// <summary>"system", "light" or "dark".</summary>
    public string Theme
    {
        get => store.Get("theme") ?? "system";
        set => store.Set("theme", value);
    }

    /// <summary>Keep recording in the notification area after the window is closed. Off unless chosen.</summary>
    public bool KeepRunning
    {
        get => store.Get("keepRunning") == "1";
        set => store.Set("keepRunning", value ? "1" : "0");
    }

    /// <summary>Notify about new problems while only the notification-area icon is visible.</summary>
    public bool Notify
    {
        get => store.Get("notify") != "0";
        set => store.Set("notify", value ? "1" : "0");
    }

    /// <summary>Watch for freezes and keep the last minutes in detail.</summary>
    public bool WatchFreezes
    {
        get => store.Get("watchFreezes") != "0";
        set => store.Set("watchFreezes", value ? "1" : "0");
    }

    /// <summary>Take stock once a week and say what has changed.</summary>
    public bool WeeklyReview
    {
        get => store.Get("weekly") != "0";
        set => store.Set("weekly", value ? "1" : "0");
    }

    /// <summary>Head of the service report.</summary>
    public string Business
    {
        get => store.Get("business") ?? "";
        set => store.Set("business", value);
    }

    public string BusinessContact
    {
        get => store.Get("businessContact") ?? "";
        set => store.Set("businessContact", value);
    }

    /// <summary>Small PNG image.</summary>
    public byte[]? Logo
    {
        get => store.Get("logo") is { Length: > 0 } text ? Convert.FromBase64String(text) : null;
        set => store.Set("logo", value is null ? "" : Convert.ToBase64String(value));
    }

    public ServiceProfile Profile => new(Business, BusinessContact, PreparedBy, Logo);

    /// <summary>Printed on comparison reports, so a technician types it only once.</summary>
    public string PreparedBy
    {
        get => store.Get("preparedBy") ?? "";
        set => store.Set("preparedBy", value);
    }

    /// <summary>Stored in the user's Run key, so it appears in the product's own startup list like any other entry.</summary>
    public bool StartWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunValue) is string;
        }
        set
        {
            if (!value)
            {
                ForgetStartup();
                return;
            }

            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            key.SetValue(RunValue, $"\"{Environment.ProcessPath}\" {HiddenSwitch}");
        }
    }

    /// <summary>Also called by the uninstaller, so no dead startup entry is left behind.</summary>
    public static void ForgetStartup()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(RunValue, throwOnMissingValue: false);
    }
}
