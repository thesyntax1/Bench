using System.ComponentModel;
using System.Diagnostics;

namespace Bench.Platform;

/// <summary>Starts this program again with administrator rights for one narrow task.</summary>
internal static class Elevation
{
    private const int UserCancelled = 1223;

    public static Process Start(params string[] arguments)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        try
        {
            return Process.Start(start) ?? throw new InvalidOperationException("The elevated helper did not start.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == UserCancelled)
        {
            throw new OperationCanceledException("Elevation was declined.", ex);
        }
    }
}
