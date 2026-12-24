using System.ComponentModel;
using Bench.Core.Updates;
using Microsoft.Win32;
using static Bench.Platform.Devices;

namespace Bench.Platform;

/// <summary>Lists third-party drivers with the other versions Windows keeps, and switches between them through <see cref="DriverHelper"/>.</summary>
public sealed class DriverStore : IDriverStore
{
    public IReadOnlyList<InstalledDriver> Read()
    {
        var found = new List<(string Name, string Provider, string Device, string File, DriverVersion Current)>();
        foreach (var id in Ids() ?? [])
        {
            if (Find(id, plugged: true) is not { } device) continue;
            if (Text(device, DriverProvider) is not { } provider || IsMicrosoft(provider)) continue;
            if (Text(device, DriverDescription) is not { } name || Text(device, Devices.DriverVersion) is not { } version || Text(device, DriverInf) is not { } inf) continue;
            found.Add((name.StartsWith(provider, StringComparison.OrdinalIgnoreCase) ? name : $"{provider} {name}", provider, id, File(Text(device, Service)), new(inf, version, Day(Time(device, DriverDate)))));
        }

        // One package often serves many devices, each under its own name. They have to change together.
        return found.GroupBy(f => (f.Name, f.Current.Inf)).Select(g =>
        {
            var first = g.First();
            var others = DriverPackages.Compatible(first.Device).Where(d => IsSame(d.Provider, first.Provider) && !d.Version.Inf.Equals(first.Current.Inf, StringComparison.OrdinalIgnoreCase))
                .Select(d => d.Version).DistinctBy(v => v.Version).OrderByDescending(v => Version.TryParse(v.Version, out var number) ? number : new Version()).ToList();
            return new InstalledDriver(first.Name, first.Provider, g.Select(f => f.Device).ToList(), g.Select(f => f.File).FirstOrDefault(f => f.Length > 0) ?? "", first.Current, others);
        }).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<bool> SwitchAsync(IReadOnlyList<string> devices, string inf)
    {
        using var helper = await Task.Run(() => Elevation.Start([DriverHelper.Switch, inf, .. devices])).ConfigureAwait(false);
        await helper.WaitForExitAsync().ConfigureAwait(false);
        return helper.ExitCode switch
        {
            0 => false,
            DriverHelper.RestartNeeded => true,
            DriverHelper.NotFound => throw new InvalidOperationException(Bench.Core.Localization.Loc.T("error.driver.gone")),
            var code => throw new Win32Exception(code),
        };
    }

    internal static bool IsMicrosoft(string provider) => provider.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);

    internal static bool IsSame(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    internal static DateOnly? Day(DateTimeOffset? time) => time is { } t ? DateOnly.FromDateTime(t.UtcDateTime) : null;

    private static string File(string? service)
    {
        if (service is null) return "";
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + service);
        return Path.GetFileName((key?.GetValue("ImagePath") as string ?? "").Trim('"'));
    }
}
