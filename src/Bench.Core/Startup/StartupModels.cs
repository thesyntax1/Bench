namespace Bench.Core.Startup;

public enum StartupSource { UserRegistry, MachineRegistry, MachineRegistry32, UserFolder, CommonFolder }

public sealed record StartupEntry(
    StartupSource Source,
    string ValueName,
    string Command,
    string? ExecutablePath,
    string? Publisher,
    string? Description,
    bool IsEnabled,
    bool TargetExists)
{
    /// <summary>Stable across restarts; also the only identifier the elevated helper accepts.</summary>
    public string Id => $"{Source}|{ValueName}";

    public string DisplayName => string.IsNullOrWhiteSpace(Description)
        ? Path.GetFileNameWithoutExtension(ValueName) is { Length: > 0 } name ? name : ValueName
        : Description;

    /// <summary>Entries that apply to every account can only be changed with administrator rights.</summary>
    public bool RequiresAdmin => Source is StartupSource.MachineRegistry or StartupSource.MachineRegistry32 or StartupSource.CommonFolder;
}

public interface IStartupStore
{
    IReadOnlyList<StartupEntry> Read();

    /// <summary>
    /// Uses the same per-entry switch as Task Manager. The entry itself is never deleted or rewritten.
    /// Elevates through UAC when the entry belongs to all users.
    /// </summary>
    void SetEnabled(string entryId, bool enabled);
}

public static class StartupId
{
    public static bool TryParse(string id, out StartupSource source, out string valueName)
    {
        source = default;
        valueName = "";
        var split = id.IndexOf('|');
        if (split <= 0 || split == id.Length - 1) return false;
        // Enum.TryParse would also accept numbers; only names are valid here.
        if (!Enum.TryParse(id[..split], out source) || !Enum.IsDefined(source) || source.ToString() != id[..split]) return false;
        valueName = id[(split + 1)..];
        return true;
    }
}

/// <summary>The binary value Windows stores under Explorer\StartupApproved.</summary>
public static class StartupApproval
{
    // Byte 0: even = enabled, odd = disabled. Bytes 4..11: FILETIME of the moment it was disabled.
    public static bool IsEnabled(byte[]? value) => value is not { Length: > 0 } || (value[0] & 1) == 0;

    public static byte[] Create(bool enabled, DateTimeOffset now)
    {
        var data = new byte[12];
        data[0] = enabled ? (byte)2 : (byte)3;
        if (!enabled) BitConverter.TryWriteBytes(data.AsSpan(4), now.ToFileTime());
        return data;
    }
}

public static class CommandLine
{
    /// <summary>Finds the executable in a Run-key command, including unquoted paths that contain spaces.</summary>
    public static string? ExtractExecutable(string command, Func<string, bool> fileExists)
    {
        var text = Environment.ExpandEnvironmentVariables(command).Trim();
        if (text.Length == 0) return null;
        if (text[0] == '"')
        {
            var end = text.IndexOf('"', 1);
            return end > 1 ? text[1..end] : null;
        }

        // Windows resolves an unquoted path by trying each space as the end of the program name.
        for (var i = text.IndexOf(' '); i > 0; i = text.IndexOf(' ', i + 1))
        {
            var candidate = text[..i];
            if (fileExists(candidate)) return candidate;
            if (fileExists(candidate + ".exe")) return candidate + ".exe";
        }

        if (fileExists(text)) return text;
        var exe = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0) return text[..(exe + 4)];
        var space = text.IndexOf(' ');
        return space > 0 ? text[..space] : text;
    }
}
