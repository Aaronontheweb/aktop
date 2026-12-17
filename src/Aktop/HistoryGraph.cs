using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Aktop.Actors;

namespace Aktop;

internal sealed class HistoryGraph : Control
{
    public static readonly StyledProperty<HistorySeries?> SeriesProperty =
        AvaloniaProperty.Register<HistoryGraph, HistorySeries?>(nameof(Series));

    private static readonly Pen Line = new(Brushes.Gray);
    private bool _animationPending;

    static HistoryGraph() => AffectsRender<HistoryGraph>(SeriesProperty);

    public HistorySeries? Series
    {
        get => GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Series is not { } series)
            return;

        var max = Math.Max(1, series.Max ?? series.Points.Max(point => point.Value) ?? 0);
        var now = Stopwatch.GetTimestamp();
        var hasVisiblePoint = false;
        using var clip = context.PushClip(new Rect(Bounds.Size));
        Point? previous = null;
        foreach (var sample in series.Points)
        {
            if (sample.Value is not { } value)
            {
                previous = null;
                continue;
            }

            var age = Stopwatch.GetElapsedTime(sample.Timestamp, now);
            hasVisiblePoint |= age <= DashboardState.HistoryLength;
            var x = Bounds.Width * (1 - age / DashboardState.HistoryLength);
            var y = (Bounds.Height - 1) * (1 - Math.Clamp(value / max, 0, 1));
            var point = new Point(x, y);
            if (previous is { } start)
                context.DrawLine(Line, start, point);
            previous = point;
        }

        if (hasVisiblePoint && !_animationPending && TopLevel.GetTopLevel(this) is { } topLevel)
        {
            _animationPending = true;
            topLevel.RequestAnimationFrame(_ =>
            {
                _animationPending = false;
                InvalidateVisual();
            });
        }
    }
}
