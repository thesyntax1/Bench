using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Enumeration;

namespace Bench.Core.Storage;

/// <summary>
/// Read-only folder size scan. Links and junctions are not followed, so nothing is counted twice,
/// and cloud placeholders count as zero because they do not occupy local space.
/// </summary>
public static class StorageScanner
{
    public const long ListedFileThreshold = 1L << 20;
    private const int LargestFileLimit = 100;

    // Files that exist in the cloud only. Reading them would trigger a download, so only metadata is used.
    private const FileAttributes CloudOnly = FileAttributes.Offline | (FileAttributes)0x00040000 | (FileAttributes)0x00400000;

    private static readonly EnumerationOptions Options = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
        BufferSize = 64 * 1024,
    };

    private readonly record struct Entry(string Name, long Length, bool IsDirectory, FileAttributes Attributes);

    public static async Task<StorageScan> ScanAsync(string root, IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var rootNode = new StorageNode(Path.GetFullPath(root), null, false);
        var state = new State();
        state.Pending.Enqueue((rootNode, rootNode.Name));
        state.Outstanding = 1;

        // More readers than this only adds contention; enumeration is bound by the file system, not the CPU.
        var workers = Enumerable.Range(0, Math.Clamp(Environment.ProcessorCount / 2, 1, 6))
            .Select(_ => Task.Run(() => Work(state, cancellationToken), CancellationToken.None)).ToArray();

        var all = Task.WhenAll(workers);
        while (await Task.WhenAny(all, Task.Delay(150, CancellationToken.None)).ConfigureAwait(false) != all)
            progress?.Report(new ScanProgress(Interlocked.Read(ref state.Files), Interlocked.Read(ref state.Bytes)));

        var locals = await all.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        Aggregate(rootNode);

        var largest = locals.SelectMany(l => l.Largest.UnorderedItems)
            .OrderByDescending(i => i.Priority).Take(LargestFileLimit)
            .Select(i => new LargeFile(i.Element, i.Priority)).ToList();
        var categories = Enum.GetValues<FileCategory>().ToDictionary(c => c, c => locals.Sum(l => l.Categories[(int)c]));
        return new StorageScan(rootNode, largest, categories, state.Inaccessible, state.CloudBytes, watch.Elapsed);
    }

    private static LocalResult Work(State state, CancellationToken ct)
    {
        var local = new LocalResult();
        var spin = new SpinWait();
        while (Volatile.Read(ref state.Outstanding) > 0 && !ct.IsCancellationRequested)
        {
            if (!state.Pending.TryDequeue(out var item))
            {
                spin.SpinOnce();
                continue;
            }

            spin.Reset();
            try
            {
                ReadFolder(item.Node, item.Path, state, local, ct);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                // Expected for protected system folders. The count is shown so totals are not mistaken for complete.
                Interlocked.Increment(ref state.Inaccessible);
            }
            finally
            {
                Interlocked.Decrement(ref state.Outstanding);
            }
        }

        return local;
    }

    private static void ReadFolder(StorageNode node, string path, State state, LocalResult local, CancellationToken ct)
    {
        var entries = new FileSystemEnumerable<Entry>(path,
            static (ref FileSystemEntry e) => new Entry(e.FileName.ToString(), e.IsDirectory ? 0 : e.Length, e.IsDirectory, e.Attributes), Options);

        long files = 0, bytes = 0;
        try
        {
            foreach (var entry in entries)
            {
                if (ct.IsCancellationRequested) return;
                if (entry.IsDirectory)
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    var child = new StorageNode(entry.Name, node, false);
                    node.Add(child);
                    Interlocked.Increment(ref state.Outstanding);
                    state.Pending.Enqueue((child, Path.Combine(path, entry.Name)));
                    continue;
                }

                files++;
                if ((entry.Attributes & CloudOnly) != 0)
                {
                    Interlocked.Add(ref state.CloudBytes, entry.Length);
                    continue;
                }

                bytes += entry.Length;
                local.Categories[(int)FileCategories.Of(entry.Name)] += entry.Length;
                if (entry.Length >= ListedFileThreshold)
                {
                    node.Add(new StorageNode(entry.Name, node, true) { Size = entry.Length, FileCount = 1 });
                    local.Offer(path, entry.Name, entry.Length);
                }
                else
                {
                    node.SmallFilesSize += entry.Length;
                }
            }
        }
        finally
        {
            node.FileCount = files;
            Interlocked.Add(ref state.Files, files);
            Interlocked.Add(ref state.Bytes, bytes);
        }
    }

    /// <summary>Iterative post-order sum; folder trees can be deeper than the thread stack allows.</summary>
    private static void Aggregate(StorageNode root)
    {
        var order = new List<StorageNode>();
        var stack = new Stack<StorageNode>();
        stack.Push(root);
        while (stack.TryPop(out var node))
        {
            order.Add(node);
            foreach (var child in node.Children)
                if (!child.IsFile) stack.Push(child);
        }

        for (var i = order.Count - 1; i >= 0; i--)
        {
            var node = order[i];
            node.Size = node.SmallFilesSize;
            foreach (var child in node.Children)
            {
                node.Size += child.Size;
                if (!child.IsFile) node.FileCount += child.FileCount;
            }

            node.SortChildren();
        }
    }

    private sealed class State
    {
        public readonly ConcurrentQueue<(StorageNode Node, string Path)> Pending = new();
        public long Files, Bytes, CloudBytes;
        public int Outstanding, Inaccessible;
    }

    private sealed class LocalResult
    {
        public readonly PriorityQueue<string, long> Largest = new();
        public readonly long[] Categories = new long[Enum.GetValues<FileCategory>().Length];

        public void Offer(string folder, string name, long size)
        {
            if (Largest.Count < LargestFileLimit)
                Largest.Enqueue(Path.Combine(folder, name), size);
            else if (Largest.TryPeek(out _, out var smallest) && size > smallest)
                Largest.EnqueueDequeue(Path.Combine(folder, name), size);
        }
    }
}

public static class FileCategories
{
    private static readonly Dictionary<string, FileCategory> Map = Build();

    public static FileCategory Of(string fileName)
    {
        var dot = fileName.LastIndexOf('.');
        return dot >= 0 && Map.TryGetValue(fileName[(dot + 1)..], out var category) ? category : FileCategory.Other;
    }

    private static Dictionary<string, FileCategory> Build()
    {
        var map = new Dictionary<string, FileCategory>(StringComparer.OrdinalIgnoreCase);
        Add(FileCategory.Video, "mp4 mkv avi mov wmv webm m4v mpg mpeg ts flv");
        Add(FileCategory.Image, "jpg jpeg png gif bmp webp heic tif tiff psd svg raw cr2 nef arw dng");
        Add(FileCategory.Audio, "mp3 wav flac aac ogg m4a wma opus");
        Add(FileCategory.Document, "pdf doc docx xls xlsx ppt pptx txt rtf odt ods csv md epub pst ost");
        Add(FileCategory.Archive, "zip rar 7z tar gz xz bz2 cab iso img vhd vhdx vmdk wim esd");
        Add(FileCategory.Application, "exe dll msi msix appx sys pak ucas utoc bin dat lib pdb");
        return map;

        void Add(FileCategory category, string extensions)
        {
            foreach (var e in extensions.Split(' ')) map[e] = category;
        }
    }
}
