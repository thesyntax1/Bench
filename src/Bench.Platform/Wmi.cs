using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;

namespace Bench.Platform;

internal static class Wmi
{
    private static readonly TimeSpan WmiTimeout = TimeSpan.FromSeconds(8);

    /// <summary>Null when WMI is damaged, the class is missing or access is denied. All of these occur on healthy-looking machines.</summary>
    public static List<Dictionary<string, object?>>? Query(string scope, string query)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(query),
                new System.Management.EnumerationOptions { Timeout = WmiTimeout, ReturnImmediately = true, Rewindable = false });
            using var results = searcher.Get();
            var rows = new List<Dictionary<string, object?>>();
            foreach (var item in results)
            {
                using (item)
                    rows.Add(item.Properties.Cast<PropertyData>().ToDictionary(p => p.Name, p => (object?)p.Value, StringComparer.OrdinalIgnoreCase));
            }

            return rows;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException or PlatformNotSupportedException or TypeInitializationException)
        {
            return null;
        }
    }

    public static string Text(Dictionary<string, object?> row, string name) =>
        row.TryGetValue(name, out var value) ? Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() ?? "" : "";

    public static double? Number(Dictionary<string, object?> row, string name) =>
        row.TryGetValue(name, out var value) && value is not null
            && double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number : null;
}
