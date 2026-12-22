using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Bench.Core.Localization;

namespace Bench.App.Controls;

public readonly record struct ChartPoint(DateTimeOffset Time, double Value);

/// <summary>
/// Line chart for up to two series over a fixed time span ending now. Drawn with WPF primitives, so it adds
/// no rendering engine to the process. Gaps in the data stay visible as gaps.
/// </summary>
public sealed class TimeChart : FrameworkElement
{
    public static readonly DependencyProperty PointsProperty = Register<IReadOnlyList<ChartPoint>>(nameof(Points), []);
    public static readonly DependencyProperty SecondPointsProperty = Register<IReadOnlyList<ChartPoint>>(nameof(SecondPoints), []);
    public static readonly DependencyProperty SpanProperty = Register(nameof(Span), TimeSpan.FromMinutes(5));
    public static readonly DependencyProperty MaximumProperty = Register(nameof(Maximum), 100.0);
    public static readonly DependencyProperty UnitProperty = Register(nameof(Unit), "%");
    public static readonly DependencyProperty StrokeProperty = Register<Brush?>(nameof(Stroke), null);
    public static readonly DependencyProperty SecondStrokeProperty = Register<Brush?>(nameof(SecondStroke), null);
    public static readonly DependencyProperty FillProperty = Register<Brush?>(nameof(Fill), null);
    public static readonly DependencyProperty GridBrushProperty = Register<Brush?>(nameof(GridBrush), null);
    public static readonly DependencyProperty LabelBrushProperty = Register<Brush?>(nameof(LabelBrush), null);
    public static readonly DependencyProperty IsSparklineProperty = Register(nameof(IsSparkline), false);

    private const double LabelWidth = 48;
    private const double AxisHeight = 20;
    private Point? _pointer;

    public IReadOnlyList<ChartPoint> Points { get => (IReadOnlyList<ChartPoint>)GetValue(PointsProperty); set => SetValue(PointsProperty, value); }
    public IReadOnlyList<ChartPoint> SecondPoints { get => (IReadOnlyList<ChartPoint>)GetValue(SecondPointsProperty); set => SetValue(SecondPointsProperty, value); }
    public TimeSpan Span { get => (TimeSpan)GetValue(SpanProperty); set => SetValue(SpanProperty, value); }

    /// <summary>Top of the value axis. Zero scales to the data.</summary>
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }

    /// <summary>"%" or "MB".</summary>
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public Brush? Stroke { get => (Brush?)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public Brush? SecondStroke { get => (Brush?)GetValue(SecondStrokeProperty); set => SetValue(SecondStrokeProperty, value); }
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush? GridBrush { get => (Brush?)GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }
    public Brush? LabelBrush { get => (Brush?)GetValue(LabelBrushProperty); set => SetValue(LabelBrushProperty, value); }

    /// <summary>Line only: no axes, labels or pointer readout.</summary>
    public bool IsSparkline { get => (bool)GetValue(IsSparklineProperty); set => SetValue(IsSparklineProperty, value); }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsSparkline) return;
        _pointer = e.GetPosition(this);
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _pointer = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        // A transparent base makes the whole area react to the pointer, not just the line.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        var plot = IsSparkline
            ? new Rect(0, 2, ActualWidth, Math.Max(0, ActualHeight - 4))
            : new Rect(LabelWidth, 6, Math.Max(0, ActualWidth - LabelWidth), Math.Max(0, ActualHeight - AxisHeight - 6));
        if (plot.Width < 4 || plot.Height < 4) return;

        var end = Latest();
        var start = end - Span;
        var top = Maximum > 0 ? Maximum : ScaleToData();
        if (!IsSparkline) DrawAxes(dc, plot, start, end, top);

        dc.PushClip(new RectangleGeometry(plot));
        DrawSeries(dc, plot, Points, Stroke, Fill, start, top);
        DrawSeries(dc, plot, SecondPoints, SecondStroke, null, start, top);
        dc.Pop();
        if (_pointer is { } pointer && plot.Contains(pointer)) DrawReadout(dc, plot, pointer, start, top);
    }

    private DateTimeOffset Latest()
    {
        var latest = DateTimeOffset.MinValue;
        if (Points.Count > 0) latest = Points[^1].Time;
        if (SecondPoints.Count > 0 && SecondPoints[^1].Time > latest) latest = SecondPoints[^1].Time;
        return latest == DateTimeOffset.MinValue ? DateTimeOffset.Now : latest;
    }

    private double ScaleToData()
    {
        var max = Points.Concat(SecondPoints).Select(p => p.Value).DefaultIfEmpty(0).Max() * 1.15;
        if (max <= 0) return 1;
        // Round up to 1, 2 or 5 times a power of ten so that the grid lines have readable values.
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(max)));
        return new[] { 1, 2, 5, 10 }.Select(f => f * magnitude).First(v => v >= max);
    }

    private double X(Rect plot, DateTimeOffset start, DateTimeOffset time) => plot.Left + plot.Width * ((time - start) / Span);

    private static double Y(Rect plot, double top, double value) => plot.Bottom - plot.Height * Math.Clamp(value / top, 0, 1);

    private void DrawSeries(DrawingContext dc, Rect plot, IReadOnlyList<ChartPoint> points, Brush? stroke, Brush? fill, DateTimeOffset start, double top)
    {
        if (points.Count < 2 || stroke is null) return;
        // Anything much longer than the usual spacing means the PC was off or Bench was not running.
        var typical = (points[^1].Time - points[0].Time) / (points.Count - 1);
        var gap = TimeSpan.FromTicks(Math.Max(typical.Ticks * 4, TimeSpan.FromSeconds(20).Ticks));

        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var lineContext = line.Open())
        using (var areaContext = area.Open())
        {
            Point? previous = null;
            for (var i = 0; i < points.Count; i++)
            {
                var point = new Point(X(plot, start, points[i].Time), Y(plot, top, points[i].Value));
                var breaks = previous is null || points[i].Time - points[i - 1].Time > gap;
                if (breaks)
                {
                    if (previous is { } last) areaContext.LineTo(new Point(last.X, plot.Bottom), false, false);
                    lineContext.BeginFigure(point, false, false);
                    areaContext.BeginFigure(new Point(point.X, plot.Bottom), true, true);
                    areaContext.LineTo(point, false, false);
                }
                else
                {
                    lineContext.LineTo(point, true, true);
                    areaContext.LineTo(point, false, true);
                }

                previous = point;
            }

            if (previous is { } final) areaContext.LineTo(new Point(final.X, plot.Bottom), false, false);
        }

        line.Freeze();
        area.Freeze();
        if (fill is not null) dc.DrawGeometry(fill, null, area);
        dc.DrawGeometry(null, new Pen(stroke, 1.6) { LineJoin = PenLineJoin.Round }, line);
    }

    private void DrawAxes(DrawingContext dc, Rect plot, DateTimeOffset start, DateTimeOffset end, double top)
    {
        if (GridBrush is null || LabelBrush is null) return;
        var pen = new Pen(GridBrush, 1);
        for (var i = 0; i <= 2; i++)
        {
            var value = top * i / 2;
            var y = Math.Round(Y(plot, top, value)) + 0.5;
            dc.DrawLine(pen, new Point(plot.Left, y), new Point(plot.Right, y));
            var label = Text(Label(value), LabelBrush);
            dc.DrawText(label, new Point(plot.Left - label.Width - 8, Math.Clamp(y - label.Height / 2, 0, plot.Bottom - label.Height + 6)));
        }

        var marks = Math.Clamp((int)(plot.Width / 110), 1, 4);
        for (var i = 0; i <= marks; i++)
        {
            var time = start + (end - start) * ((double)i / marks);
            var label = Text(TimeLabel(time), LabelBrush);
            var x = plot.Left + plot.Width * i / marks - (i == 0 ? 0 : i == marks ? label.Width : label.Width / 2);
            dc.DrawText(label, new Point(x, plot.Bottom + 5));
        }
    }

    private void DrawReadout(DrawingContext dc, Rect plot, Point pointer, DateTimeOffset start, double top)
    {
        var time = start + Span * ((pointer.X - plot.Left) / plot.Width);
        var first = Nearest(Points, time);
        var second = Nearest(SecondPoints, time);
        if ((first ?? second) is not { } anchor) return;

        var x = X(plot, start, anchor.Time);
        dc.DrawLine(new Pen(LabelBrush, 1) { DashStyle = DashStyles.Dot }, new Point(x, plot.Top), new Point(x, plot.Bottom));
        var parts = new List<(string Text, Brush? Brush)> { (TimeLabel(anchor.Time), LabelBrush) };
        foreach (var (point, brush) in new[] { (first, Stroke), (second, SecondStroke) })
        {
            if (point is not { } p) continue;
            dc.DrawEllipse(brush, null, new Point(x, Y(plot, top, p.Value)), 3.5, 3.5);
            parts.Add((Label(p.Value), brush));
        }

        var texts = parts.Select(p => Text(p.Text, p.Brush ?? Brushes.Gray, FontWeights.SemiBold)).ToList();
        var width = texts.Sum(t => t.Width + 10);
        var left = Math.Clamp(x + 8, plot.Left, Math.Max(plot.Left, plot.Right - width));
        foreach (var text in texts)
        {
            dc.DrawText(text, new Point(left, plot.Top));
            left += text.Width + 10;
        }
    }

    private static ChartPoint? Nearest(IReadOnlyList<ChartPoint> points, DateTimeOffset time) =>
        points.Count == 0 ? null : points.MinBy(p => (p.Time - time).Duration());

    private string Label(double value) => Unit == "MB" ? Format.Bytes(value * 1024 * 1024) : Format.Percent(value);

    private string TimeLabel(DateTimeOffset time) => time.ToLocalTime().ToString(
        Span <= TimeSpan.FromMinutes(30) ? "HH:mm:ss" : Span <= TimeSpan.FromDays(1) ? "HH:mm" : "d MMM", Loc.Culture);

    private FormattedText Text(string text, Brush brush, FontWeight? weight = null) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
        new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight ?? FontWeights.Normal, FontStretches.Normal), 11, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static DependencyProperty Register<T>(string name, T defaultValue) => DependencyProperty.Register(name, typeof(T), typeof(TimeChart),
        new FrameworkPropertyMetadata(defaultValue, FrameworkPropertyMetadataOptions.AffectsRender));
}
