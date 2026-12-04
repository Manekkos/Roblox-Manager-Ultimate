using System.Windows;
using System.Windows.Media;

namespace RobloxManager.App.Controls;

/// <summary>Fixed-capacity numeric series that notifies the chart when a value is pushed.</summary>
public sealed class SeriesBuffer
{
    private readonly double[] _values;
    private int _start;

    public SeriesBuffer(int capacity = 60)
    {
        _values = new double[capacity];
    }

    public event EventHandler? Changed;

    public int Capacity => _values.Length;

    public int Count { get; private set; }

    public double Last => Count == 0 ? 0 : this[Count - 1];

    public double this[int index] => _values[(_start + index) % _values.Length];

    public void Push(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            value = 0;
        }

        if (Count < _values.Length)
        {
            _values[(_start + Count) % _values.Length] = value;
            Count++;
        }
        else
        {
            _values[_start] = value;
            _start = (_start + 1) % _values.Length;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void ReplaceAll(IEnumerable<double> values)
    {
        _start = 0;
        Count = 0;
        foreach (double v in values.TakeLast(_values.Length))
        {
            _values[Count++] = v;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        _start = 0;
        Count = 0;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public double Max()
    {
        double max = 0;
        for (int i = 0; i < Count; i++)
        {
            max = Math.Max(max, this[i]);
        }

        return max;
    }
}

/// <summary>Lightweight area/line chart (custom rendering, no third-party chart library).</summary>
public sealed class LineChart : FrameworkElement
{
    public static readonly DependencyProperty SeriesProperty = DependencyProperty.Register(
        nameof(Series), typeof(SeriesBuffer), typeof(LineChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnSeriesChanged));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(LineChart),
        new FrameworkPropertyMetadata(Brushes.MediumPurple, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(LineChart),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowGridProperty = DependencyProperty.Register(
        nameof(ShowGrid), typeof(bool), typeof(LineChart),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Pen GridPen = CreateGridPen();

    public SeriesBuffer? Series
    {
        get => (SeriesBuffer?)GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    public Brush Stroke
    {
        get => (Brush)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    /// <summary>Fixed Y maximum (e.g. 100 for percentages). NaN = auto-scale.</summary>
    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public bool ShowGrid
    {
        get => (bool)GetValue(ShowGridProperty);
        set => SetValue(ShowGridProperty, value);
    }

    private static Pen CreateGridPen()
    {
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)), 1) { DashStyle = new DashStyle(new double[] { 3, 4 }, 0) };
        pen.Freeze();
        return pen;
    }

    private static void OnSeriesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var chart = (LineChart)d;
        if (e.OldValue is SeriesBuffer oldSeries)
        {
            oldSeries.Changed -= chart.OnSeriesUpdated;
        }

        if (e.NewValue is SeriesBuffer newSeries)
        {
            newSeries.Changed += chart.OnSeriesUpdated;
        }
    }

    private void OnSeriesUpdated(object? sender, EventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 4 || h < 4)
        {
            return;
        }

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        if (ShowGrid)
        {
            for (int i = 1; i < 4; i++)
            {
                double y = Math.Round(h * i / 4) + 0.5;
                dc.DrawLine(GridPen, new Point(0, y), new Point(w, y));
            }
        }

        var series = Series;
        if (series is null || series.Count < 2)
        {
            return;
        }

        double max = double.IsNaN(Maximum) ? Math.Max(series.Max() * 1.15, 1) : Maximum;
        int capacity = series.Capacity;
        double step = w / (capacity - 1);
        double x0 = w - (series.Count - 1) * step;

        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var lc = line.Open())
        using (var ac = area.Open())
        {
            for (int i = 0; i < series.Count; i++)
            {
                double x = x0 + i * step;
                double y = h - Math.Clamp(series[i] / max, 0, 1) * (h - 2) - 1;
                var p = new Point(x, y);
                if (i == 0)
                {
                    lc.BeginFigure(p, false, false);
                    ac.BeginFigure(new Point(x, h), true, true);
                    ac.LineTo(p, false, false);
                }
                else
                {
                    lc.LineTo(p, true, true);
                    ac.LineTo(p, false, false);
                }
            }

            ac.LineTo(new Point(w, h), false, false);
        }

        line.Freeze();
        area.Freeze();

        var color = (Stroke as SolidColorBrush)?.Color ?? Colors.MediumPurple;
        var fill = new LinearGradientBrush(Color.FromArgb(0x55, color.R, color.G, color.B), Color.FromArgb(0x00, color.R, color.G, color.B), 90);
        fill.Freeze();
        var pen = new Pen(Stroke, 2) { LineJoin = PenLineJoin.Round };
        pen.Freeze();

        dc.DrawGeometry(fill, null, area);
        dc.DrawGeometry(null, pen, line);
    }
}
