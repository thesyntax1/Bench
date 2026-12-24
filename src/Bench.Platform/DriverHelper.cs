using System.ComponentModel;
using System.Text.RegularExpressions;

namespace Bench.Platform;

/// <summary>
/// The elevated side of <see cref="DriverStore"/>: <c>--driver &lt;oemN.inf&gt; &lt;device&gt; ...</c>. It can only choose between
/// versions Windows already keeps and only from the publisher of the driver in use, so it can bring nothing new onto the PC.
/// </summary>
public static class DriverHelper
{
    public const string Switch = "--driver";
    internal const int NotFound = 1168, RestartNeeded = 3010;
    private const int Failed = 31, NotElevated = 5, WrongArguments = 87;

    public static int Run(string[] args)
    {
        if (args is not [Switch, var inf, _, ..] || !Regex.IsMatch(inf, @"^oem\d{1,5}\.inf\z", RegexOptions.IgnoreCase)) return WrongArguments;
        if (!SystemProbe.IsElevated) return NotElevated;
        bool restart = false, switched = false;
        try
        {
            foreach (var id in args[2..])
            {
                // A device that was unplugged in the meantime must not stop the others.
                if (Devices.Find(id, plugged: true) is not { } device) continue;
                if (Devices.Text(device, Devices.DriverProvider) is not { } provider || DriverStore.IsMicrosoft(provider)) return WrongArguments;
                if (DriverPackages.Install(id, inf, provider) is not { } needed) return NotFound;
                restart |= needed;
                switched = true;
            }
        }
        catch (Win32Exception ex)
        {
            return ex.NativeErrorCode != 0 ? ex.NativeErrorCode : Failed;
        }

        return !switched ? NotFound : restart ? RestartNeeded : 0;
    }
}
