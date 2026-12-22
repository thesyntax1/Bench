using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Bench.Core.Startup;
using Microsoft.Win32;

namespace Bench.Platform;

public sealed class StartupStore : IStartupStore
{
    /// <summary>Command-line switch of the elevated helper: <c>--set-startup &lt;entry id&gt; &lt;on|off&gt;</c>.</summary>
    public const string HelperSwitch = "--set-startup";

    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunPath32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    private const int UserCancelledElevation = 1223;

    public IReadOnlyList<StartupEntry> Read()
    {
        var entries = new List<StartupEntry>();
        ReadRunKey(entries, StartupSource.UserRegistry, Registry.CurrentUser, RunPath);
        ReadRunKey(entries, StartupSource.MachineRegistry, Registry.LocalMachine, RunPath);
        ReadRunKey(entries, StartupSource.MachineRegistry32, Registry.LocalMachine, RunPath32);
        ReadFolder(entries, StartupSource.UserFolder, Environment.SpecialFolder.Startup);
        ReadFolder(entries, StartupSource.CommonFolder, Environment.SpecialFolder.CommonStartup);
        return entries;
    }

    public void SetEnabled(string entryId, bool enabled)
    {
        var entry = Read().FirstOrDefault(e => e.Id == entryId)
            ?? throw new InvalidOperationException("The startup entry no longer exists.");
        if (entry.RequiresAdmin && !SystemProbe.IsElevated)
        {
            SetElevated(entryId, enabled);
            return;
        }

        var (hive, key) = Approval(entry.Source);
        using var approved = hive.CreateSubKey(ApprovedPath + key, writable: true);
        approved.SetValue(entry.ValueName, StartupApproval.Create(enabled, DateTimeOffset.Now), RegistryValueKind.Binary);
    }

    /// <summary>
    /// Entry point of the elevated helper. It accepts only the id of an entry that exists right now,
    /// so it cannot be used to write anything else to the registry.
    /// </summary>
    public static int RunHelper(string[] args)
    {
        if (args is not [HelperSwitch, var id, "on" or "off"] || !StartupId.TryParse(id, out _, out _)) return 2;
        // Without this check a failed elevation would start another helper, and so on.
        if (!SystemProbe.IsElevated) return 5;
        try
        {
            new StartupStore().SetEnabled(id, args[2] == "on");
            return 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or IOException)
        {
            return 1;
        }
    }

    private static void SetElevated(string entryId, bool enabled)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        start.ArgumentList.Add(HelperSwitch);
        start.ArgumentList.Add(entryId);
        start.ArgumentList.Add(enabled ? "on" : "off");
        try
        {
            using var helper = Process.Start(start) ?? throw new InvalidOperationException("The elevated helper did not start.");
            helper.WaitForExit();
            if (helper.ExitCode != 0) throw new InvalidOperationException($"The elevated helper failed with code {helper.ExitCode}.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == UserCancelledElevation)
        {
            throw new OperationCanceledException("Elevation was declined.", ex);
        }
    }

    private static void ReadRunKey(List<StartupEntry> entries, StartupSource source, RegistryKey hive, string path)
    {
        using var run = hive.OpenSubKey(path);
        if (run is null) return;
        using var approved = OpenApproval(source);
        foreach (var name in run.GetValueNames())
        {
            if (name.Length == 0 || run.GetValue(name) is not string command || command.Length == 0) continue;
            entries.Add(Describe(source, name, command, CommandLine.ExtractExecutable(command, File.Exists), approved));
        }
    }

    private static void ReadFolder(List<StartupEntry> entries, StartupSource source, Environment.SpecialFolder folder)
    {
        var path = Environment.GetFolderPath(folder);
        if (path.Length == 0 || !Directory.Exists(path)) return;
        using var approved = OpenApproval(source);
        foreach (var file in Directory.EnumerateFiles(path))
        {
            var name = Path.GetFileName(file);
            if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            var target = Path.GetExtension(file).Equals(".lnk", StringComparison.OrdinalIgnoreCase) ? ResolveShortcut(file) : file;
            entries.Add(Describe(source, name, target ?? file, target, approved));
        }
    }

    private static StartupEntry Describe(StartupSource source, string name, string command, string? executable, RegistryKey? approved)
    {
        // Bare names such as "SecurityHealthSystray.exe" are resolved through the system folder and PATH.
        var resolved = executable is null || Path.IsPathRooted(executable) ? executable : FindOnPath(executable) ?? executable;
        var exists = resolved is not null && File.Exists(resolved);
        string? publisher = null, description = null;
        if (exists)
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(resolved!);
                publisher = string.IsNullOrWhiteSpace(info.CompanyName) ? null : info.CompanyName.Trim();
                description = string.IsNullOrWhiteSpace(info.FileDescription) ? null : info.FileDescription.Trim();
            }
            catch (IOException)
            {
                // Version data is cosmetic; the entry is still listed.
            }
        }

        // Update.exe, rundll32 and similar hosts describe themselves rather than the program they start.
        if (resolved is not null && Path.GetFileName(resolved).ToLowerInvariant() is "update.exe" or "rundll32.exe" or "cmd.exe" or "powershell.exe" or "wscript.exe")
            description = Path.GetFileNameWithoutExtension(name);

        return new StartupEntry(source, name, command, resolved, publisher, description,
            StartupApproval.IsEnabled(approved?.GetValue(name) as byte[]), exists);
    }

    private static string? FindOnPath(string file)
    {
        var folders = new[] { Environment.SystemDirectory, Environment.GetFolderPath(Environment.SpecialFolder.Windows) }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return folders.Select(f => Path.Combine(f, file)).FirstOrDefault(File.Exists);
    }

    private static (RegistryKey Hive, string Key) Approval(StartupSource source) => source switch
    {
        StartupSource.UserRegistry => (Registry.CurrentUser, "Run"),
        StartupSource.MachineRegistry => (Registry.LocalMachine, "Run"),
        StartupSource.MachineRegistry32 => (Registry.LocalMachine, "Run32"),
        StartupSource.UserFolder => (Registry.CurrentUser, "StartupFolder"),
        StartupSource.CommonFolder => (Registry.LocalMachine, "StartupFolder"),
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };

    private static RegistryKey? OpenApproval(StartupSource source)
    {
        var (hive, key) = Approval(source);
        return hive.OpenSubKey(ApprovedPath + key);
    }

    private static string? ResolveShortcut(string file)
    {
        if (Type.GetTypeFromProgID("WScript.Shell") is not { } type) return null;
        object? shell = null, link = null;
        try
        {
            shell = Activator.CreateInstance(type);
            link = type.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, [file]);
            return link?.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, link, null) is string { Length: > 0 } target ? target : null;
        }
        catch (Exception ex) when (ex is COMException or System.Reflection.TargetInvocationException)
        {
            return null;
        }
        finally
        {
            if (link is not null) Marshal.FinalReleaseComObject(link);
            if (shell is not null) Marshal.FinalReleaseComObject(shell);
        }
    }
}
