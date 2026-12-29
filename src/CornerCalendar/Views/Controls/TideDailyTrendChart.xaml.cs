using CornerCalendar.Core.Models;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ShapePath = System.Windows.Shapes.Path;

namespace CornerCalendar.Views.Controls;

public partial class TideDailyTrendChart : UserControl
{
    private const double LeftPadding = 40;
    private const double RightPadding = 42;
    private const double TopPadding = 10;
    private const double BottomPadding = 24;
    private const int MaxDays = 12;
    private const double MarkerRadius = 2.5;
    private const double HoverMarkerRadius = 4;

    private IReadOnlyList<TideDaySummary> _days = Array.Empty<TideDaySummary>();
    private Point?[] _highPoints = Array.Empty<Point?>();
    private Point?[] _lowPoints = Array.Empty<Point?>();
    private bool _hasChart;
    private double _plotLeft;
    private double _plotRight;
    private double _plotTop;
    private double _plotBottom;
    private Line? _hoverLine;
    private Ellipse? _hoverHighMarker;
    private Ellipse? _hoverLowMarker;
    private Border? _hoverCard;
    private TextBlock? _hoverDayText;
    private Run? _hoverHighRun;
    private Run? _hoverLowRun;

    public TideDailyTrendChart()
    {
        InitializeComponent();
    }

    public void SetDays(IReadOnlyList<TideDaySummary>? days)
    {
        _days = (days ?? Array.Empty<TideDaySummary>())
            .OrderBy(day => day.Date)
            .Take(MaxDays)
            .ToArray();
        Redraw();
    }

    private void OnChartCanvasSizeChanged(object sender, SizeChangedEventArgs e)
    {
        Redraw();
    }

    private void OnChartMouseMove(object sender, MouseEventArgs e)
    {
        UpdateHoverAt(e.GetPosition(ChartCanvas));
    }

    private void OnChartMouseLeave(object sender, MouseEventArgs e)
    {
        HideHover();
    }

    private void UpdateHoverAt(Point position)
    {
        if (!_hasChart
            || _days.Count < 2
            || _hoverLine is null
            || _hoverHighMarker is null
            || _hoverLowMarker is null
            || _hoverCard is null
            || _hoverDayText is null
            || _hoverHighRun is null
            || _hoverLowRun is null)
        {
            HideHover();
            return;
        }

        if (position.X < _plotLeft || position.X > _plotRight
            || position.Y < _plotTop || position.Y > _plotBottom)
        {
            HideHover();
            return;
        }

        int nearestIndex = 0;
        double bestDistance = double.MaxValue;
        double plotWidth = _plotRight - _plotLeft;
        for (int index = 0; index < _days.Count; index++)
        {
            double indexX = _plotLeft + plotWidth * index / (_days.Count - 1);
            double distance = Math.Abs(indexX - position.X);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                nearestIndex = index;
            }
        }

        double x = _plotLeft + plotWidth * nearestIndex / (_days.Count - 1);
        TideDaySummary day = _days[nearestIndex];
        bool isExpired = day.Date.Date < DateTime.Today;
        Point? highPoint = _highPoints[nearestIndex];
        Point? lowPoint = _lowPoints[nearestIndex];

        _hoverLine.X1 = x;
        _hoverLine.X2 = x;
        if (highPoint is Point high)
        {
            Canvas.SetLeft(_hoverHighMarker, high.X - HoverMarkerRadius);
            Canvas.SetTop(_hoverHighMarker, high.Y - HoverMarkerRadius);
            _hoverHighMarker.SetResourceReference(
                Shape.FillProperty,
                isExpired
                    ? "TextSecondaryBrush"
                    : TideChartThresholds.ResolveBrushKeyForHeight(day.High?.Height ?? double.NaN, "WeatherWarmBrush"));
            _hoverHighMarker.Visibility = Visibility.Visible;
        }
        else
        {
            _hoverHighMarker.Visibility = Visibility.Collapsed;
        }

        if (lowPoint is Point low)
        {
            Canvas.SetLeft(_hoverLowMarker, low.X - HoverMarkerRadius);
            Canvas.SetTop(_hoverLowMarker, low.Y - HoverMarkerRadius);
            _hoverLowMarker.SetResourceReference(
                Shape.FillProperty,
                isExpired
                    ? "TextSecondaryBrush"
                    : TideChartThresholds.ResolveBrushKeyForHeight(day.Low?.Height ?? double.NaN, "WeatherColdBrush"));
            _hoverLowMarker.Visibility = Visibility.Visible;
        }
        else
        {
            _hoverLowMarker.Visibility = Visibility.Collapsed;
        }

        _hoverDayText.Text = FormatHoverDay(day.Date);
        _hoverHighRun.Text = FormatExtremeHover(day.High);
        _hoverLowRun.Text = FormatExtremeHover(day.Low);

        _hoverCard.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size cardSize = _hoverCard.DesiredSize;
        double maxLeft = Math.Max(2, ChartCanvas.ActualWidth - cardSize.Width - 2);
        double cardLeft = Math.Clamp(x - cardSize.Width / 2, 2, maxLeft);
        double anchorY = Math.Min(
            highPoint?.Y ?? double.MaxValue,
            lowPoint?.Y ?? double.MaxValue);
        if (anchorY == double.MaxValue)
            anchorY = _plotTop;
        double cardTop = anchorY - cardSize.Height - 8;
        if (cardTop < 2)
            cardTop = anchorY + 8;
        double maxTop = Math.Max(2, ChartCanvas.ActualHeight - cardSize.Height - 2);
        cardTop = Math.Clamp(cardTop, 2, maxTop);
        Canvas.SetLeft(_hoverCard, cardLeft);
        Canvas.SetTop(_hoverCard, cardTop);

        _hoverLine.Visibility = Visibility.Visible;
        _hoverCard.Visibility = Visibility.Visible;
    }

    private void HideHover()
    {
        if (_hoverLine is not null)
            _hoverLine.Visibility = Visibility.Collapsed;
        if (_hoverHighMarker is not null)
            _hoverHighMarker.Visibility = Visibility.Collapsed;
        if (_hoverLowMarker is not null)
            _hoverLowMarker.Visibility = Visibility.Collapsed;
        if (_hoverCard is not null)
            _hoverCard.Visibility = Visibility.Collapsed;
    }

    private void Redraw()
    {
        ChartCanvas.Children.Clear();
        ResetHoverElements();
        _hasChart = false;
        _highPoints = Array.Empty<Point?>();
        _lowPoints = Array.Empty<Point?>();

        if (_days.Count < 2)
        {
            EmptyText.Visibility = Visibility.Visible;
            return;
        }

        List<double> heights = new();
        foreach (TideDaySummary day in _days)
        {
            if (day.High != null)
                heights.Add(day.High.Height);
            if (day.Low != null)
                heights.Add(day.Low.Height);
        }

        if (heights.Count == 0)
        {
            EmptyText.Visibility = Visibility.Visible;
            return;
        }

        EmptyText.Visibility = Visibility.Collapsed;
        double width = ChartCanvas.ActualWidth;
        double height = ChartCanvas.ActualHeight;
        if (width <= 0 || height <= 0)
            return;

        double plotLeft = LeftPadding;
        double plotRight = width - RightPadding;
        double plotTop = TopPadding;
        double plotBottom = height - BottomPadding;
        double plotWidth = plotRight - plotLeft;
        double plotHeight = plotBottom - plotTop;
        if (plotWidth <= 1 || plotHeight <= 1)
            return;

        _plotLeft = plotLeft;
        _plotRight = plotRight;
        _plotTop = plotTop;
        _plotBottom = plotBottom;

        double minValue = heights.Min();
        double maxValue = heights.Max();
        double span = maxValue - minValue;
        double padding = Math.Max(0.1, span * 0.12);
        double axisMin = Math.Floor((minValue - padding) * 10) / 10;
        double axisMax = Math.Ceiling((maxValue + padding) * 10) / 10;
        axisMin = Math.Min(axisMin, 0);
        if (axisMax - axisMin < 0.5)
            axisMax = axisMin + 0.5;
        double axisSpan = axisMax - axisMin;

        double MapX(int index) => plotLeft + plotWidth * index / (_days.Count - 1);
        double MapY(double value) => plotBottom - (value - axisMin) / axisSpan * plotHeight;

        TideChartThresholds.DrawZones(
            ChartCanvas,
            plotLeft,
            plotRight,
            plotTop,
            plotBottom,
            axisMin,
            axisMax,
            MapY);

        for (int step = 0; step <= 2; step++)
        {
            double y = plotTop + plotHeight * step / 2;
            double value = axisMax - axisSpan * step / 2;
            Line gridLine = new()
            {
                X1 = plotLeft,
                Y1 = y,
                X2 = plotRight,
                Y2 = y,
                StrokeThickness = 1
            };
            gridLine.SetResourceReference(Shape.StrokeProperty, "SeparatorBrush");
            ChartCanvas.Children.Add(gridLine);

            TextBlock valueLabel = CreateAxisLabel(FormatAxisHeight(value));
            valueLabel.TextAlignment = TextAlignment.Right;
            valueLabel.Width = Math.Max(0, plotLeft - 8);
            ChartCanvas.Children.Add(valueLabel);
            valueLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(valueLabel, 0);
            Canvas.SetTop(valueLabel, y - valueLabel.DesiredSize.Height / 2);
        }

        TideChartThresholds.DrawLines(
            ChartCanvas,
            plotLeft,
            plotRight,
            plotTop,
            plotBottom,
            MapY);

        int todayIndex = -1;
        for (int index = 0; index < _days.Count; index++)
        {
            if (_days[index].Date.Date == DateTime.Today)
            {
                todayIndex = index;
                break;
            }
        }

        if (todayIndex >= 0)
        {
            double todayX = MapX(todayIndex);
            Line todayLine = new()
            {
                X1 = todayX,
                Y1 = plotTop,
                X2 = todayX,
                Y2 = plotBottom,
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 2, 3 }
            };
            todayLine.SetResourceReference(Shape.StrokeProperty, "TodayAccentBrush");
            ChartCanvas.Children.Add(todayLine);
        }

        for (int index = 0; index < _days.Count; index++)
        {
            DateTime date = _days[index].Date.Date;
            TextBlock dayLabel = CreateAxisLabel(FormatDayLabel(date));
            if (date == DateTime.Today)
                dayLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            else if (date < DateTime.Today)
                dayLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextDisabledBrush");
            ChartCanvas.Children.Add(dayLabel);
            dayLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double left = Math.Clamp(
                MapX(index) - dayLabel.DesiredSize.Width / 2,
                2,
                Math.Max(2, width - dayLabel.DesiredSize.Width - 2));
            Canvas.SetLeft(dayLabel, left);
            Canvas.SetTop(dayLabel, plotBottom + 5);
        }

        Point?[] highPoints = new Point?[_days.Count];
        Point?[] lowPoints = new Point?[_days.Count];
        bool[] expired = new bool[_days.Count];
        for (int index = 0; index < _days.Count; index++)
        {
            DateTime date = _days[index].Date.Date;
            double x = MapX(index);
            expired[index] = date < DateTime.Today;
            if (_days[index].High is TideExtreme high)
                highPoints[index] = new Point(x, MapY(high.Height));
            if (_days[index].Low is TideExtreme low)
                lowPoints[index] = new Point(x, MapY(low.Height));
        }

        _highPoints = highPoints;
        _lowPoints = lowPoints;
        AddCurve(highPoints, "WeatherWarmBrush", expired, MapY, width, height);
        AddCurve(lowPoints, "WeatherColdBrush", expired, MapY, width, height);

        for (int index = 0; index < _days.Count; index++)
        {
            if (highPoints[index] is Point highPoint)
            {
                AddMarker(
                    highPoint,
                    expired[index]
                        ? "TextSecondaryBrush"
                        : TideChartThresholds.ResolveBrushKeyForHeight(
                            _days[index].High?.Height ?? double.NaN,
                            "WeatherWarmBrush"));
            }

            if (lowPoints[index] is Point lowPoint)
            {
                AddMarker(
                    lowPoint,
                    expired[index]
                        ? "TextSecondaryBrush"
                        : TideChartThresholds.ResolveBrushKeyForHeight(
                            _days[index].Low?.Height ?? double.NaN,
                            "WeatherColdBrush"));
            }
        }

        CreateHoverOverlay(plotTop, plotBottom);
        _hasChart = true;
    }

    private void ResetHoverElements()
    {
        _hoverLine = null;
        _hoverHighMarker = null;
        _hoverLowMarker = null;
        _hoverCard = null;
        _hoverDayText = null;
        _hoverHighRun = null;
        _hoverLowRun = null;
    }

    private void CreateHoverOverlay(double plotTop, double plotBottom)
    {
        Line hoverLine = new()
        {
            Y1 = plotTop,
            Y2 = plotBottom,
            StrokeThickness = 1,
            Opacity = 0.75,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        hoverLine.SetResourceReference(Shape.StrokeProperty, "TextSecondaryBrush");
        ChartCanvas.Children.Add(hoverLine);
        _hoverLine = hoverLine;

        Ellipse highMarker = CreateHoverMarker("WeatherWarmBrush");
        ChartCanvas.Children.Add(highMarker);
        _hoverHighMarker = highMarker;

        Ellipse lowMarker = CreateHoverMarker("WeatherColdBrush");
        ChartCanvas.Children.Add(lowMarker);
        _hoverLowMarker = lowMarker;

        Border card = new()
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 4, 7, 5),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        StackPanel content = new();
        TextBlock dayText = new();
        dayText.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeCaption");
        dayText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        content.Children.Add(dayText);
        _hoverDayText = dayText;

        TextBlock valueText = new() { Margin = new Thickness(0, 1, 0, 0) };
        valueText.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeFootnote");
        valueText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        Run highLabel = new("满潮 ");
        highLabel.SetResourceReference(TextElement.ForegroundProperty, "TextSecondaryBrush");
        valueText.Inlines.Add(highLabel);
        Run highValue = new();
        highValue.SetResourceReference(TextElement.ForegroundProperty, "WeatherWarmBrush");
        valueText.Inlines.Add(highValue);
        _hoverHighRun = highValue;

        Run separator = new("  ·  干潮 ");
        separator.SetResourceReference(TextElement.ForegroundProperty, "TextSecondaryBrush");
        valueText.Inlines.Add(separator);
        Run lowValue = new();
        lowValue.SetResourceReference(TextElement.ForegroundProperty, "WeatherColdBrush");
        valueText.Inlines.Add(lowValue);
        _hoverLowRun = lowValue;

        content.Children.Add(valueText);
        card.Child = content;
        ChartCanvas.Children.Add(card);
        _hoverCard = card;
    }

    private static Ellipse CreateHoverMarker(string brushKey)
    {
        Ellipse marker = new()
        {
            Width = HoverMarkerRadius * 2,
            Height = HoverMarkerRadius * 2,
            StrokeThickness = 1.5,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        marker.SetResourceReference(Shape.FillProperty, brushKey);
        marker.SetResourceReference(Shape.StrokeProperty, "BackgroundBrush");
        return marker;
    }

    private static TextBlock CreateAxisLabel(string text)
    {
        TextBlock label = new() { Text = text };
        label.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeCaption");
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        return label;
    }

    private static string FormatAxisHeight(double value)
        => $"{value.ToString("0.0", CultureInfo.InvariantCulture)}m";

    private static string FormatExtremeHover(TideExtreme? extreme)
    {
        if (extreme == null)
            return "--";
        string time = extreme.Time.ToString("HH:mm", CultureInfo.InvariantCulture);
        string height = extreme.Height.ToString("F2", CultureInfo.InvariantCulture);
        return $"{time} · {height} m";
    }

    private static string FormatDayLabel(DateTime date)
    {
        DateTime today = DateTime.Today;
        if (date == today)
            return "今天";
        if (date == today.AddDays(1))
            return "明天";
        return date.ToString("M/d", CultureInfo.InvariantCulture);
    }

    private static string FormatHoverDay(DateTime date)
    {
        DateTime today = DateTime.Today;
        string dayLabel = date == today
            ? "今天"
            : date == today.AddDays(1)
                ? "明天"
                : date.ToString("M/d", CultureInfo.InvariantCulture);
        string expiredLabel = date < today ? "（已过期）" : string.Empty;
        return $"{dayLabel} {GetWeekday(date)}{expiredLabel}";
    }

    private static string GetWeekday(DateTime date) => date.DayOfWeek switch
    {
        DayOfWeek.Sunday => "周日",
        DayOfWeek.Monday => "周一",
        DayOfWeek.Tuesday => "周二",
        DayOfWeek.Wednesday => "周三",
        DayOfWeek.Thursday => "周四",
        DayOfWeek.Friday => "周五",
        _ => "周六"
    };

    private void AddCurve(
        Point?[] points,
        string brushKey,
        bool[] expired,
        Func<double, double> mapY,
        double canvasWidth,
        double canvasHeight)
    {
        int index = 0;
        while (index < points.Length)
        {
            while (index < points.Length && points[index] is null)
                index++;

            int start = index;
            while (index < points.Length && points[index] is not null)
                index++;

            int end = index - 1;
            if (end - start < 1)
                continue;

            int firstCurrent = start;
            while (firstCurrent <= end && expired[firstCurrent])
                firstCurrent++;

            if (firstCurrent > start)
            {
                int pastEnd = Math.Min(firstCurrent, end);
                if (pastEnd - start >= 1)
                {
                    AddCurveSegment(
                        points,
                        start,
                        pastEnd,
                        brushKey,
                        expiredStyle: true,
                        mapY,
                        canvasWidth,
                        canvasHeight);
                }
            }

            if (firstCurrent <= end && end - firstCurrent >= 1)
            {
                AddCurveSegment(
                    points,
                    firstCurrent,
                    end,
                    brushKey,
                    expiredStyle: false,
                    mapY,
                    canvasWidth,
                    canvasHeight);
            }
        }
    }

    private void AddCurveSegment(
        Point?[] points,
        int start,
        int end,
        string brushKey,
        bool expiredStyle,
        Func<double, double> mapY,
        double canvasWidth,
        double canvasHeight)
    {
        int count = end - start + 1;
        Point[] segment = new Point[count];
        for (int index = 0; index < count; index++)
            segment[index] = points[start + index]!.Value;

        Point[] control1 = new Point[count - 1];
        Point[] control2 = new Point[count - 1];
        for (int index = 0; index < count - 1; index++)
        {
            Point previous = index == 0 ? segment[index] : segment[index - 1];
            Point current = segment[index];
            Point next = segment[index + 1];
            Point following = index + 2 < count ? segment[index + 2] : next;
            control1[index] = new Point(
                current.X + (next.X - previous.X) / 6,
                Math.Clamp(current.Y + (next.Y - previous.Y) / 6, _plotTop, _plotBottom));
            control2[index] = new Point(
                next.X - (following.X - current.X) / 6,
                Math.Clamp(next.Y - (following.Y - current.Y) / 6, _plotTop, _plotBottom));
        }

        StreamGeometry geometry = new();
        using (StreamGeometryContext context = geometry.Open())
        {
            context.BeginFigure(segment[0], false, false);
            for (int index = 0; index < count - 1; index++)
                context.BezierTo(control1[index], control2[index], segment[index + 1], true, true);
        }

        geometry.Freeze();

        ShapePath path = new()
        {
            Data = geometry,
            StrokeThickness = 2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        if (expiredStyle)
        {
            path.StrokeDashArray = new DoubleCollection { 4, 3 };
            path.Opacity = 0.7;
            path.SetResourceReference(Shape.StrokeProperty, "TextSecondaryBrush");
        }
        else
        {
            path.SetResourceReference(Shape.StrokeProperty, brushKey);
        }
        ChartCanvas.Children.Add(path);

        if (!expiredStyle)
        {
            TideChartThresholds.AddThresholdOverlays(
                ChartCanvas,
                geometry,
                2,
                PenLineCap.Round,
                PenLineJoin.Round,
                canvasWidth,
                canvasHeight,
                mapY);
        }
    }

    private void AddMarker(Point point, string brushKey)
    {
        Ellipse marker = new()
        {
            Width = MarkerRadius * 2,
            Height = MarkerRadius * 2
        };
        marker.SetResourceReference(Shape.FillProperty, brushKey);
        Canvas.SetLeft(marker, point.X - MarkerRadius);
        Canvas.SetTop(marker, point.Y - MarkerRadius);
        ChartCanvas.Children.Add(marker);
    }
}
