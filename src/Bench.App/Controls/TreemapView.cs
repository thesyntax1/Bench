using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Bench.Core.Localization;
using Bench.Core.Storage;

namespace Bench.App.Controls;

/// <summary>Area = size. Clicking a folder opens it. The list next to it offers the same content to the keyboard.</summary>
public sealed class TreemapView : FrameworkElement
{
    public static readonly DependencyProperty NodeProperty = DependencyProperty.Register(nameof(Node), typeof(StorageNode), typeof(TreemapView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty OpenCommandProperty = DependencyProperty.Register(nameof(OpenCommand), typeof(ICommand), typeof(TreemapView));

    private const int MaxTiles = 60;
    private const int PaletteSize = 6;

    private readonly List<(Rect Rect, StorageNode? Node, string Label, long Size)> _tiles = [];
    private readonly ToolTip _tip = new();
    private int _hover = -1;

    public TreemapView()
    {
        ToolTip = _tip;
        ToolTipService.SetInitialShowDelay(this, 250);
        ToolTipService.SetPlacement(this, System.Windows.Controls.Primitives.PlacementMode.Mouse);
    }

    public StorageNode? Node { get => (StorageNode?)GetValue(NodeProperty); set => SetValue(NodeProperty, value); }
    public ICommand? OpenCommand { get => (ICommand?)GetValue(OpenCommandProperty); set => SetValue(OpenCommandProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        _tiles.Clear();
        if (Node is not { Size: > 0 } node || ActualWidth < 10 || ActualHeight < 10) return;

        var shown = node.Children.Where(c => c.Size > 0).Take(MaxTiles).ToList();
        var items = shown.Select(c => (Node: (StorageNode?)c, Label: c.Name, c.Size)).ToList();
        var rest = node.Size - shown.Sum(c => c.Size);
        if (rest > 0) items.Add((null, Loc.T("storage.rest"), rest));
        items.Sort((a, b) => b.Size.CompareTo(a.Size));

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var text = (Brush)FindResource("Tile.Text");
        var hover = (Brush)FindResource("Tile.Hover");
        var other = (Brush)FindResource("Tile.Other");
        var regular = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var light = new Typeface("Segoe UI");

        foreach (var tile in Treemap.Layout(items.Select(i => (double)i.Size).ToList(), ActualWidth, ActualHeight))
        {
            var item = items[tile.Index];
            var rect = new Rect(tile.Rect.X, tile.Rect.Y, Math.Max(0, tile.Rect.Width - 2), Math.Max(0, tile.Rect.Height - 2));
            if (rect.Width < 1 || rect.Height < 1) continue;
            var fill = item.Node is null ? other : (Brush)FindResource("Tile." + _tiles.Count % PaletteSize);
            dc.DrawRoundedRectangle(fill, null, rect, 2, 2);
            if (_tiles.Count == _hover) dc.DrawRoundedRectangle(hover, null, rect, 2, 2);
            _tiles.Add((rect, item.Node, item.Label, item.Size));

            if (rect.Width < 56 || rect.Height < 24) continue;
            var name = Line(item.Label, regular, 12, text, rect.Width - 14, dpi);
            dc.DrawText(name, new Point(rect.X + 7, rect.Y + 5));
            if (rect.Height >= 42)
                dc.DrawText(Line(Format.Bytes(item.Size), light, 11, text, rect.Width - 14, dpi), new Point(rect.X + 7, rect.Y + 7 + name.Height));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var index = HitIndex(e.GetPosition(this));
        if (index == _hover) return;
        _hover = index;
        if (index >= 0)
        {
            var (_, node, label, size) = _tiles[index];
            var share = Node is { Size: > 0 } root ? Format.Percent(100.0 * size / root.Size, 1) : "";
            _tip.Content = $"{node?.FullPath ?? label}\n{Format.Bytes(size)} · {share}";
            Cursor = node is { IsFile: false } ? Cursors.Hand : Cursors.Arrow;
        }

        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hover = -1;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        var index = HitIndex(e.GetPosition(this));
        if (index < 0 || _tiles[index].Node is not { IsFile: false } node) return;
        _hover = -1;
        if (OpenCommand?.CanExecute(node) == true) OpenCommand.Execute(node);
    }

    private int HitIndex(Point point) => _tiles.FindIndex(t => t.Rect.Contains(point));

    private static FormattedText Line(string value, Typeface face, double size, Brush brush, double width, double dpi) =>
        new(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, brush, dpi)
        {
            MaxTextWidth = Math.Max(1, width),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };
}
