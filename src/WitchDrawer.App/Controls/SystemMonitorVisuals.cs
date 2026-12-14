using System.Windows;
using System.Windows.Media;

namespace WitchDrawer.App.Controls;

public readonly record struct NetworkPulseSample(double DownloadLevel, double UploadLevel);

public sealed class SparklineGraph : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty =
        DependencyProperty.Register(
            nameof(Values),
            typeof(IReadOnlyList<double>),
            typeof(SparklineGraph),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SecondaryValuesProperty =
        DependencyProperty.Register(
            nameof(SecondaryValues),
            typeof(IReadOnlyList<double>),
            typeof(SparklineGraph),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeBrushProperty =
        DependencyProperty.Register(
            nameof(StrokeBrush),
            typeof(Brush),
            typeof(SparklineGraph),
            new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SecondaryStrokeBrushProperty =
        DependencyProperty.Register(
            nameof(SecondaryStrokeBrush),
            typeof(Brush),
            typeof(SparklineGraph),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeThicknessProperty =
        DependencyProperty.Register(
            nameof(StrokeThickness),
            typeof(double),
            typeof(SparklineGraph),
            new FrameworkPropertyMetadata(2.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowFillProperty =
        DependencyProperty.Register(
            nameof(ShowFill),
            typeof(bool),
            typeof(SparklineGraph),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillTopOpacityProperty =
        DependencyProperty.Register(
            nameof(FillTopOpacity),
            typeof(double),
            typeof(SparklineGraph),
            new FrameworkPropertyMetadata(0.30, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowEndDotProperty =
        DependencyProperty.Register(
            nameof(ShowEndDot),
            typeof(bool),
            typeof(SparklineGraph),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowMidGridLineProperty =
        DependencyProperty.Register(
            nameof(ShowMidGridLine),
            typeof(bool),
            typeof(SparklineGraph),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GridLineBrushProperty =
        DependencyProperty.Register(
            nameof(GridLineBrush),
            typeof(Brush),
            typeof(SparklineGraph),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PaddingTopProperty =
        DependencyProperty.Register(
            nameof(PaddingTop),
            typeof(double),
            typeof(SparklineGraph),
            new FrameworkPropertyMetadata(5.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PaddingBottomProperty =
        DependencyProperty.Register(
            nameof(PaddingBottom),
            typeof(double),
            typeof(SparklineGraph),
            new FrameworkPropertyMetadata(3.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public IReadOnlyList<double>? SecondaryValues
    {
        get => (IReadOnlyList<double>?)GetValue(SecondaryValuesProperty);
        set => SetValue(SecondaryValuesProperty, value);
    }

    public Brush? StrokeBrush
    {
        get => (Brush?)GetValue(StrokeBrushProperty);
        set => SetValue(StrokeBrushProperty, value);
    }

    public Brush? SecondaryStrokeBrush
    {
        get => (Brush?)GetValue(SecondaryStrokeBrushProperty);
        set => SetValue(SecondaryStrokeBrushProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public bool ShowFill
    {
        get => (bool)GetValue(ShowFillProperty);
        set => SetValue(ShowFillProperty, value);
    }

    public double FillTopOpacity
    {
        get => (double)GetValue(FillTopOpacityProperty);
        set => SetValue(FillTopOpacityProperty, value);
    }

    public bool ShowEndDot
    {
        get => (bool)GetValue(ShowEndDotProperty);
        set => SetValue(ShowEndDotProperty, value);
    }

    public bool ShowMidGridLine
    {
        get => (bool)GetValue(ShowMidGridLineProperty);
        set => SetValue(ShowMidGridLineProperty, value);
    }

    public Brush? GridLineBrush
    {
        get => (Brush?)GetValue(GridLineBrushProperty);
        set => SetValue(GridLineBrushProperty, value);
    }

    public double PaddingTop
    {
        get => (double)GetValue(PaddingTopProperty);
        set => SetValue(PaddingTopProperty, value);
    }

    public double PaddingBottom
    {
        get => (double)GetValue(PaddingBottomProperty);
        set => SetValue(PaddingBottomProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 2 || height <= 2)
        {
            return;
        }

        if (ShowMidGridLine && GridLineBrush is not null)
        {
            var gridPen = new Pen(GridLineBrush, 1.0)
            {
                DashStyle = new DashStyle([3.0, 4.0], 0)
            };
            gridPen.Freeze();
            var midY = Math.Round(height * 0.5) + 0.5;
            drawingContext.DrawLine(gridPen, new Point(0, midY), new Point(width, midY));
        }

        if (SecondaryValues is { Count: >= 2 } secondary && SecondaryStrokeBrush is not null)
        {
            var secondaryPoints = ComputeSeriesPoints(secondary, width, height, PaddingTop, PaddingBottom);
            var secondaryGeometry = BuildSmoothGeometry(secondaryPoints, closeToBottom: false, width, height);
            var secondaryPen = new Pen(SecondaryStrokeBrush, Math.Max(1.2, StrokeThickness * 0.75))
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            secondaryPen.Freeze();
            drawingContext.DrawGeometry(null, secondaryPen, secondaryGeometry);
        }

        if (Values is not { Count: >= 2 } primary || StrokeBrush is null)
        {
            return;
        }

        var dotMargin = ShowEndDot ? Math.Max(4.0, StrokeThickness * 2.2) : 0.0;
        var plotWidth = Math.Max(2.0, width - dotMargin);
        var points = ComputeSeriesPoints(primary, plotWidth, height, PaddingTop, PaddingBottom);

        if (ShowFill)
        {
            var baseColor = ExtractColor(StrokeBrush, Colors.DodgerBlue);
            var topAlpha = (byte)Math.Clamp(Math.Round(FillTopOpacity * 255.0), 0, 255);
            var fillBrush = new LinearGradientBrush(
                Color.FromArgb(topAlpha, baseColor.R, baseColor.G, baseColor.B),
                Color.FromArgb(0, baseColor.R, baseColor.G, baseColor.B),
                new Point(0, 0),
                new Point(0, 1));
            fillBrush.Freeze();

            var areaGeometry = BuildSmoothGeometry(points, closeToBottom: true, plotWidth, height);
            drawingContext.DrawGeometry(fillBrush, null, areaGeometry);
        }

        var lineGeometry = BuildSmoothGeometry(points, closeToBottom: false, plotWidth, height);
        var pen = new Pen(StrokeBrush, Math.Max(1.0, StrokeThickness))
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        drawingContext.DrawGeometry(null, pen, lineGeometry);

        if (ShowEndDot)
        {
            var last = points[^1];
            var baseColor = ExtractColor(StrokeBrush, Colors.DodgerBlue);
            var haloBrush = new SolidColorBrush(Color.FromArgb(68, baseColor.R, baseColor.G, baseColor.B));
            haloBrush.Freeze();
            drawingContext.DrawEllipse(haloBrush, null, last, StrokeThickness * 2.4, StrokeThickness * 2.4);
            drawingContext.DrawEllipse(StrokeBrush, null, last, StrokeThickness * 1.45, StrokeThickness * 1.45);
        }
    }

    internal static Point[] ComputeSeriesPoints(
        IReadOnlyList<double> values,
        double width,
        double height,
        double paddingTop,
        double paddingBottom)
    {
        var count = values.Count;
        var points = new Point[count];
        var usableHeight = Math.Max(1.0, height - paddingTop - paddingBottom);
        var stepX = count > 1 ? width / (count - 1) : 0.0;

        for (var i = 0; i < count; i++)
        {
            var raw = values[i];
            var clamped = double.IsFinite(raw) ? Math.Clamp(raw, 2.0, 98.0) : 2.0;
            var x = i * stepX;
            var y = paddingTop + (1.0 - clamped / 100.0) * usableHeight;
            points[i] = new Point(x, y);
        }

        return points;
    }

    private static StreamGeometry BuildSmoothGeometry(
        Point[] points,
        bool closeToBottom,
        double width,
        double height)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(points[0], isFilled: closeToBottom, isClosed: closeToBottom);
            for (var i = 1; i < points.Length; i++)
            {
                var prev = points[i - 1];
                var curr = points[i];
                var mid = new Point((prev.X + curr.X) * 0.5, (prev.Y + curr.Y) * 0.5);
                context.QuadraticBezierTo(prev, mid, isStroked: true, isSmoothJoin: true);
            }

            context.LineTo(points[^1], isStroked: true, isSmoothJoin: true);

            if (closeToBottom)
            {
                context.LineTo(new Point(width, height), isStroked: false, isSmoothJoin: false);
                context.LineTo(new Point(0, height), isStroked: false, isSmoothJoin: false);
            }
        }

        geometry.Freeze();
        return geometry;
    }

    private static Color ExtractColor(Brush brush, Color fallback)
    {
        return brush is SolidColorBrush solid ? solid.Color : fallback;
    }
}

public sealed class RadialGaugeRing : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(
            nameof(Value),
            typeof(double),
            typeof(RadialGaugeRing),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeBrushProperty =
        DependencyProperty.Register(
            nameof(StrokeBrush),
            typeof(Brush),
            typeof(RadialGaugeRing),
            new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty =
        DependencyProperty.Register(
            nameof(TrackBrush),
            typeof(Brush),
            typeof(RadialGaugeRing),
            new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TickBrushProperty =
        DependencyProperty.Register(
            nameof(TickBrush),
            typeof(Brush),
            typeof(RadialGaugeRing),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeThicknessProperty =
        DependencyProperty.Register(
            nameof(StrokeThickness),
            typeof(double),
            typeof(RadialGaugeRing),
            new FrameworkPropertyMetadata(5.5, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsFullCircleProperty =
        DependencyProperty.Register(
            nameof(IsFullCircle),
            typeof(bool),
            typeof(RadialGaugeRing),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowTicksProperty =
        DependencyProperty.Register(
            nameof(ShowTicks),
            typeof(bool),
            typeof(RadialGaugeRing),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowEndDotProperty =
        DependencyProperty.Register(
            nameof(ShowEndDot),
            typeof(bool),
            typeof(RadialGaugeRing),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public Brush? StrokeBrush
    {
        get => (Brush?)GetValue(StrokeBrushProperty);
        set => SetValue(StrokeBrushProperty, value);
    }

    public Brush? TrackBrush
    {
        get => (Brush?)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public Brush? TickBrush
    {
        get => (Brush?)GetValue(TickBrushProperty);
        set => SetValue(TickBrushProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public bool IsFullCircle
    {
        get => (bool)GetValue(IsFullCircleProperty);
        set => SetValue(IsFullCircleProperty, value);
    }

    public bool ShowTicks
    {
        get => (bool)GetValue(ShowTicksProperty);
        set => SetValue(ShowTicksProperty, value);
    }

    public bool ShowEndDot
    {
        get => (bool)GetValue(ShowEndDotProperty);
        set => SetValue(ShowEndDotProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        var thickness = Math.Max(1.5, StrokeThickness);
        var radius = (size - thickness) * 0.5 - (ShowEndDot ? 2.5 : 1.0);
        if (radius <= 2.0)
        {
            return;
        }

        var cx = ActualWidth * 0.5;
        var cy = ActualHeight * 0.5;
        var clamped = double.IsFinite(Value) ? Math.Clamp(Value, 0.0, 100.0) : 0.0;

        if (IsFullCircle)
        {
            if (TrackBrush is not null)
            {
                var trackPen = new Pen(TrackBrush, thickness);
                trackPen.Freeze();
                drawingContext.DrawEllipse(null, trackPen, new Point(cx, cy), radius, radius);
            }

            if (StrokeBrush is not null && clamped > 0.2)
            {
                var activePen = CreateRoundedPen(StrokeBrush, thickness);
                if (clamped >= 99.5)
                {
                    drawingContext.DrawEllipse(null, activePen, new Point(cx, cy), radius, radius);
                }
                else
                {
                    var sweep = clamped / 100.0 * 359.5;
                    var arc = BuildArcGeometry(cx, cy, radius, -90.0, -90.0 + sweep);
                    drawingContext.DrawGeometry(null, activePen, arc);
                }
            }

            return;
        }

        const double startDeg = 135.0;
        const double totalSweep = 270.0;

        if (ShowTicks && TickBrush is not null && radius > 10.0)
        {
            var tickRadius = radius - thickness * 1.15;
            var tickPen = new Pen(TickBrush, 1.3)
            {
                DashStyle = new DashStyle([1.4, 4.2], 0),
                StartLineCap = PenLineCap.Flat,
                EndLineCap = PenLineCap.Flat
            };
            tickPen.Freeze();
            var tickArc = BuildArcGeometry(cx, cy, tickRadius, startDeg, startDeg + totalSweep);
            drawingContext.DrawGeometry(null, tickPen, tickArc);
        }

        if (TrackBrush is not null)
        {
            var trackPen = CreateRoundedPen(TrackBrush, thickness);
            var trackArc = BuildArcGeometry(cx, cy, radius, startDeg, startDeg + totalSweep);
            drawingContext.DrawGeometry(null, trackPen, trackArc);
        }

        if (StrokeBrush is not null)
        {
            var sweep = Math.Max(0.8, clamped / 100.0 * totalSweep);
            var endDeg = startDeg + sweep;
            var activeArc = BuildArcGeometry(cx, cy, radius, startDeg, endDeg);

            if (ShowEndDot && StrokeBrush is SolidColorBrush glowSolid)
            {
                var glowColor = Color.FromArgb(46, glowSolid.Color.R, glowSolid.Color.G, glowSolid.Color.B);
                var glowBrush = new SolidColorBrush(glowColor);
                glowBrush.Freeze();
                var glowPen = CreateRoundedPen(glowBrush, thickness * 1.9);
                drawingContext.DrawGeometry(null, glowPen, activeArc);
            }

            var activePen = CreateRoundedPen(StrokeBrush, thickness);
            drawingContext.DrawGeometry(null, activePen, activeArc);

            if (ShowEndDot)
            {
                var tip = PointOnCircle(cx, cy, radius, endDeg);
                if (StrokeBrush is SolidColorBrush dotSolid)
                {
                    var haloBrush = new SolidColorBrush(
                        Color.FromArgb(74, dotSolid.Color.R, dotSolid.Color.G, dotSolid.Color.B));
                    haloBrush.Freeze();
                    drawingContext.DrawEllipse(haloBrush, null, tip, thickness * 0.92, thickness * 0.92);
                }

                drawingContext.DrawEllipse(StrokeBrush, null, tip, thickness * 0.54, thickness * 0.54);
            }
        }
    }

    internal static Point PointOnCircle(double cx, double cy, double radius, double degrees)
    {
        var radians = degrees * Math.PI / 180.0;
        return new Point(cx + radius * Math.Cos(radians), cy + radius * Math.Sin(radians));
    }

    private static Pen CreateRoundedPen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        pen.Freeze();
        return pen;
    }

    private static StreamGeometry BuildArcGeometry(
        double cx,
        double cy,
        double radius,
        double startDeg,
        double endDeg)
    {
        var span = Math.Max(0.5, endDeg - startDeg);
        var start = PointOnCircle(cx, cy, radius, startDeg);
        var end = PointOnCircle(cx, cy, radius, startDeg + span);
        var isLargeArc = span > 180.0;

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(start, isFilled: false, isClosed: false);
            context.ArcTo(
                end,
                new Size(radius, radius),
                rotationAngle: 0,
                isLargeArc: isLargeArc,
                sweepDirection: SweepDirection.Clockwise,
                isStroked: true,
                isSmoothJoin: false);
        }

        geometry.Freeze();
        return geometry;
    }
}

public sealed class SegmentedMeterBar : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(
            nameof(Value),
            typeof(double),
            typeof(SegmentedMeterBar),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SegmentCountProperty =
        DependencyProperty.Register(
            nameof(SegmentCount),
            typeof(int),
            typeof(SegmentedMeterBar),
            new FrameworkPropertyMetadata(20, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SegmentGapProperty =
        DependencyProperty.Register(
            nameof(SegmentGap),
            typeof(double),
            typeof(SegmentedMeterBar),
            new FrameworkPropertyMetadata(3.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CornerRadiusProperty =
        DependencyProperty.Register(
            nameof(CornerRadius),
            typeof(double),
            typeof(SegmentedMeterBar),
            new FrameworkPropertyMetadata(1.5, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ActiveBrushProperty =
        DependencyProperty.Register(
            nameof(ActiveBrush),
            typeof(Brush),
            typeof(SegmentedMeterBar),
            new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty WarnBrushProperty =
        DependencyProperty.Register(
            nameof(WarnBrush),
            typeof(Brush),
            typeof(SegmentedMeterBar),
            new FrameworkPropertyMetadata(Brushes.Orange, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HighBrushProperty =
        DependencyProperty.Register(
            nameof(HighBrush),
            typeof(Brush),
            typeof(SegmentedMeterBar),
            new FrameworkPropertyMetadata(Brushes.OrangeRed, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty InactiveBrushProperty =
        DependencyProperty.Register(
            nameof(InactiveBrush),
            typeof(Brush),
            typeof(SegmentedMeterBar),
            new FrameworkPropertyMetadata(Brushes.DimGray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UseThresholdZonesProperty =
        DependencyProperty.Register(
            nameof(UseThresholdZones),
            typeof(bool),
            typeof(SegmentedMeterBar),
            new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public int SegmentCount
    {
        get => (int)GetValue(SegmentCountProperty);
        set => SetValue(SegmentCountProperty, value);
    }

    public double SegmentGap
    {
        get => (double)GetValue(SegmentGapProperty);
        set => SetValue(SegmentGapProperty, value);
    }

    public double CornerRadius
    {
        get => (double)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public Brush? ActiveBrush
    {
        get => (Brush?)GetValue(ActiveBrushProperty);
        set => SetValue(ActiveBrushProperty, value);
    }

    public Brush? WarnBrush
    {
        get => (Brush?)GetValue(WarnBrushProperty);
        set => SetValue(WarnBrushProperty, value);
    }

    public Brush? HighBrush
    {
        get => (Brush?)GetValue(HighBrushProperty);
        set => SetValue(HighBrushProperty, value);
    }

    public Brush? InactiveBrush
    {
        get => (Brush?)GetValue(InactiveBrushProperty);
        set => SetValue(InactiveBrushProperty, value);
    }

    public bool UseThresholdZones
    {
        get => (bool)GetValue(UseThresholdZonesProperty);
        set => SetValue(UseThresholdZonesProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var count = SegmentCount;
        var width = ActualWidth;
        var height = ActualHeight;
        if (count <= 0 || width <= 0 || height <= 0)
        {
            return;
        }

        var gap = Math.Max(0.0, SegmentGap);
        var segWidth = (width - gap * (count - 1)) / count;
        if (segWidth <= 0.5)
        {
            return;
        }

        var lit = ComputeLitSegmentCount(Value, count);
        var radius = Math.Clamp(CornerRadius, 0.0, Math.Min(segWidth, height) * 0.5);

        for (var i = 0; i < count; i++)
        {
            Brush? brush;
            if (i >= lit)
            {
                brush = InactiveBrush;
            }
            else if (UseThresholdZones)
            {
                var ratio = (i + 1.0) / count;
                if (ratio > 0.82)
                {
                    brush = HighBrush ?? ActiveBrush;
                }
                else if (ratio > 0.68)
                {
                    brush = WarnBrush ?? ActiveBrush;
                }
                else
                {
                    brush = ActiveBrush;
                }
            }
            else
            {
                brush = ActiveBrush;
            }

            if (brush is null)
            {
                continue;
            }

            var x = i * (segWidth + gap);
            drawingContext.DrawRoundedRectangle(brush, null, new Rect(x, 0, segWidth, height), radius, radius);
        }
    }

    internal static int ComputeLitSegmentCount(double value, int segmentCount)
    {
        if (segmentCount <= 0 || !double.IsFinite(value))
        {
            return 0;
        }

        var clamped = Math.Clamp(value, 0.0, 100.0);
        return (int)Math.Round(clamped / 100.0 * segmentCount);
    }
}

public sealed class NetworkEqualizerBars : FrameworkElement
{
    public static readonly DependencyProperty SamplesProperty =
        DependencyProperty.Register(
            nameof(Samples),
            typeof(IReadOnlyList<NetworkPulseSample>),
            typeof(NetworkEqualizerBars),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DownloadBrushProperty =
        DependencyProperty.Register(
            nameof(DownloadBrush),
            typeof(Brush),
            typeof(NetworkEqualizerBars),
            new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UploadBrushProperty =
        DependencyProperty.Register(
            nameof(UploadBrush),
            typeof(Brush),
            typeof(NetworkEqualizerBars),
            new FrameworkPropertyMetadata(Brushes.MediumSeaGreen, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BarGapProperty =
        DependencyProperty.Register(
            nameof(BarGap),
            typeof(double),
            typeof(NetworkEqualizerBars),
            new FrameworkPropertyMetadata(3.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<NetworkPulseSample>? Samples
    {
        get => (IReadOnlyList<NetworkPulseSample>?)GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    public Brush? DownloadBrush
    {
        get => (Brush?)GetValue(DownloadBrushProperty);
        set => SetValue(DownloadBrushProperty, value);
    }

    public Brush? UploadBrush
    {
        get => (Brush?)GetValue(UploadBrushProperty);
        set => SetValue(UploadBrushProperty, value);
    }

    public double BarGap
    {
        get => (double)GetValue(BarGapProperty);
        set => SetValue(BarGapProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var samples = Samples;
        var width = ActualWidth;
        var height = ActualHeight;
        if (samples is null || samples.Count == 0 || width <= 0 || height <= 0)
        {
            return;
        }

        var count = samples.Count;
        var gap = Math.Max(0.0, BarGap);
        var barWidth = (width - gap * (count - 1)) / count;
        if (barWidth <= 0.5)
        {
            return;
        }

        var radius = barWidth * 0.5;
        for (var i = 0; i < count; i++)
        {
            var sample = samples[i];
            var isUpload = i % 3 == 2;
            var level = isUpload ? sample.UploadLevel : sample.DownloadLevel;
            var clamped = double.IsFinite(level) ? Math.Clamp(level, 0.0, 1.0) : 0.0;
            var barHeight = Math.Max(3.0, clamped * height);
            var baseBrush = isUpload ? UploadBrush : DownloadBrush;
            if (baseBrush is null)
            {
                continue;
            }

            var opacity = 0.36 + 0.64 * ((i + 1.0) / count);
            Brush drawBrush = baseBrush;
            if (baseBrush is SolidColorBrush solid)
            {
                var alpha = (byte)Math.Clamp(Math.Round(solid.Color.A * opacity), 0, 255);
                var faded = new SolidColorBrush(Color.FromArgb(alpha, solid.Color.R, solid.Color.G, solid.Color.B));
                faded.Freeze();
                drawBrush = faded;
            }

            var x = i * (barWidth + gap);
            var y = height - barHeight;
            drawingContext.DrawRoundedRectangle(drawBrush, null, new Rect(x, y, barWidth, barHeight), radius, radius);
        }
    }
}

public sealed class LiquidFillBackdrop : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(
            nameof(Value),
            typeof(double),
            typeof(LiquidFillBackdrop),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillBrushProperty =
        DependencyProperty.Register(
            nameof(FillBrush),
            typeof(Brush),
            typeof(LiquidFillBackdrop),
            new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CornerRadiusProperty =
        DependencyProperty.Register(
            nameof(CornerRadius),
            typeof(double),
            typeof(LiquidFillBackdrop),
            new FrameworkPropertyMetadata(7.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public Brush? FillBrush
    {
        get => (Brush?)GetValue(FillBrushProperty);
        set => SetValue(FillBrushProperty, value);
    }

    public double CornerRadius
    {
        get => (double)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0 || FillBrush is null)
        {
            return;
        }

        var clamped = double.IsFinite(Value) ? Math.Clamp(Value, 0.0, 100.0) : 0.0;
        var fillWidth = width * (clamped / 100.0);
        if (fillWidth <= 0.5)
        {
            return;
        }

        var radius = Math.Clamp(CornerRadius, 0.0, Math.Min(fillWidth, height) * 0.5);
        drawingContext.DrawRoundedRectangle(FillBrush, null, new Rect(0, 0, fillWidth, height), radius, radius);
    }
}
