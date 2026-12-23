using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bench.Core.Crashes;
using Microsoft.Win32;

namespace Bench.Platform;

/// <summary>
/// The elevated side of <see cref="DumpSource"/>: <c>--dumps &lt;pipe&gt;</c>. It reads the small dumps in the folder Windows
/// itself uses, returns stop codes and driver names, and writes nothing. No memory contents leave this process.
/// </summary>
public static class DumpHelper
{
    public const string Switch = "--dumps";
    internal const string PipePrefix = "Bench.Dumps.";
    private const int MaxDumps = 30;
    private const long MaxSize = 64L << 20;

    public static int Run(string[] args)
    {
        if (args is not [Switch, var pipeName] || !Regex.IsMatch(pipeName, @"^Bench\.Dumps\.[0-9a-f]{32}\z")) return 2;
        if (!SystemProbe.IsElevated) return 5;
        // The caller has fewer rights than this process, so it may identify it but not act in its name.
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.None, TokenImpersonationLevel.Identification);
        try
        {
            pipe.Connect(10_000);
            pipe.Write(JsonSerializer.SerializeToUtf8Bytes(ReadAll(Folder())));
            pipe.Flush();
            return 0;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return 1;
        }
    }

    private static string Folder()
    {
        using var key = Registry.LocalMachine.OpenSubKey(DumpSource.CrashControl);
        return key?.GetValue("MinidumpDir") as string is { Length: > 0 } folder && Path.IsPathFullyQualified(folder)
            ? folder
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Minidump");
    }

    public static IReadOnlyList<CrashDump> ReadAll(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        var drivers = new DriverFiles();
        var dumps = new List<CrashDump>();
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.dmp").Where(f => f.Length <= MaxSize).OrderByDescending(f => f.LastWriteTimeUtc).Take(MaxDumps))
        {
            try
            {
                if (MinidumpReader.Read(File.ReadAllBytes(file.FullName)) is { } dump)
                    dumps.Add(CrashAnalyzer.Analyze(dump, file.Name, file.LastWriteTime, drivers.Find));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // One file in use must not hide the others.
            }
        }

        return dumps;
    }

    /// <summary>Every file of Windows is a second name (hard link) of the original in the component store.</summary>
    public static unsafe bool BelongsToWindows(string path)
    {
        const int capacity = 1024;
        const nint invalid = -1;
        var store = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "WinSxS")[2..] + "\\";
        var name = stackalloc char[capacity];
        var length = (uint)capacity;
        var find = Native.FindFirstFileName(path, 0, ref length, name);
        if (find == invalid) return false;
        try
        {
            do
            {
                if (new string(name).StartsWith(store, StringComparison.OrdinalIgnoreCase)) return true;
                length = capacity;
            }
            while (Native.FindNextFileName(find, ref length, name));
            return false;
        }
        finally
        {
            Native.FindClose(find);
        }
    }

    /// <summary>Finds the file of a driver by the bare name a dump contains.</summary>
    private sealed class DriverFiles
    {
        private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        private readonly Dictionary<string, DriverFile?> _known = new(StringComparer.OrdinalIgnoreCase);
        private readonly Lazy<Dictionary<string, string>> _services = new(ReadServices);

        public DriverFile? Find(string name)
        {
            if (_known.TryGetValue(name, out var known)) return known;
            // The name comes from a file, so it must not lead anywhere else.
            var path = Path.GetFileName(name) == name ? Candidates(name).FirstOrDefault(File.Exists) : null;
            return _known[name] = path is null ? null : Describe(path);
        }

        private IEnumerable<string> Candidates(string name)
        {
            if (_services.Value.TryGetValue(name, out var registered)) yield return registered;
            yield return Path.Combine(Environment.SystemDirectory, "drivers", name);
            yield return Path.Combine(Environment.SystemDirectory, name);
            var store = Path.Combine(Environment.SystemDirectory, "DriverStore", "FileRepository");
            if (!Directory.Exists(store)) yield break;
            foreach (var package in Directory.EnumerateDirectories(store)) yield return Path.Combine(package, name);
        }

        private static Dictionary<string, string> ReadServices()
        {
            const int kernelDriver = 1, fileSystemDriver = 2;
            var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            foreach (var id in services?.GetSubKeyNames() ?? [])
            {
                using var service = services!.OpenSubKey(id);
                if (service?.GetValue("Type") is not (kernelDriver or fileSystemDriver) || service.GetValue("ImagePath") is not string image) continue;
                var path = image.Trim('"');
                if (path.StartsWith(@"\??\", StringComparison.Ordinal)) path = path[4..];
                else if (path.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) path = Path.Combine(Windows, path[12..]);
                else if (!Path.IsPathFullyQualified(path)) path = Path.Combine(Windows, path.TrimStart('\\'));
                paths.TryAdd(Path.GetFileName(path), path);
            }

            return paths;
        }

        private static DriverFile? Describe(string path)
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                var company = info.CompanyName?.Trim() ?? "";
                // A few files of Windows itself name no company.
                if (company.Length == 0 && BelongsToWindows(path)) company = "Microsoft";
                return new DriverFile(company, info.FileDescription?.Trim() ?? "",
                    info.FileMajorPart + info.FileMinorPart + info.FileBuildPart + info.FilePrivatePart == 0 ? "" : $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}", ReadStamp(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>The link time in the PE header. Windows notes it for every loaded driver, so equal stamps mean the same build.</summary>
        private static uint ReadStamp(string path)
        {
            using var reader = new BinaryReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            reader.BaseStream.Position = 0x3C;
            reader.BaseStream.Position = reader.ReadUInt32() + 8;
            return reader.ReadUInt32();
        }
    }
}
