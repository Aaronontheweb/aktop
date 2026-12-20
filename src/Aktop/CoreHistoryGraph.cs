using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Aktop.Actors;
using Aktop.Readers;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Aktop;

internal enum CoreView { Graphs, HeatMap, Folded }

internal sealed class CoreHistoryGraph : HoverGraph
{
    private const int Columns = 120;
    internal const int Gutter = 48;
    internal const int Gap = 12;

    private static readonly IBrush Panel = HistoryGraph.Brush("#10232b");
    private static readonly IBrush Secondary = HistoryGraph.Brush("#a9bec5");
    private static readonly IBrush Dim = HistoryGraph.Brush("#56737e");
    private static readonly int MissingPixel = Pixel(Color.Parse("#10232b"));
    private static readonly IBrush LaneSwatch = HistoryGraph.Brush("#e8663f");
    private static readonly Typeface Font = new(MainWindow.Archivo);
    private static readonly Color[] Ramp = BuildRamp();
    private static readonly IBrush[] Heat = Ramp.Select(color => new SolidColorBrush(color)).ToArray();

    private ImmutableArray<CpuPoint> _history = [];
    private ImmutableArray<CoreUsage> _cores = [];
    private CpuTemperatures _temperatures = CpuTemperatures.Unavailable;
    private CoreRow[] _rows = [];
    private double[,] _samples = new double[0, 0];
    private WriteableBitmap? _bitmap;
    private long _now;
    private int _rowHeight;
    private int _budget;
    private bool _narrow;
    private double _nowWidth;

    public CoreHistoryGraph() => RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.None);

    // Avalonia subscribes the brush to its stops, so keep both local to this graph.
    internal LinearGradientBrush LaneFill { get; } = new()
    {
        EndPoint = new RelativePoint(0, 0, RelativeUnit.Absolute),
        GradientStops =
        [
            new(Color.Parse("#3a2a33"), 0), new(Color.Parse("#6f3439"), .2),
            new(Color.Parse("#b5453b"), .45), new(Color.Parse("#e8663f"), .68),
            new(Color.Parse("#ffab73"), .86), new(Color.Parse("#ffe9cb"), 1)
        ]
    };

    internal CoreView Mode { get; private set; }
    internal int Fold { get; private set; } = 1;
    internal string FoldText => Mode switch
    {
        CoreView.Graphs => "",
        CoreView.HeatMap => "One row for each logical core",
        CoreView.Folded => $"Each row is {Fold} logical cores and shows the busiest",
        _ => ""
    };

    public void Configure(int budget, bool narrow, double nowWidth)
    {
        _narrow = narrow;
        _nowWidth = nowWidth;
        if (_budget != budget)
        {
            _budget = budget;
            Rebuild();
        }
        else
        {
            RefreshHover();
        }
        InvalidateVisual();
    }

    public void SetHistory(DashboardFrame frame)
    {
        var cores = frame.Cpu?.Cores ?? [];
        if (_history == frame.CpuHistory && _cores == cores)
            return;

        _cores = cores;
        _history = frame.CpuHistory;
        _now = frame.Timestamp;
        Rebuild();
    }

    public void SetTemperatures(CpuTemperatures temperatures)
    {
        _temperatures = temperatures;
        InvalidateVisual();
    }

    private void Rebuild()
    {
        // Windows supplies processor group identifiers. Other readers supply flat logical IDs.
        var groups = new List<(int Start, int Count)>();
        for (var start = 0; start < _cores.Length;)
        {
            var group = Group(_cores[start].Id);
            var end = start + 1;
            while (end < _cores.Length && Group(_cores[end].Id) == group)
                end++;
            groups.Add((start, end - start));
            start = end;
        }

        Fold = 1;
        var gaps = Math.Max(0, groups.Count - 1) * 6;
        var budget = Math.Max(_budget, gaps + groups.Count * 2);
        int rows;
        do
        {
            rows = groups.Sum(group => (group.Count + Fold - 1) / Fold);
            if (rows == 0 || (budget - gaps) / rows >= 2)
                break;
            Fold *= 2;
        } while (true);

        var rowHeight = rows == 0 ? 0 : Math.Min(34, (budget - gaps) / rows);
        if (_rowHeight != rowHeight)
        {
            _rowHeight = rowHeight;
            LaneFill.StartPoint = new RelativePoint(0, Math.Max(0, _rowHeight - 2), RelativeUnit.Absolute);
        }
        Mode = _rowHeight >= 14 ? CoreView.Graphs : Fold > 1 ? CoreView.Folded : CoreView.HeatMap;
        var y = 0;
        var coreRows = new List<CoreRow>(rows);
        foreach (var (start, count) in groups)
        {
            for (var i = 0; i < count; i += Fold)
                coreRows.Add(new(y + i / Fold * _rowHeight, start + i, Math.Min(Fold, count - i)));
            y += (count + Fold - 1) / Fold * _rowHeight + 6;
        }
        _rows = [.. coreRows];
        Height = Math.Max(0, y - 6);
        BuildSamples();
        RefreshHover();
        InvalidateVisual();
    }

    private void BuildSamples()
    {
        _bitmap?.Dispose();
        _bitmap = null;
        _samples = new double[_rows.Length, Columns];
        if (_rows.Length == 0 || _history.IsEmpty)
            return;

        var indices = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < _cores.Length; i++)
            indices.Add(_cores[i].Id, i);

        var values = new double[_history.Length, _cores.Length];
        for (var i = 0; i < _history.Length; i++)
        {
            foreach (var core in _history[i].Usage.Cores)
            {
                if (indices.TryGetValue(core.Id, out var index))
                    values[i, index] = (core.Percent ?? -1) + 1;
            }
        }

        var sample = -1;
        for (var column = 0; column < Columns; column++)
        {
            var target = _now - (Columns - 1 - column) * (Stopwatch.Frequency / 2);
            while (sample + 1 < _history.Length && _history[sample + 1].Timestamp <= target)
                sample++;

            if (sample < 0 || Stopwatch.GetElapsedTime(_history[sample].Timestamp, target) > _history[sample].Usage.SampleInterval * 1.8)
                continue;
            for (var row = 0; row < _rows.Length; row++)
            {
                var lane = _rows[row];
                for (var i = lane.Start; i < lane.Start + lane.Count; i++)
                    _samples[row, column] = Math.Max(_samples[row, column], values[sample, i]);
            }
        }
    }

    private Rect Plot => new(Gutter, 0, Math.Max(0, Bounds.Width - Gutter - _nowWidth), Height);

    protected override void DrawHistory(DrawingContext context)
    {
        var field = Plot;
        if (field.Width <= 0 || _rows.Length == 0)
            return;

        var nowX = field.Right + Gap;
        var graphs = Mode == CoreView.Graphs;
        context.DrawRectangle(Brushes.Transparent, null, field);
        if (!graphs && !_history.IsEmpty)
        {
            _bitmap ??= MakeHeatMap();
            context.DrawImage(_bitmap, new Rect(0, 0, Columns, Height), field);
        }

        var labelStep = 4;
        while (labelStep * _rowHeight < 22)
            labelStep *= 2;
        var temperatureWidth = graphs || !_temperatures.Cores.IsEmpty ? 47 : 0;
        var labelEveryCore = graphs || temperatureWidth > 0 && _rowHeight >= 11;
        var labelSize = graphs || _rowHeight < 11 ? 12 : 10;
        for (var i = 0; i < _rows.Length; i++)
        {
            var row = _rows[i];
            var value = Current(row);
            var brush = Heat[HeatIndex(Math.Max(40, value ?? 0))];
            var h = graphs ? _rowHeight - 2 : _rowHeight;
            if (graphs)
                DrawLane(context, i, field, row.Y, h);
            if (labelEveryCore || i % labelStep == 0)
                DrawLabel(context, DisplayId(row.Start), Gutter - 12, row.Y + h / 2d, Dim, labelSize);

            var labelWidth = graphs && !_narrow ? 42 : 0;
            var barWidth = _nowWidth - Gap - labelWidth - temperatureWidth;
            var barHeight = graphs ? Math.Min(12, h - 4) : h - (h > 3 ? 1 : 0);
            var bar = new Rect(nowX, row.Y + (h - barHeight) / 2d, barWidth, barHeight);
            context.DrawRectangle(Panel, null, bar);
            if (value is > 0)
                context.DrawRectangle(brush, null, bar.WithWidth(barWidth * Math.Clamp(value.Value / 100, 0, 1)));
            if (labelWidth > 0)
                DrawLabel(context, Display.Percent(value), Bounds.Width - temperatureWidth, row.Y + h / 2d, Secondary, labelSize);
            if (temperatureWidth > 0 && (labelEveryCore || i % labelStep == 0))
                DrawLabel(context, TemperatureLabel(i), Bounds.Width, row.Y + h / 2d, Secondary, labelSize);
        }
    }

    private void DrawLane(DrawingContext context, int i, Rect field, int y, int h)
    {
        context.DrawRectangle(Panel, null, new Rect(field.X, y, field.Width, h));
        using var transform = context.PushTransform(Matrix.CreateTranslation(field.X, y));
        Span<Point> points = stackalloc Point[Columns];
        var length = 0;
        for (var column = 0; column < Columns; column++)
        {
            var sample = _samples[i, column];
            if (sample == 0)
            {
                HistoryGraph.DrawArea(context, points[..length], h, LaneFill);
                length = 0;
                continue;
            }
            points[length++] = new Point(field.Width * column / (Columns - 1),
                h * (1 - Math.Clamp((sample - 1) / 100, 0, 1)));
        }
        HistoryGraph.DrawArea(context, points[..length], h, LaneFill);
    }

    private WriteableBitmap MakeHeatMap()
    {
        var height = (int)Height;
        var bitmap = new WriteableBitmap(new PixelSize(Columns, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var framebuffer = bitmap.Lock();
        var pixels = new int[Columns * height];
        Array.Fill(pixels, Pixel(Color.Parse("#0b1a20")));
        for (var i = 0; i < _rows.Length; i++)
        {
            for (var column = 0; column < Columns; column++)
            {
                var sample = _samples[i, column];
                var pixel = sample == 0 ? MissingPixel : Pixel(Ramp[HeatIndex(sample - 1)]);
                for (var y = _rows[i].Y; y < _rows[i].Y + _rowHeight; y++)
                    pixels[y * Columns + column] = pixel;
            }
        }
        for (var y = 0; y < height; y++)
            Marshal.Copy(pixels, y * Columns, IntPtr.Add(framebuffer.Address, y * framebuffer.RowBytes), Columns);
        return bitmap;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _bitmap?.Dispose();
        _bitmap = null;
        base.OnDetachedFromVisualTree(e);
    }

    protected override HoverSample? FindSample(Point pointer, TimeSpan? age)
    {
        var plot = Plot;
        if (plot.Width < 1 || _rows.Length == 0 || !plot.Contains(pointer))
            return null;

        var rowIndex = 0;
        while (rowIndex + 1 < _rows.Length && _rows[rowIndex + 1].Y <= pointer.Y)
            rowIndex++;
        var row = _rows[rowIndex];
        if (pointer.Y >= row.Y + _rowHeight)
            return null;

        var name = row.Count == 1 ? $"Core {DisplayId(row.Start)}" :
            $"Cores {DisplayId(row.Start)} to {DisplayId(row.Start + row.Count - 1)}";
        if (Mode == CoreView.Graphs)
        {
            var target = age ?? AgeAt(pointer, plot);
            var index = Nearest(_history, static p => p.Timestamp, _now, target);
            var time = index >= 0 ? Stopwatch.GetElapsedTime(_history[index].Timestamp, _now) : target;
            var percent = index >= 0
                ? _history[index].Usage.Cores.FirstOrDefault(core => core.Id == _cores[row.Start].Id).Percent
                : null;
            var x = plot.Left + plot.Width * (1 - time / DashboardState.HistoryLength);
            return new(plot, x, time, [new(name, Display.Percent(percent), LaneSwatch)]);
        }

        // The bitmap stretches each column into a cell, so select the cell containing the pointer.
        var column = age is { } offset ? Columns - 1 - (int)Math.Round(offset.TotalSeconds * 2) :
            (int)((pointer.X - plot.Left) * Columns / plot.Width);
        column = Math.Clamp(column, 0, Columns - 1);
        var value = _samples[rowIndex, column];
        var cellTime = TimeSpan.FromSeconds((Columns - 1 - column) / 2d);
        var midpoint = plot.Left + plot.Width * (column + .5) / Columns;
        return new(plot, midpoint, cellTime,
            [new(name, Display.Percent(value == 0 ? null : value - 1), value == 0 ? Panel : Heat[HeatIndex(value - 1)])]);
    }

    private double? Current(CoreRow row)
    {
        double? value = null;
        for (var i = row.Start; i < row.Start + row.Count; i++)
            if (_cores[i].Percent is { } percent)
                value = Math.Max(value ?? 0, percent);
        return value;
    }

    internal string TemperatureLabel(int index)
    {
        var row = _rows[index];
        double? peak = null;
        for (var i = row.Start; i < row.Start + row.Count; i++)
            if (_temperatures.Cores.TryGetValue(_cores[i].Id, out var celsius))
                peak = Math.Max(peak ?? celsius, celsius);
        return Display.Celsius(peak);
    }

    private string DisplayId(int i) => _cores[i].Id.StartsWith("cpu", StringComparison.Ordinal) ? _cores[i].Id[3..] : _cores[i].Id;
    private static string Group(string id) => id.IndexOf(':') is >= 0 and var separator ? id[..separator] : "";
    private static int HeatIndex(double value) => (int)Math.Clamp(Math.Round(value), 0, 100);
    private static int Pixel(Color color) => unchecked((int)0xff000000) | color.R << 16 | color.G << 8 | color.B;

    private static void DrawLabel(DrawingContext context, string text, double x, double y, IBrush brush, int fontSize)
    {
        var label = Format(text, brush, fontSize);
        context.DrawText(label, new Point(x - label.Width, y - label.Height / 2));
    }

    private static FormattedText Format(string text, IBrush brush, int fontSize = 12) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, fontSize, brush);

    private static Color[] BuildRamp()
    {
        (int At, Color Color)[] stops =
        [
            (0, Color.Parse("#15292f")), (15, Color.Parse("#57303a")), (40, Color.Parse("#a5403a")),
            (65, Color.Parse("#e8663f")), (85, Color.Parse("#ffab73")), (100, Color.Parse("#ffe9cb"))
        ];
        var ramp = new Color[101];
        for (int i = 0, j = 1; i < ramp.Length; i++)
        {
            if (i > stops[j].At)
                j++;
            var (start, a) = stops[j - 1];
            var (end, b) = stops[j];
            var t = (i - start) / (double)(end - start);
            ramp[i] = Color.FromRgb(Mix(a.R, b.R, t), Mix(a.G, b.G, t), Mix(a.B, b.B, t));
        }
        return ramp;
    }

    private static byte Mix(byte a, byte b, double t) => (byte)Math.Round(a + (b - a) * t);
    private readonly record struct CoreRow(int Y, int Start, int Count);
}
