using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Aktop.Actors;

namespace Aktop;

internal enum HistoryStyle { Cpu, Memory, Traffic, Spark }

internal sealed record SparkSeries(IReadOnlyList<HistoryPoint> Points, double Max);

internal sealed class HistoryGraph : Control
{
    public static readonly StyledProperty<SparkSeries?> SparkProperty =
        AvaloniaProperty.Register<HistoryGraph, SparkSeries?>(nameof(Spark));

    private static readonly Pen Rule = new(Brush("#2a444e"));
    private static readonly Pen Axis = new(Brush("#56737e"));
    private static readonly IBrush Coral = Brush("#d35938");
    private static readonly IBrush Peach = Brush("#ffc7a3");
    private static readonly IBrush Cache = Brush("#7364be", .45);
    private static readonly IBrush Memory = Brush("#9887ef", .4);
    private static readonly IBrush Incoming = Brush("#12a58f", .35);
    private static readonly IBrush Outgoing = Brush("#9be8d9", .25);
    private static readonly IBrush SparkFill = Brush("#e8663f", .22);
    private static readonly Pen CpuDivider = new(Brush("#0b1a20"), 1.5);
    private static readonly Pen MemoryLine = new(Brush("#9887ef"), 2);
    private static readonly Pen InLine = new(Brush("#12a58f"), 2);
    private static readonly Pen OutLine = new(Brush("#9be8d9"), 2);
    private static readonly Pen SparkLine = new(Brush("#e8663f"), 1.5);

    private IReadOnlyList<HistoryPoint> _first = Array.Empty<HistoryPoint>();
    private IReadOnlyList<HistoryPoint> _second = Array.Empty<HistoryPoint>();
    private long _now;
    private double _max = 100;
    private double _low;

    static HistoryGraph() => AffectsRender<HistoryGraph>(SparkProperty, BoundsProperty);

    public HistoryStyle Kind { get; set; }
    public SparkSeries? Spark
    {
        get => GetValue(SparkProperty);
        set => SetValue(SparkProperty, value);
    }

    public void SetHistory(long now, IReadOnlyList<HistoryPoint> first, IReadOnlyList<HistoryPoint> second,
        double max, double low = 0)
    {
        _now = now;
        _first = first;
        _second = second;
        _max = Math.Max(1, max);
        _low = low;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var area = new Rect(Bounds.Size);
        if (area.Width < 1 || area.Height < 2)
            return;

        using var clip = context.PushClip(area);
        var baseline = area.Bottom - .5;
        if (Kind == HistoryStyle.Traffic)
        {
            baseline = area.Height * _max / (_max + _low);
            RuleAt(context, Rule, area.Width, .5);
            RuleAt(context, Axis, area.Width, baseline);
            Draw(context, _first, area, baseline, -baseline / _max, Incoming, InLine);
            Draw(context, _second, area, baseline, (area.Height - baseline) / Math.Max(1, _low), Outgoing, OutLine);
            return;
        }

        if (Kind == HistoryStyle.Spark)
        {
            if (Spark is { } spark)
                Draw(context, spark.Points, area, baseline, -(area.Height - 2) / spark.Max, SparkFill, SparkLine, byIndex: true);
            return;
        }

        RuleAt(context, Rule, area.Width, .5);
        RuleAt(context, Rule, area.Width, area.Height / 2);
        RuleAt(context, Rule, area.Width, baseline);
        var scale = -(area.Height - 1) / _max;
        if (Kind == HistoryStyle.Cpu)
        {
            Draw(context, _first, area, baseline, scale, Peach);
            Draw(context, _second, area, baseline, scale, Coral, CpuDivider);
        }
        else
        {
            Draw(context, _second, area, baseline, scale, Cache);
            Draw(context, _first, area, baseline, scale, Memory, MemoryLine);
        }
    }

    private void Draw(DrawingContext context, IReadOnlyList<HistoryPoint> points, Rect area,
        double baseline, double scale, IBrush fill, Pen? pen = null, bool byIndex = false)
    {
        Span<Point> path = stackalloc Point[points.Count];
        var count = 0;
        for (var i = 0; i < points.Count; i++)
        {
            var sample = points[i];
            if (sample.Value is not { } value)
            {
                DrawArea(context, path[..count], baseline, fill, pen);
                count = 0;
                continue;
            }

            var x = byIndex
                ? area.Width * i / Math.Max(1, points.Count - 1)
                : X(sample.Timestamp, _now, area.Width);
            path[count++] = new Point(x, Math.Clamp(baseline + value * scale, 0, area.Bottom));
        }
        DrawArea(context, path[..count], baseline, fill, pen);
    }

    internal static double X(long timestamp, long now, double width) =>
        width * (1 - Stopwatch.GetElapsedTime(timestamp, now) / DashboardState.HistoryLength);

    internal static void DrawArea(DrawingContext context, ReadOnlySpan<Point> points, double baseline, IBrush fill, Pen? pen = null)
    {
        if (points.IsEmpty)
            return;
        if (points.Length == 1)
        {
            var point = points[0];
            context.DrawLine(pen ?? new Pen(fill), point - new Point(2, 0), point);
            return;
        }

        var area = new StreamGeometry();
        using (var outline = area.Open())
        {
            outline.BeginFigure(new Point(points[0].X, baseline), true);
            foreach (var point in points)
                outline.LineTo(point);
            outline.LineTo(new Point(points[^1].X, baseline));
            outline.EndFigure(true);
        }
        context.DrawGeometry(fill, null, area);

        if (pen is null)
            return;

        var line = new StreamGeometry();
        using (var outline = line.Open())
        {
            outline.BeginFigure(points[0], false);
            foreach (var point in points[1..])
                outline.LineTo(point);
            outline.EndFigure(false);
        }
        context.DrawGeometry(null, pen, line);
    }

    internal static SolidColorBrush Brush(string hex, double opacity = 1) => new(Color.Parse(hex), opacity);

    internal static void RuleAt(DrawingContext context, Pen pen, double width, double y) =>
        context.DrawLine(pen, new Point(0, y), new Point(width, y));
}
