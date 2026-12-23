using System.IO.Pipes;
using System.Text.Json;
using Bench.Core.Crashes;
using Microsoft.Win32;

namespace Bench.Platform;

/// <summary>Lets the elevated <see cref="DumpHelper"/> read the crash dumps, which Windows shows to administrators only.</summary>
public sealed class DumpSource : IDumpSource
{
    internal const string CrashControl = @"SYSTEM\CurrentControlSet\Control\CrashControl";

    public bool Records
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey(CrashControl);
            return key?.GetValue("CrashDumpEnabled") is not 0;
        }
    }

    public async Task<IReadOnlyList<CrashDump>> ReadAsync(CancellationToken cancel)
    {
        var name = DumpHelper.PipePrefix + Guid.NewGuid().ToString("N");
        await using var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var helper = await Task.Run(() => Elevation.Start(DumpHelper.Switch, name), cancel).ConfigureAwait(false);
        await Elevation.ConnectAsync(pipe, helper, cancel).ConfigureAwait(false);
        using var reader = new StreamReader(pipe);
        var text = await reader.ReadToEndAsync(cancel).ConfigureAwait(false);
        if (text.Length == 0) throw new InvalidOperationException("The helper ended before it was finished.");
        return JsonSerializer.Deserialize<List<CrashDump>>(text) ?? [];
    }
}
