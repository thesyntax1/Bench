using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace Bench.App.Services;

public static class ThemeService
{
    private const int UseImmersiveDarkMode = 20;

    public static bool IsDark { get; private set; }

    public static void Apply(string preference)
    {
        IsDark = preference switch { "dark" => true, "light" => false, _ => SystemPrefersDark() };
        var name = SystemParameters.HighContrast ? "HighContrast" : IsDark ? "Dark" : "Light";
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        // The palette is always the first dictionary; styles refer to it dynamically.
        dictionaries[0] = new ResourceDictionary { Source = new Uri($"/Bench;component/Themes/{name}.xaml", UriKind.Relative) };
        foreach (Window window in Application.Current.Windows) ApplyTitleBar(window);
    }

    public static void ApplyTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0) return;
        var dark = IsDark ? 1 : 0;
        // Unsupported on early Windows 10 builds, where it fails without effect.
        _ = DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref dark, sizeof(int));
    }

    private static bool SystemPrefersDark()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is 0;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
