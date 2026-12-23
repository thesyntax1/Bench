using System.Globalization;
using System.Security;
using Bench.Core.Changes;
using Bench.Core.Startup;
using Microsoft.Win32;

namespace Bench.Platform;

/// <summary>Lists installed programs, third-party drivers, the Windows build and startup entries. Reads only.</summary>
public sealed unsafe class InventoryProbe(IStartupStore startup) : IInventoryProbe
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    // Unplugged devices count too: a USB stick coming and going is not a driver change.
    private const uint AllDevices = 0, IncludingUnplugged = 1;
    private const uint StringProperty = 0x12, FileTimeProperty = 0x10;

    private static readonly Guid DriverProperties = new("a8b865dd-2e3d-4094-ad97-e593a70c75d6");
    private static readonly Native.DevicePropertyKey DriverVersion = new(DriverProperties, 3);
    private static readonly Native.DevicePropertyKey DriverDescription = new(DriverProperties, 4);
    private static readonly Native.DevicePropertyKey DriverProvider = new(DriverProperties, 9);
    private static readonly Native.DevicePropertyKey InstallDate = new(new Guid("83da6326-97a6-4088-9453-a1923f573b29"), 100);

    public IReadOnlyList<InventoryItem>? Read(InventoryKind kind)
    {
        try
        {
            return kind switch
            {
                InventoryKind.Program => Programs(),
                InventoryKind.Driver => Drivers(),
                InventoryKind.Windows => Windows(),
                InventoryKind.Startup => startup.Read().Select(e => new InventoryItem(kind, e.Id, e.DisplayName, "")).ToList(),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            // A partly read list would report the rest as removed.
            return null;
        }
    }

    private static List<InventoryItem> Programs()
    {
        var items = new List<InventoryItem>();
        ReadPrograms(RegistryHive.LocalMachine, RegistryView.Registry64, items);
        ReadPrograms(RegistryHive.LocalMachine, RegistryView.Registry32, items);
        ReadPrograms(RegistryHive.CurrentUser, RegistryView.Default, items);
        return items;
    }

    private static void ReadPrograms(RegistryHive hive, RegistryView view, List<InventoryItem> items)
    {
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var list = root.OpenSubKey(UninstallPath);
        if (list is null) return; // nothing installed at this level; a denied read throws instead
        foreach (var id in list.GetSubKeyNames())
        {
            using var key = list.OpenSubKey(id);
            // The same rules Windows uses to decide what "Installed apps" shows.
            if (key?.GetValue("DisplayName") is not string name || string.IsNullOrWhiteSpace(name)) continue;
            if (key.GetValue("SystemComponent") is 1 || key.GetValue("ParentKeyName") is not null || key.GetValue("ReleaseType") is not null) continue;
            items.Add(new InventoryItem(InventoryKind.Program, id, name.Trim(), (key.GetValue("DisplayVersion") as string)?.Trim() ?? "",
                DateOnly.TryParseExact(key.GetValue("InstallDate") as string, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? TimeWindow.Day(day) : null,
                Folder(key.GetValue("InstallLocation") as string, key.GetValue("DisplayIcon") as string)));
        }
    }

    /// <summary>Many programs leave the install folder empty but point their icon at the main executable.</summary>
    private static string? Folder(string? location, string? icon)
    {
        location = location?.Trim(' ', '"');
        if (string.IsNullOrEmpty(location) && icon is not null)
        {
            var comma = icon.LastIndexOf(',');
            var file = (comma > 0 ? icon[..comma] : icon).Trim(' ', '"');
            if (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) location = Path.GetDirectoryName(file);
        }

        if (string.IsNullOrEmpty(location) || !Path.IsPathFullyQualified(location)) return null;
        // Icons cached by Windows Installer say nothing about where the program lives.
        return location.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase) ? null : location;
    }

    private static List<InventoryItem>? Windows()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        if (key?.GetValue("CurrentBuildNumber") is not string build) return null;
        var version = key.GetValue("UBR") is int revision ? $"{build}.{revision}" : build;
        if (key.GetValue("DisplayVersion") is string { Length: > 0 } release) version = $"{release} ({version})";
        // Set by feature upgrades only; monthly updates are noticed through the revision.
        var installed = key.GetValue("InstallDate") is int seconds and > 0 ? TimeWindow.Exact(DateTimeOffset.FromUnixTimeSeconds(seconds)) : null;
        return [new InventoryItem(InventoryKind.Windows, "windows", "Windows", version, installed)];
    }

    private static List<InventoryItem>? Drivers()
    {
        if (Native.CM_Get_Device_ID_List_Size(out var length, null, AllDevices) != 0 || length < 2) return null;
        var buffer = new char[length];
        fixed (char* start = buffer)
            if (Native.CM_Get_Device_ID_List(null, start, length, AllDevices) != 0) return null;

        var found = new List<(string Name, string Version, DateTimeOffset? Installed)>();
        foreach (var id in new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (Native.CM_Locate_DevNode(out var device, id, IncludingUnplugged) != 0) continue;
            // Microsoft's own drivers arrive with Windows and are covered by the Windows build.
            if (Text(device, DriverProvider) is not { } provider || provider.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)) continue;
            if (Text(device, DriverDescription) is not { } name || Text(device, DriverVersion) is not { } version) continue;
            found.Add((name.StartsWith(provider, StringComparison.OrdinalIgnoreCase) ? name : $"{provider} {name}", version, Time(device, InstallDate)));
        }

        // One driver often serves several devices. The earliest date is when this version arrived;
        // later ones only mean that another device was plugged in.
        return found.GroupBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var newest = g.GroupBy(d => d.Version).MaxBy(v => Version.TryParse(v.Key, out var number) ? number : new Version(0, 0))!;
            return new InventoryItem(InventoryKind.Driver, g.Key, g.First().Name, newest.Key, newest.Min(d => d.Installed) is { } time ? TimeWindow.Exact(time) : null);
        }).ToList();
    }

    private static string? Text(uint device, Native.DevicePropertyKey property)
    {
        var buffer = stackalloc char[512];
        uint size = 1024;
        if (Native.CM_Get_DevNode_Property(device, property, out var type, (byte*)buffer, ref size, 0) != 0 || type != StringProperty || size < 4) return null;
        var text = new string(buffer, 0, (int)size / sizeof(char)).TrimEnd('\0').Trim();
        return text.Length > 0 ? text : null;
    }

    private static DateTimeOffset? Time(uint device, Native.DevicePropertyKey property)
    {
        long time = 0;
        uint size = sizeof(long);
        return Native.CM_Get_DevNode_Property(device, property, out var type, (byte*)&time, ref size, 0) == 0 && type == FileTimeProperty && time > 0
            ? DateTimeOffset.FromFileTime(time)
            : null;
    }
}
