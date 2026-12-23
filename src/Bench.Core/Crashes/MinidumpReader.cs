using System.Buffers.Binary;
using System.Text;

namespace Bench.Core.Crashes;

public sealed record DumpModule(string Name, ulong Start, uint Size, uint Stamp)
{
    public bool Contains(ulong address) => address >= Start && address - Start < Size;
}

/// <summary>What a small memory dump says about the moment Windows stopped.</summary>
public sealed record Minidump(
    uint Code,
    IReadOnlyList<ulong> Parameters,
    DateTimeOffset? Time,
    ulong ExceptionAddress,
    IReadOnlyList<DumpModule> Modules,
    IReadOnlyList<ulong> Stack);

/// <summary>
/// Reads the small dumps of 64-bit Windows (C:\Windows\Minidump). Only the fields below are used; every offset in the
/// file is checked before it is followed, because a dump can be cut short by the very crash it describes.
/// </summary>
public static class MinidumpReader
{
    private const int HeaderSize = 0x2000;
    private const int SmallDump = 4;
    private const int ModuleEntrySize = 0x90, MaxModules = 4096, MaxNameLength = 260, MaxStack = 1 << 20;

    /// <summary>Null when the file is not a small kernel dump or is too damaged to say anything.</summary>
    public static Minidump? Read(ReadOnlySpan<byte> file)
    {
        if (file.Length < HeaderSize + 0x50 || !file[..8].SequenceEqual("PAGEDU64"u8)) return null;
        if (U32(file, 0xF98) != SmallDump) return null;

        var modules = ReadModules(file, U32(file, HeaderSize + 0x30), U32(file, HeaderSize + 0x34));
        if (modules.Count == 0) return null;
        return new Minidump(U32(file, 0x38), [U64(file, 0x40), U64(file, 0x48), U64(file, 0x50), U64(file, 0x58)], ReadTime(U64(file, 0xFA8)),
            U64(file, 0xF10), modules, ReadStack(file, U32(file, HeaderSize + 0x28), U32(file, HeaderSize + 0x2C)));
    }

    private static List<DumpModule> ReadModules(ReadOnlySpan<byte> file, uint offset, uint count)
    {
        var modules = new List<DumpModule>();
        for (var i = 0L; i < Math.Min(count, MaxModules); i++)
        {
            var entry = offset + i * ModuleEntrySize;
            if (entry + ModuleEntrySize > file.Length) break;
            var e = file.Slice((int)entry, ModuleEntrySize);
            var name = ReadName(file, U32(e, 0));
            if (name.Length > 0) modules.Add(new DumpModule(name, U64(e, 0x38), U32(e, 0x48), U32(e, 0x88)));
        }

        return modules;
    }

    private static string ReadName(ReadOnlySpan<byte> file, uint offset)
    {
        if (offset + 4L > file.Length) return "";
        var length = U32(file, (int)offset);
        if (length is 0 or > MaxNameLength || offset + 4L + length * 2 > file.Length) return "";
        return Encoding.Unicode.GetString(file.Slice((int)offset + 4, (int)length * 2)).TrimEnd('\0');
    }

    /// <summary>The raw stack, starting where the processor stood. Return addresses lie between other values.</summary>
    private static List<ulong> ReadStack(ReadOnlySpan<byte> file, uint offset, uint size)
    {
        var end = Math.Min(offset + (long)Math.Min(size, MaxStack), file.Length);
        var words = new List<ulong>();
        for (long at = offset; at + 8 <= end; at += 8) words.Add(U64(file, (int)at));
        return words;
    }

    private static DateTimeOffset? ReadTime(ulong fileTime)
    {
        // Fields that were not written hold the text "PAGE" instead.
        if (fileTime > (ulong)DateTime.MaxValue.ToFileTimeUtc()) return null;
        var time = DateTimeOffset.FromFileTime((long)fileTime);
        return time.Year is >= 2010 and < 2100 ? time : null;
    }

    private static uint U32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);

    private static ulong U64(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt64LittleEndian(data[at..]);
}
