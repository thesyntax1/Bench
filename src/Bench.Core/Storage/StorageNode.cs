namespace Bench.Core.Storage;

/// <summary>A folder, or a single large file, in a completed scan.</summary>
public sealed class StorageNode(string name, StorageNode? parent, bool isFile)
{
    private List<StorageNode>? _children;

    public string Name { get; } = name;
    public StorageNode? Parent { get; } = parent;
    public bool IsFile { get; } = isFile;
    public long Size { get; internal set; }
    public long FileCount { get; internal set; }

    /// <summary>Total of the files in this folder that are too small to be listed one by one.</summary>
    public long SmallFilesSize { get; internal set; }

    public IReadOnlyList<StorageNode> Children => _children ?? (IReadOnlyList<StorageNode>)[];

    public string FullPath
    {
        get
        {
            if (Parent is null) return Name;
            var parts = new Stack<string>();
            var node = this;
            while (node is not null)
            {
                parts.Push(node.Name);
                node = node.Parent;
            }

            return Path.Combine([.. parts]);
        }
    }

    internal void Add(StorageNode child) => (_children ??= []).Add(child);

    internal void SortChildren() => _children?.Sort(static (a, b) => b.Size.CompareTo(a.Size));
}

public enum FileCategory { Video, Image, Audio, Document, Archive, Application, Other }

public sealed record LargeFile(string Path, long Size);

public sealed record StorageScan(
    StorageNode Root,
    IReadOnlyList<LargeFile> LargestFiles,
    IReadOnlyDictionary<FileCategory, long> Categories,
    int InaccessibleFolders,
    long CloudOnlyBytes,
    TimeSpan Elapsed);

public sealed record ScanProgress(long Files, long Bytes);
