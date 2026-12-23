using System.Windows.Input;
using Bench.App.Infrastructure;
using Bench.App.Services;
using Bench.Core.Localization;
using Bench.Core.Storage;
using Microsoft.Win32;

namespace Bench.App.ViewModels;

public sealed record StorageRow(StorageNode? Node, string Name, string Size, string Detail, double Share) : Row;

public sealed record LargeFileRow(string Name, string Folder, string Size, string Path) : Row;

public sealed record CategoryRow(string Name, string Size, double Share) : Row;

public sealed record DriveChoice(string Path, string Label);

public sealed class StorageViewModel : PageViewModel
{
    private const int MaxRows = 200;
    private CancellationTokenSource? _scan;

    public StorageViewModel(AppServices services, IShell shell) : base(services, shell)
    {
        Scan = Command(ScanAsync, () => SelectedDrive is not null);
        Cancel = new RelayCommand(() => _scan?.Cancel());
        PickFolder = Command(PickFolderAsync);
        Enter = new RelayCommand(p =>
        {
            if ((p as StorageRow)?.Node is { } node) Show(node);
            else if (p is StorageNode direct) Show(direct);
        });
        Reveal = new RelayCommand(p =>
        {
            if ((p as StorageRow)?.Node is { } node) AppServices.ShowInExplorer(node.FullPath);
            else if (p is LargeFileRow file) AppServices.ShowInExplorer(file.Path);
        });
    }

    public AsyncCommand Scan { get; }
    public ICommand Cancel { get; }
    public AsyncCommand PickFolder { get; }
    public ICommand Enter { get; }
    public ICommand Reveal { get; }

    public IReadOnlyList<DriveChoice> Drives { get; private set => Set(ref field, value); } = [];
    public DriveChoice? SelectedDrive { get; set => Set(ref field, value); }
    public bool IsScanning { get; private set => Set(ref field, value); }
    public string Progress { get; private set => Set(ref field, value); } = "";
    public bool HasResult { get; private set => Set(ref field, value); }
    public StorageNode? Current { get; private set => Set(ref field, value); }
    public IReadOnlyList<StorageNode> Breadcrumb { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<StorageRow> Rows { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<LargeFileRow> LargestFiles { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<CategoryRow> Categories { get; private set => Set(ref field, value); } = [];
    public string Summary { get; private set => Set(ref field, value); } = "";

    /// <summary>"folders" or "files".</summary>
    public string View { get; set => Set(ref field, value); } = "folders";

    public override void OnShown()
    {
        if (Drives.Count > 0) return;
        Drives = Services.System.GetVolumes().Select(v => new DriveChoice(v.Root,
            Loc.T("storage.drive", v.Root.TrimEnd('\\'), Format.Bytes(v.FreeBytes)))).ToList();
        SelectedDrive = Drives.FirstOrDefault();
    }

    private async Task PickFolderAsync()
    {
        var dialog = new OpenFolderDialog { Title = Loc.T("storage.pick") };
        if (dialog.ShowDialog() != true) return;
        var choice = new DriveChoice(dialog.FolderName, dialog.FolderName);
        Drives = [.. Drives.Where(d => d.Path != choice.Path), choice];
        SelectedDrive = choice;
        await ScanAsync();
    }

    private async Task ScanAsync()
    {
        if (SelectedDrive is not { } drive) return;
        using var cancellation = new CancellationTokenSource();
        _scan = cancellation;
        IsScanning = true;
        Progress = Loc.T("storage.starting");
        try
        {
            var progress = new Progress<ScanProgress>(p => Progress = Loc.T("storage.progress", Format.Count(p.Files), Format.Bytes(p.Bytes)));
            var result = await StorageScanner.ScanAsync(drive.Path, progress, cancellation.Token);
            var total = Math.Max(1, result.Root.Size);
            LargestFiles = result.LargestFiles.Select(f => new LargeFileRow(System.IO.Path.GetFileName(f.Path), System.IO.Path.GetDirectoryName(f.Path) ?? "", Format.Bytes(f.Size), f.Path)).ToList();
            Categories = result.Categories.Where(c => c.Value > 0).OrderByDescending(c => c.Value)
                .Select(c => new CategoryRow(Loc.T("storage.category." + c.Key), Format.Bytes(c.Value), 100.0 * c.Value / total)).ToList();
            var notes = new List<string> { Loc.T("storage.summary", Format.Count(result.Root.FileCount), Format.Bytes(result.Root.Size), result.Elapsed < TimeSpan.FromMinutes(1) ? Format.Milliseconds(result.Elapsed.TotalMilliseconds) : Format.Duration(result.Elapsed)) };
            if (result.InaccessibleFolders > 0) notes.Add(Loc.T("storage.inaccessible", Format.Count(result.InaccessibleFolders)));
            if (result.CloudOnlyBytes > 0) notes.Add(Loc.T("storage.cloud", Format.Bytes(result.CloudOnlyBytes)));
            Summary = string.Join(" ", notes);
            Show(result.Root);
            HasResult = true;
        }
        finally
        {
            _scan = null;
            IsScanning = false;
        }
    }

    private void Show(StorageNode node)
    {
        if (node.IsFile) return;
        var path = new Stack<StorageNode>();
        for (var n = node; n is not null; n = n.Parent) path.Push(n);
        Breadcrumb = path.ToList();

        var total = Math.Max(1, node.Size);
        var rows = node.Children.Take(MaxRows).Select(c => new StorageRow(c, c.Name, Format.Bytes(c.Size),
            c.IsFile ? Loc.T("storage.file") : Loc.T("storage.filecount", Format.Count(c.FileCount)), 100.0 * c.Size / total)).ToList();
        var rest = node.Children.Skip(MaxRows).Sum(c => c.Size) + node.SmallFilesSize;
        if (rest > 0) rows.Add(new StorageRow(null, Loc.T("storage.rest"), Format.Bytes(rest), "", 100.0 * rest / total));
        Rows = rows;
        Current = node;
    }
}
