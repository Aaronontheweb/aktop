using System.Diagnostics;
using System.Globalization;
using Aktop.Actors;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Aktop;

internal readonly record struct HoverRow(string Label, string Value, IBrush Swatch);

internal sealed record HoverSample(Rect Plot, double X, TimeSpan Age, HoverRow[] Rows)
{
    public string Time => Math.Round(Age.TotalSeconds, MidpointRounding.AwayFromZero) is > 0 and var seconds
        ? $"{seconds:F0} s ago"
        : "now";
}

internal abstract class HoverGraph : Control
{
    internal static readonly IBrush AxisBrush = new SolidColorBrush(Color.Parse("#56737e"));
    internal static readonly Pen Axis = new(AxisBrush);
    private Point? _pointer;
    private TimeSpan? _age;
    private IPointer? _pressed;
    private HoverSample? _sample;
    private GraphTooltip? _tooltip;

    protected abstract void DrawHistory(DrawingContext context);
    protected abstract HoverSample? FindSample(Point pointer, TimeSpan? age);

    public sealed override void Render(DrawingContext context)
    {
        DrawHistory(context);
        if (_sample is { } sample)
        {
            var plot = sample.Plot;
            var x = Math.Clamp(sample.X, plot.Left + .5, plot.Right - .5);
            context.DrawLine(Axis, new Point(x, plot.Top), new Point(x, plot.Bottom));
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (e.Pointer.Type == PointerType.Mouse || e.Pointer == _pressed)
            MoveHover(e.GetPosition(this));
        base.OnPointerMoved(e);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Mouse && _pressed is null)
        {
            MoveHover(e.GetPosition(this));
            if (_sample is not null)
            {
                _pressed = e.Pointer;
                e.Pointer.Capture(this);
            }
        }
        base.OnPointerPressed(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (e.Pointer == _pressed)
        {
            _pressed = null;
            HideHover();
            e.Pointer.Capture(null);
        }
        base.OnPointerReleased(e);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        if (e.Pointer == _pressed)
        {
            _pressed = null;
            HideHover();
        }
        base.OnPointerCaptureLost(e);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        HideHover();
        base.OnPointerExited(e);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        HideHover();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        RefreshHover();
        base.OnSizeChanged(e);
    }

    private void MoveHover(Point pointer)
    {
        if (_pointer == pointer)
            return;

        _pointer = pointer;
        _age = null;
        RefreshHover();
    }

    protected void RefreshHover()
    {
        if (_pointer is not { } pointer)
            return;

        if (FindSample(pointer, _age) is not { } sample)
        {
            HideHover();
            return;
        }

        _age ??= sample.Age;
        _sample = sample;
        _tooltip ??= (TopLevel.GetTopLevel(this) as MainWindow)?.HoverTooltip;
        _tooltip?.Show(this, pointer, sample);
        InvalidateVisual();
    }

    private void HideHover()
    {
        _pointer = null;
        if (_sample is null)
            return;

        _sample = null;
        _tooltip?.Hide(this);
        _tooltip = null;
        InvalidateVisual();
    }

    protected static TimeSpan AgeAt(Point pointer, Rect plot) =>
        DashboardState.HistoryLength * (1 - (pointer.X - plot.Left) / plot.Width);

    protected static int Nearest<T>(IReadOnlyList<T> history, Func<T, long> timestamp, long now, TimeSpan age)
    {
        var nearest = -1;
        var distance = TimeSpan.MaxValue;
        for (var i = history.Count - 1; i >= 0; i--)
        {
            var difference = (Stopwatch.GetElapsedTime(timestamp(history[i]), now) - age).Duration();
            if (difference > distance)
                break;
            if (difference < distance)
            {
                nearest = i;
                distance = difference;
            }
        }
        return nearest;
    }
}

internal sealed class GraphTooltip : Control
{
    private static readonly IBrush Background = HistoryGraph.Brush("#10232b");
    private static readonly IBrush Ink = HistoryGraph.Brush("#edf4f4");
    private static readonly IBrush Secondary = HistoryGraph.Brush("#a9bec5");
    private static readonly Typeface Font = new(MainWindow.Archivo);
    private HoverGraph? _graph;
    private Point _pointer;

    internal HoverSample? Sample { get; private set; }
    internal Rect TooltipBounds { get; private set; }

    public void Show(HoverGraph graph, Point pointer, HoverSample sample)
    {
        _graph = graph;
        _pointer = pointer;
        Sample = sample;
        InvalidateVisual();
    }

    public void Hide(HoverGraph graph)
    {
        if (_graph != graph)
            return;

        _graph = null;
        Sample = null;
        TooltipBounds = default;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (Sample is not { } sample || _graph?.TranslatePoint(_pointer, this) is not { } pointer)
            return;

        const double padding = 8;
        const double gap = 12;
        const double rowGap = 2;
        var time = Format(sample.Time, Secondary);
        var labels = new FormattedText[sample.Rows.Length];
        var width = time.Width;
        var height = time.Height;
        for (var i = 0; i < labels.Length; i++)
        {
            var row = sample.Rows[i];
            var label = labels[i] = Format($"{row.Label}  {row.Value}", Ink);
            width = Math.Max(width, gap + label.Width);
            height += label.Height + rowGap;
        }

        width += 2 * padding;
        height += 2 * padding;
        var x = pointer.X + gap + width <= Bounds.Width ? pointer.X + gap : pointer.X - gap - width;
        var y = pointer.Y + gap + height <= Bounds.Height ? pointer.Y + gap : pointer.Y - gap - height;
        TooltipBounds = new Rect(Math.Clamp(x, 0, Math.Max(0, Bounds.Width - width)),
            Math.Clamp(y, 0, Math.Max(0, Bounds.Height - height)), width, height);

        context.DrawRectangle(Background, HoverGraph.Axis, TooltipBounds, 4, 4);
        var textOrigin = TooltipBounds.TopLeft + new Point(padding, padding);
        context.DrawText(time, textOrigin);
        textOrigin += new Point(0, time.Height + rowGap);
        for (var i = 0; i < labels.Length; i++)
        {
            var label = labels[i];
            context.DrawRectangle(sample.Rows[i].Swatch, HoverGraph.Axis,
                new Rect(textOrigin.X, textOrigin.Y + (label.Height - 8) / 2, 8, 8), 2, 2);
            context.DrawText(label, textOrigin + new Point(gap, 0));
            textOrigin += new Point(0, label.Height + rowGap);
        }
    }

    private static FormattedText Format(string text, IBrush brush) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, 12, brush);
}
