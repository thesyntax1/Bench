using Bench.Core.Storage;

namespace Bench.Core.Tests;

public class StorageTests
{
    [Fact]
    public async Task Scan_adds_up_and_lists_large_files()
    {
        using var folder = new TempFolder();
        folder.File("a/movie.mp4", 3 << 20);
        folder.File("a/b/note.txt", 100);
        folder.File("root.zip", 2 << 20);
        var scan = await StorageScanner.ScanAsync(folder.Path, null, CancellationToken.None);

        Assert.Equal((5 << 20) + 100, scan.Root.Size);
        Assert.Equal(3, scan.Root.FileCount);
        Assert.Equal(["a", "root.zip"], scan.Root.Children.Select(c => c.Name));
        Assert.Equal(System.IO.Path.Combine(folder.Path, "a", "movie.mp4"), scan.LargestFiles[0].Path);
        Assert.Equal(3 << 20, scan.Categories[FileCategory.Video]);
        Assert.Equal(System.IO.Path.Combine(folder.Path, "a", "b"), scan.Root.Children[0].Children.Single(c => !c.IsFile).FullPath);
    }

    [Fact]
    public async Task Missing_folder_is_reported_not_thrown()
    {
        using var folder = new TempFolder();
        var scan = await StorageScanner.ScanAsync(System.IO.Path.Combine(folder.Path, "none"), null, CancellationToken.None);
        Assert.Equal(1, scan.InaccessibleFolders);
        Assert.Equal(0, scan.Root.Size);
    }

    [Fact]
    public async Task Scan_can_be_cancelled()
    {
        using var folder = new TempFolder();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StorageScanner.ScanAsync(folder.Path, null, new CancellationToken(true)));
    }

    [Fact]
    public void Treemap_fills_the_area_in_proportion_without_overlap()
    {
        double[] weights = [60, 25, 8, 4, 2, 1];
        var tiles = Treemap.Layout(weights, 400, 300);
        Assert.Equal(weights.Length, tiles.Count);
        foreach (var tile in tiles)
        {
            Assert.Equal(400 * 300 * weights[tile.Index] / 100, tile.Rect.Width * tile.Rect.Height, 3);
            Assert.InRange(tile.Rect.X + tile.Rect.Width, 0, 400.001);
            Assert.InRange(tile.Rect.Y + tile.Rect.Height, 0, 300.001);
        }

        for (var i = 0; i < tiles.Count; i++)
            for (var j = i + 1; j < tiles.Count; j++)
                Assert.False(Overlaps(tiles[i].Rect, tiles[j].Rect), $"{i} and {j}");
    }

    [Fact]
    public void Treemap_of_nothing_is_empty()
    {
        Assert.Empty(Treemap.Layout([], 100, 100));
        Assert.Empty(Treemap.Layout([0, 0], 100, 100));
        Assert.Empty(Treemap.Layout([1], 0, 100));
    }

    private static bool Overlaps(TileRect a, TileRect b) =>
        a.X + a.Width - b.X > 1e-6 && b.X + b.Width - a.X > 1e-6 && a.Y + a.Height - b.Y > 1e-6 && b.Y + b.Height - a.Y > 1e-6;
}
