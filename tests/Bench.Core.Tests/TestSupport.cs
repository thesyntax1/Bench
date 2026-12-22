using Bench.Core.Localization;

// The selected language is process-wide, so tests that read texts must not overlap.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Bench.Core.Tests;

/// <summary>A folder that disappears with the test.</summary>
public sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("bench-test-").FullName;

    public string File(string relative, int size = 10, DateTime? changed = null)
    {
        var path = System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, relative));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllBytes(path, new byte[size]);
        if (changed is { } time)
        {
            System.IO.File.SetCreationTimeUtc(path, time);
            System.IO.File.SetLastWriteTimeUtc(path, time);
        }

        return path;
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(Path, recursive: true);
    }
}

public static class Language
{
    public static void English() => Loc.Use("en");
}
