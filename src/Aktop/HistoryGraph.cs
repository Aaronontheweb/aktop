using System.Collections.Immutable;
using System.Diagnostics;
using Avalonia;
using Avalonia.Media;
using Avalonia.Rendering;
using Aktop.Actors;

namespace Aktop;

internal enum HistoryStyle { Cpu, Memory, Network, Disk, Spark }

internal sealed record SparkSeries(ImmutableArray<double?> Points, double Max);

internal sealed class HistoryGraph : HoverGraph, ICustomHitTest
{
    public static readonly StyledProperty<SparkSeries?> SparkProperty =
        AvaloniaProperty.Register<HistoryGraph, SparkSeries?>(nameof(Spark));

    private static readonly Pen Rule = new(Brush("#2a444e"));
    private static readonly IBrush Coral = Brush("#d35938");
    private static readonly IBrush Peach = Brush("#ffc7a3");
    private static readonly SolidColorBrush CacheSwatch = Brush("#7364be");
    private static readonly IBrush Cache = new SolidColorBrush(CacheSwatch.Color, .45);
    private static readonly IBrush Memory = Brush("#9887ef", .4);
    private static readonly IBrush Incoming = Brush("#12a58f", .35);
    private static readonly IBrush Outgoing = Brush("#9be8d9", .25);
    private static readonly IBrush SparkFill = Brush("#e8663f", .22);
    private static readonly Pen CpuDivider = new(Brush("#0b1a20"), 1.5);
    private static readonly IBrush MemorySwatch = Brush("#9887ef");
    private static readonly IBrush InSwatch = Brush("#12a58f");
    private static readonly IBrush OutSwatch = Brush("#9be8d9");
    private static readonly Pen MemoryLine = new(MemorySwatch, 2);
    private static readonly Pen InLine = new(InSwatch, 2);
    private static readonly Pen OutLine = new(OutSwatch, 2);
    private static readonly Pen SparkLine = new(Brush("#e8663f"), 1.5);

    private IReadOnlyList<HistoryPoint> _first = Array.Empty<HistoryPoint>();
    private IReadOnlyList<HistoryPoint> _second = Array.Empty<HistoryPoint>();
    private ImmutableArray<CpuPoint> _cpu = [];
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

    bool ICustomHitTest.HitTest(Point point) => Kind != HistoryStyle.Spark && new Rect(Bounds.Size).Contains(point);

    public void SetCpuHistory(long now, ImmutableArray<CpuPoint> history)
    {
        _cpu = history;
        SetHistory(now,
            history.Select(p => new HistoryPoint(p.Timestamp,
                p.Usage is { UserPercent: { } user, SystemPercent: { } system } ? user + system : null)).ToArray(),
            history.Select(p => new HistoryPoint(p.Timestamp,
                p.Usage.SystemPercent.HasValue ? p.Usage.UserPercent ?? p.Usage.TotalPercent : p.Usage.TotalPercent)).ToArray(),
            100);
    }

    public void SetHistory(long now, IReadOnlyList<HistoryPoint> first, IReadOnlyList<HistoryPoint> second,
        double max, double low = 0)
    {
        _now = now;
        _first = first;
        _second = second;
        _max = Math.Max(1, max);
        _low = low;
        RefreshHover();
        InvalidateVisual();
    }

    protected override void DrawHistory(DrawingContext context)
    {
        var area = new Rect(Bounds.Size);
        if (area.Width < 1 || area.Height < 2)
            return;

        using var clip = context.PushClip(area);
        var baseline = area.Bottom - .5;
        if (Kind is HistoryStyle.Network or HistoryStyle.Disk)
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
                DrawSpark(context, spark, area, baseline);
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

    protected override HoverSample? FindSample(Point pointer, TimeSpan? age)
    {
        var plot = new Rect(Bounds.Size);
        if (Kind == HistoryStyle.Spark || plot.Width < 1 || !plot.Contains(pointer))
            return null;

        var target = age ?? AgeAt(pointer, plot);
        var index = Nearest(_first, static p => p.Timestamp, _now, target);
        var time = index >= 0 ? Stopwatch.GetElapsedTime(_first[index].Timestamp, _now) : target;
        var x = plot.Width * (1 - time / DashboardState.HistoryLength);
        var first = index >= 0 ? _first[index].Value : null;
        var second = index >= 0 ? _second[index].Value : null;
        var cpu = index >= 0 && Kind == HistoryStyle.Cpu ? _cpu[index].Usage : null;
        HoverRow[] rows = Kind switch
        {
            HistoryStyle.Cpu =>
            [
                new("Total", Display.Percent(cpu?.TotalPercent), AxisBrush),
                new("User", Display.Percent(cpu?.UserPercent), Coral),
                new("System", Display.Percent(cpu?.SystemPercent), Peach)
            ],
            HistoryStyle.Memory =>
            [
                new("Used", Display.Bytes(first), MemorySwatch),
                new("Cached", Display.Bytes(second - first), CacheSwatch)
            ],
            _ =>
            [
                new(Kind == HistoryStyle.Network ? "In" : "Read", Display.Rate(first), InSwatch),
                new(Kind == HistoryStyle.Network ? "Out" : "Write", Display.Rate(second), OutSwatch)
            ]
        };
        return new(plot, x, time, rows);
    }

    private void Draw(DrawingContext context, IReadOnlyList<HistoryPoint> points, Rect area,
        double baseline, double scale, IBrush fill, Pen? pen = null)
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

            var x = X(sample.Timestamp, _now, area.Width);
            path[count++] = new Point(x, Math.Clamp(baseline + value * scale, 0, area.Bottom));
        }
        DrawArea(context, path[..count], baseline, fill, pen);
    }

    private static void DrawSpark(DrawingContext context, SparkSeries spark, Rect area, double baseline)
    {
        var points = spark.Points.AsSpan();
        Span<Point> path = stackalloc Point[points.Length];
        var count = 0;
        var step = area.Width / Math.Max(1, points.Length - 1);
        var scale = -(area.Height - 2) / spark.Max;
        for (var i = 0; i < points.Length; i++)
        {
            if (points[i] is not { } value)
            {
                DrawArea(context, path[..count], baseline, SparkFill, SparkLine);
                count = 0;
                continue;
            }
            path[count++] = new Point(i * step, Math.Clamp(baseline + value * scale, 0, area.Bottom));
        }
        DrawArea(context, path[..count], baseline, SparkFill, SparkLine);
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
