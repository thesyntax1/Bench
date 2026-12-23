using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;

namespace Bench.Platform;

/// <summary>Starts this program again with administrator rights for one narrow task.</summary>
internal static class Elevation
{
    private const int UserCancelled = 1223;
    private static readonly TimeSpan ConnectLimit = TimeSpan.FromSeconds(30);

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

    /// <summary>Waits until the helper has opened the pipe it was given.</summary>
    public static async Task ConnectAsync(NamedPipeServerStream pipe, Process helper, CancellationToken cancel)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(ConnectLimit);
        var connected = pipe.WaitForConnectionAsync(limit.Token);
        // A helper that refuses its arguments ends without ever connecting.
        await Task.WhenAny(connected, helper.WaitForExitAsync(limit.Token)).ConfigureAwait(false);
        if (connected.IsCompletedSuccessfully) return;
        cancel.ThrowIfCancellationRequested();
        throw new InvalidOperationException(helper.HasExited ? $"The helper ended with code {helper.ExitCode}." : "The helper did not answer.");
    }
}
