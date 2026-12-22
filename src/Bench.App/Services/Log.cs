using System.IO;

namespace Bench.App.Services;

/// <summary>Small local error log. It is never sent anywhere.</summary>
public static class Log
{
    private const long MaxBytes = 512 * 1024;
    private static readonly Lock Gate = new();
    private static string? _file;

    public static void Initialize(string folder) => _file = Path.Combine(folder, "bench.log");

    public static void Error(string message, Exception exception)
    {
        if (_file is null) return;
        lock (Gate)
        {
            try
            {
                if (File.Exists(_file) && new FileInfo(_file).Length > MaxBytes) File.Move(_file, _file + ".old", overwrite: true);
                File.AppendAllText(_file, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Logging must never be the reason the app fails.
            }
        }
    }
}
