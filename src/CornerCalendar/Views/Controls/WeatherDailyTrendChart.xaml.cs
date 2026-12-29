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

public partial class WeatherDailyTrendChart : UserControl
{
    private const double LeftPadding = 34;
    private const double RightPadding = 18;
    private const double TopPadding = 10;
    private const double BottomPadding = 24;
    private const int MaxDays = 15;
    private const double MarkerRadius = 2.5;
    private const double HoverMarkerRadius = 4;

    private IReadOnlyList<WeatherForecastDay> _days = Array.Empty<WeatherForecastDay>();
    private Point[] _highPoints = Array.Empty<Point>();
    private Point[] _lowPoints = Array.Empty<Point>();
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
    private bool _hoverIsSeed;

    public WeatherDailyTrendChart()
    {
        InitializeComponent();
    }

    public void SetDays(IReadOnlyList<WeatherForecastDay>? days)
    {
        _days = days == null
            ? Array.Empty<WeatherForecastDay>()
            : days.OrderBy(day => day.Date).Take(MaxDays).ToArray();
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
        for (int index = 0; index < _highPoints.Length; index++)
        {
            double distance = Math.Abs(_highPoints[index].X - position.X);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                nearestIndex = index;
            }
        }

        Point highPoint = _highPoints[nearestIndex];
        Point lowPoint = _lowPoints[nearestIndex];
        WeatherForecastDay day = _days[nearestIndex];
        double x = highPoint.X;
        ApplyHoverSeedState(day.IsSeed);

        _hoverLine.X1 = x;
        _hoverLine.X2 = x;
        Canvas.SetLeft(_hoverHighMarker, highPoint.X - HoverMarkerRadius);
        Canvas.SetTop(_hoverHighMarker, highPoint.Y - HoverMarkerRadius);
        Canvas.SetLeft(_hoverLowMarker, lowPoint.X - HoverMarkerRadius);
        Canvas.SetTop(_hoverLowMarker, lowPoint.Y - HoverMarkerRadius);
        _hoverDayText.Text = FormatHoverDay(day.Date.Date);
        _hoverHighRun.Text = $"{day.MaxTemperature:F0}°";
        _hoverLowRun.Text = $"{day.MinTemperature:F0}°";

        _hoverCard.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size cardSize = _hoverCard.DesiredSize;
        double maxLeft = Math.Max(2, ChartCanvas.ActualWidth - cardSize.Width - 2);
        double cardLeft = Math.Clamp(x - cardSize.Width / 2, 2, maxLeft);
        double cardTop = Math.Min(highPoint.Y, lowPoint.Y) - cardSize.Height - 8;
        if (cardTop < 2)
            cardTop = Math.Max(highPoint.Y, lowPoint.Y) + 8;
        double maxTop = Math.Max(2, ChartCanvas.ActualHeight - cardSize.Height - 2);
        cardTop = Math.Clamp(cardTop, 2, maxTop);
        Canvas.SetLeft(_hoverCard, cardLeft);
        Canvas.SetTop(_hoverCard, cardTop);

        _hoverLine.Visibility = Visibility.Visible;
        _hoverHighMarker.Visibility = Visibility.Visible;
        _hoverLowMarker.Visibility = Visibility.Visible;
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
        _highPoints = Array.Empty<Point>();
        _lowPoints = Array.Empty<Point>();

        if (_days.Count < 2)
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

        double minValue = _days.Min(day => day.MinTemperature);
        double maxValue = _days.Max(day => day.MaxTemperature);
        double span = maxValue - minValue;
        double padding = Math.Max(1, span * 0.15);
        double axisMin = Math.Floor(minValue - padding);
        double axisMax = Math.Ceiling(maxValue + padding);
        if (axisMax - axisMin < 2)
            axisMax = axisMin + 2;
        double axisSpan = axisMax - axisMin;

        double MapX(int index) => plotLeft + plotWidth * index / (_days.Count - 1);
        double MapY(double value) => plotBottom - (value - axisMin) / axisSpan * plotHeight;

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

            TextBlock valueLabel = CreateAxisLabel(FormatAxisTemperature(value));
            valueLabel.TextAlignment = TextAlignment.Right;
            valueLabel.Width = Math.Max(0, plotLeft - 8);
            ChartCanvas.Children.Add(valueLabel);
            valueLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(valueLabel, 0);
            Canvas.SetTop(valueLabel, y - valueLabel.DesiredSize.Height / 2);
        }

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
            ChartCanvas.Children.Add(dayLabel);
            dayLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double left = Math.Clamp(
                MapX(index) - dayLabel.DesiredSize.Width / 2,
                2,
                Math.Max(2, width - dayLabel.DesiredSize.Width - 2));
            Canvas.SetLeft(dayLabel, left);
            Canvas.SetTop(dayLabel, plotBottom + 5);
        }

        Point[] highPoints = new Point[_days.Count];
        Point[] lowPoints = new Point[_days.Count];
        bool[] seedStates = new bool[_days.Count];
        for (int index = 0; index < _days.Count; index++)
        {
            double x = MapX(index);
            highPoints[index] = new Point(x, MapY(_days[index].MaxTemperature));
            lowPoints[index] = new Point(x, MapY(_days[index].MinTemperature));
            seedStates[index] = _days[index].IsSeed;
        }

        _highPoints = highPoints;
        _lowPoints = lowPoints;
        AddCurve(
            lowPoints,
            seedStates,
            "WeatherColdBrush",
            "WeatherSeedColdBrush",
            plotTop,
            plotBottom);
        AddCurve(
            highPoints,
            seedStates,
            "WeatherWarmBrush",
            "WeatherSeedWarmBrush",
            plotTop,
            plotBottom);

        for (int index = 0; index < _days.Count; index++)
        {
            bool isSeed = seedStates[index];
            AddMarker(lowPoints[index], isSeed ? "WeatherSeedColdBrush" : "WeatherColdBrush");
            AddMarker(highPoints[index], isSeed ? "WeatherSeedWarmBrush" : "WeatherWarmBrush");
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
        _hoverIsSeed = false;
    }

    private void ApplyHoverSeedState(bool isSeed)
    {
        if (_hoverIsSeed == isSeed)
            return;

        _hoverIsSeed = isSeed;
        if (_hoverHighMarker is not null)
        {
            _hoverHighMarker.SetResourceReference(
                Shape.FillProperty,
                isSeed ? "WeatherSeedWarmBrush" : "WeatherWarmBrush");
        }
        if (_hoverLowMarker is not null)
        {
            _hoverLowMarker.SetResourceReference(
                Shape.FillProperty,
                isSeed ? "WeatherSeedColdBrush" : "WeatherColdBrush");
        }
        if (_hoverHighRun is not null)
        {
            _hoverHighRun.SetResourceReference(
                TextElement.ForegroundProperty,
                isSeed ? "WeatherSeedWarmBrush" : "WeatherWarmBrush");
        }
        if (_hoverLowRun is not null)
        {
            _hoverLowRun.SetResourceReference(
                TextElement.ForegroundProperty,
                isSeed ? "WeatherSeedColdBrush" : "WeatherColdBrush");
        }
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

        Run highLabel = new("最高 ");
        highLabel.SetResourceReference(TextElement.ForegroundProperty, "TextSecondaryBrush");
        valueText.Inlines.Add(highLabel);
        Run highValue = new();
        highValue.SetResourceReference(TextElement.ForegroundProperty, "WeatherWarmBrush");
        valueText.Inlines.Add(highValue);
        _hoverHighRun = highValue;

        Run separator = new("  ·  最低 ");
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

    private static string FormatDayLabel(DateTime date)
    {
        if (date == DateTime.Today)
            return "今天";
        if (date == DateTime.Today.AddDays(1))
            return "明天";
        if (date == DateTime.Today.AddDays(-1))
            return "昨天";
        return date.ToString("M/d", CultureInfo.InvariantCulture);
    }

    private static string FormatHoverDay(DateTime date)
    {
        DateTime today = DateTime.Today;
        string dayLabel = date == today
            ? "今天"
            : date == today.AddDays(1)
                ? "明天"
                : date == today.AddDays(-1)
                    ? "昨天"
                    : date.ToString("M/d", CultureInfo.InvariantCulture);
        return $"{dayLabel} {GetWeekday(date)}";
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

    private static string FormatAxisTemperature(double value)
    {
        double rounded = Math.Round(value, MidpointRounding.AwayFromZero);
        return rounded == 0 ? "0°" : $"{rounded:F0}°";
    }

    private static TextBlock CreateAxisLabel(string text)
    {
        TextBlock label = new() { Text = text };
        label.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeCaption");
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        return label;
    }

    private void AddCurve(
        Point[] points,
        bool[] seedStates,
        string brushKey,
        string seedBrushKey,
        double minY,
        double maxY)
    {
        if (points.Length < 2)
            return;

        Point[] control1 = new Point[points.Length - 1];
        Point[] control2 = new Point[points.Length - 1];
        for (int index = 0; index < points.Length - 1; index++)
        {
            Point previous = index == 0 ? points[index] : points[index - 1];
            Point current = points[index];
            Point next = points[index + 1];
            Point following = index + 2 < points.Length ? points[index + 2] : next;
            control1[index] = new Point(
                current.X + (next.X - previous.X) / 6,
                Math.Clamp(current.Y + (next.Y - previous.Y) / 6, minY, maxY));
            control2[index] = new Point(
                next.X - (following.X - current.X) / 6,
                Math.Clamp(next.Y - (following.Y - current.Y) / 6, minY, maxY));
        }

        int segmentStart = 0;
        while (segmentStart < points.Length - 1)
        {
            bool isSeedSegment = seedStates[segmentStart] && seedStates[segmentStart + 1];
            int segmentEnd = segmentStart;
            while (segmentEnd + 1 < points.Length - 1)
            {
                bool nextIsSeedSegment = seedStates[segmentEnd + 1] && seedStates[segmentEnd + 2];
                if (nextIsSeedSegment != isSeedSegment)
                    break;
                segmentEnd++;
            }

            StreamGeometry geometry = new();
            using (StreamGeometryContext context = geometry.Open())
            {
                context.BeginFigure(points[segmentStart], false, false);
                for (int index = segmentStart; index <= segmentEnd; index++)
                    context.BezierTo(control1[index], control2[index], points[index + 1], true, true);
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
            path.SetResourceReference(Shape.StrokeProperty, isSeedSegment ? seedBrushKey : brushKey);
            ChartCanvas.Children.Add(path);
            segmentStart = segmentEnd + 1;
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
