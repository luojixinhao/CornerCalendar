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

public partial class WeatherTrendChart : UserControl
{
    private const double LeftPadding = 34;
    private const double RightPadding = 14;
    private const double TopPadding = 10;
    private const double BottomPadding = 26;
    private const double WindowHours = 48;
    private const double HalfWindowHours = 24;
    private const int LabelIntervalHours = 6;
    private const double MarkerRadius = 2.5;
    private const double HoverMarkerRadius = 4;

    private IReadOnlyList<WeatherHourlyPoint> _visiblePoints = Array.Empty<WeatherHourlyPoint>();
    private Point[] _temperaturePoints = Array.Empty<Point>();
    private Point[] _feelsLikePoints = Array.Empty<Point>();
    private DateTime _centerTime;
    private bool _hasChart;
    private double _plotLeft;
    private double _plotRight;
    private double _plotTop;
    private double _plotBottom;
    private Line? _hoverLine;
    private Ellipse? _hoverTemperatureMarker;
    private Ellipse? _hoverFeelsLikeMarker;
    private Border? _hoverCard;
    private TextBlock? _hoverTimeText;
    private Run? _hoverTemperatureRun;
    private Run? _hoverFeelsLikeRun;
    private bool _hoverIsSeed;

    public WeatherTrendChart()
    {
        InitializeComponent();
    }

    public void SetPoints(IReadOnlyList<WeatherHourlyPoint>? points, DateTime? referenceTime)
    {
        List<WeatherHourlyPoint> ordered = (points ?? Array.Empty<WeatherHourlyPoint>())
            .OrderBy(point => point.Time)
            .ToList();
        _centerTime = ResolveCenterTime(ordered, referenceTime);
        DateTime windowStart = _centerTime.AddHours(-HalfWindowHours);
        DateTime windowEnd = _centerTime.AddHours(HalfWindowHours);
        _visiblePoints = ordered
            .Where(point => point.Time >= windowStart && point.Time <= windowEnd)
            .ToArray();
        Redraw();
    }

    private static DateTime ResolveCenterTime(
        IReadOnlyList<WeatherHourlyPoint> points,
        DateTime? referenceTime)
    {
        if (referenceTime.HasValue)
        {
            DateTime reference = referenceTime.Value;
            return new DateTime(reference.Year, reference.Month, reference.Day, reference.Hour, 0, 0);
        }

        DateTime now = DateTime.Now;
        DateTime nowHour = new(now.Year, now.Month, now.Day, now.Hour, 0, 0);
        if (points.Count > 0 && nowHour >= points[0].Time && nowHour <= points[points.Count - 1].Time)
            return nowHour;

        return points.Count > 0 ? points[0].Time : nowHour;
    }

    private void OnChartCanvasSizeChanged(object sender, SizeChangedEventArgs e)
    {
        Redraw();
    }

    private void OnChartMouseMove(object sender, MouseEventArgs e)
    {
        UpdateHoverAt(e.GetPosition(ChartCanvas));
    }

    private void UpdateHoverAt(Point position)
    {
        if (!_hasChart
            || _visiblePoints.Count < 2
            || _hoverLine is null
            || _hoverTemperatureMarker is null
            || _hoverFeelsLikeMarker is null
            || _hoverCard is null
            || _hoverTimeText is null
            || _hoverTemperatureRun is null
            || _hoverFeelsLikeRun is null)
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
        for (int index = 0; index < _temperaturePoints.Length; index++)
        {
            double distance = Math.Abs(_temperaturePoints[index].X - position.X);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                nearestIndex = index;
            }
        }

        Point temperaturePoint = _temperaturePoints[nearestIndex];
        Point feelsLikePoint = _feelsLikePoints[nearestIndex];
        WeatherHourlyPoint source = _visiblePoints[nearestIndex];
        double x = temperaturePoint.X;
        ApplyHoverSeedState(ShouldUseSeedStyle(source, _centerTime));

        _hoverLine.X1 = x;
        _hoverLine.X2 = x;
        Canvas.SetLeft(_hoverTemperatureMarker, temperaturePoint.X - HoverMarkerRadius);
        Canvas.SetTop(_hoverTemperatureMarker, temperaturePoint.Y - HoverMarkerRadius);
        Canvas.SetLeft(_hoverFeelsLikeMarker, feelsLikePoint.X - HoverMarkerRadius);
        Canvas.SetTop(_hoverFeelsLikeMarker, feelsLikePoint.Y - HoverMarkerRadius);
        _hoverTimeText.Text = FormatHoverTime(source.Time);
        _hoverTemperatureRun.Text = $"{source.Temperature:F1}°";
        _hoverFeelsLikeRun.Text = $"{source.FeelsLikeTemperature:F1}°";

        _hoverCard.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size cardSize = _hoverCard.DesiredSize;
        double maxLeft = Math.Max(2, ChartCanvas.ActualWidth - cardSize.Width - 2);
        double cardLeft = Math.Clamp(x - cardSize.Width / 2, 2, maxLeft);
        double cardTop = Math.Min(temperaturePoint.Y, feelsLikePoint.Y) - cardSize.Height - 8;
        if (cardTop < 2)
            cardTop = Math.Max(temperaturePoint.Y, feelsLikePoint.Y) + 8;
        double maxTop = Math.Max(2, ChartCanvas.ActualHeight - cardSize.Height - 2);
        cardTop = Math.Clamp(cardTop, 2, maxTop);
        Canvas.SetLeft(_hoverCard, cardLeft);
        Canvas.SetTop(_hoverCard, cardTop);

        _hoverLine.Visibility = Visibility.Visible;
        _hoverTemperatureMarker.Visibility = Visibility.Visible;
        _hoverFeelsLikeMarker.Visibility = Visibility.Visible;
        _hoverCard.Visibility = Visibility.Visible;
    }

    private void OnChartMouseLeave(object sender, MouseEventArgs e)
    {
        HideHover();
    }

    private void HideHover()
    {
        if (_hoverLine is not null)
            _hoverLine.Visibility = Visibility.Collapsed;
        if (_hoverTemperatureMarker is not null)
            _hoverTemperatureMarker.Visibility = Visibility.Collapsed;
        if (_hoverFeelsLikeMarker is not null)
            _hoverFeelsLikeMarker.Visibility = Visibility.Collapsed;
        if (_hoverCard is not null)
            _hoverCard.Visibility = Visibility.Collapsed;
    }

    private void Redraw()
    {
        ChartCanvas.Children.Clear();
        ResetHoverElements();
        _hasChart = false;
        _temperaturePoints = Array.Empty<Point>();
        _feelsLikePoints = Array.Empty<Point>();

        if (_visiblePoints.Count < 2)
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

        double minValue = _visiblePoints.Min(point => Math.Min(point.Temperature, point.FeelsLikeTemperature));
        double maxValue = _visiblePoints.Max(point => Math.Max(point.Temperature, point.FeelsLikeTemperature));
        double span = maxValue - minValue;
        double padding = Math.Max(1, span * 0.15);
        double axisMin = Math.Floor(minValue - padding);
        double axisMax = Math.Ceiling(maxValue + padding);
        if (axisMax - axisMin < 2)
            axisMax = axisMin + 2;
        double axisSpan = axisMax - axisMin;

        double MapX(DateTime time) =>
            plotLeft + ((time - _centerTime).TotalHours + HalfWindowHours) / WindowHours * plotWidth;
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

        double centerX = plotLeft + plotWidth / 2;
        Line centerLine = new()
        {
            X1 = centerX,
            Y1 = plotTop,
            X2 = centerX,
            Y2 = plotBottom,
            StrokeThickness = 1,
            StrokeDashArray = new DoubleCollection { 2, 3 },
            Opacity = 0.65
        };
        centerLine.SetResourceReference(Shape.StrokeProperty, "TextDisabledBrush");
        ChartCanvas.Children.Add(centerLine);

        for (int offset = -(int)HalfWindowHours; offset <= HalfWindowHours; offset += LabelIntervalHours)
        {
            double x = plotLeft + plotWidth * (offset + HalfWindowHours) / WindowHours;
            TextBlock timeLabel = CreateAxisLabel(FormatHourOffset(offset));
            if (offset == 0)
                timeLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            ChartCanvas.Children.Add(timeLabel);
            timeLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double left = Math.Clamp(
                x - timeLabel.DesiredSize.Width / 2,
                2,
                Math.Max(2, width - timeLabel.DesiredSize.Width - 2));
            Canvas.SetLeft(timeLabel, left);
            Canvas.SetTop(timeLabel, plotBottom + 6);
        }

        Point[] feelsLikePoints = new Point[_visiblePoints.Count];
        Point[] temperaturePoints = new Point[_visiblePoints.Count];
        bool[] seedStates = new bool[_visiblePoints.Count];
        for (int index = 0; index < _visiblePoints.Count; index++)
        {
            WeatherHourlyPoint point = _visiblePoints[index];
            double x = MapX(point.Time);
            feelsLikePoints[index] = new Point(x, MapY(point.FeelsLikeTemperature));
            temperaturePoints[index] = new Point(x, MapY(point.Temperature));
            seedStates[index] = ShouldUseSeedStyle(point, _centerTime);
        }

        _temperaturePoints = temperaturePoints;
        _feelsLikePoints = feelsLikePoints;
        AddCurve(
            feelsLikePoints,
            seedStates,
            "WeatherFeelsLikeBrush",
            "WeatherSeedFeelsLikeBrush",
            plotTop,
            plotBottom);
        AddCurve(
            temperaturePoints,
            seedStates,
            "WeatherWarmBrush",
            "WeatherSeedWarmBrush",
            plotTop,
            plotBottom);

        for (int index = 0; index < _visiblePoints.Count; index++)
        {
            double offsetHours = (_visiblePoints[index].Time - _centerTime).TotalHours;
            double roundedOffset = Math.Round(offsetHours);
            if (Math.Abs(offsetHours - roundedOffset) < 0.01
                && (int)roundedOffset % LabelIntervalHours == 0)
            {
                bool isSeed = seedStates[index];
                AddMarker(
                    temperaturePoints[index],
                    isSeed ? "WeatherSeedWarmBrush" : "WeatherWarmBrush");
                AddMarker(
                    feelsLikePoints[index],
                    isSeed ? "WeatherSeedFeelsLikeBrush" : "WeatherFeelsLikeBrush");
            }
        }

        if (!_visiblePoints.Any(point => point.Time < _centerTime))
        {
            TextBlock historyHint = CreateAxisLabel("该数据源不提供历史小时数据");
            historyHint.TextAlignment = TextAlignment.Center;
            historyHint.Width = plotWidth / 2;
            historyHint.Opacity = 0.75;
            ChartCanvas.Children.Add(historyHint);
            historyHint.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(historyHint, plotLeft);
            Canvas.SetTop(historyHint, plotTop + plotHeight / 2 - historyHint.DesiredSize.Height / 2);
        }

        CreateHoverOverlay(plotTop, plotBottom);
        _hasChart = true;
    }

    private void ResetHoverElements()
    {
        _hoverLine = null;
        _hoverTemperatureMarker = null;
        _hoverFeelsLikeMarker = null;
        _hoverCard = null;
        _hoverTimeText = null;
        _hoverTemperatureRun = null;
        _hoverFeelsLikeRun = null;
        _hoverIsSeed = false;
    }

    private void ApplyHoverSeedState(bool isSeed)
    {
        if (_hoverIsSeed == isSeed)
            return;

        _hoverIsSeed = isSeed;
        if (_hoverTemperatureMarker is not null)
        {
            _hoverTemperatureMarker.SetResourceReference(
                Shape.FillProperty,
                isSeed ? "WeatherSeedWarmBrush" : "WeatherWarmBrush");
        }
        if (_hoverFeelsLikeMarker is not null)
        {
            _hoverFeelsLikeMarker.SetResourceReference(
                Shape.FillProperty,
                isSeed ? "WeatherSeedFeelsLikeBrush" : "WeatherFeelsLikeBrush");
        }
        if (_hoverTemperatureRun is not null)
        {
            _hoverTemperatureRun.SetResourceReference(
                TextElement.ForegroundProperty,
                isSeed ? "WeatherSeedWarmBrush" : "WeatherWarmBrush");
        }
        if (_hoverFeelsLikeRun is not null)
        {
            _hoverFeelsLikeRun.SetResourceReference(
                TextElement.ForegroundProperty,
                isSeed ? "WeatherSeedFeelsLikeBrush" : "WeatherFeelsLikeBrush");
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

        Ellipse temperatureMarker = CreateHoverMarker("WeatherWarmBrush");
        ChartCanvas.Children.Add(temperatureMarker);
        _hoverTemperatureMarker = temperatureMarker;

        Ellipse feelsLikeMarker = CreateHoverMarker("WeatherFeelsLikeBrush");
        ChartCanvas.Children.Add(feelsLikeMarker);
        _hoverFeelsLikeMarker = feelsLikeMarker;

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
        TextBlock timeText = new();
        timeText.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeCaption");
        timeText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        content.Children.Add(timeText);
        _hoverTimeText = timeText;

        TextBlock valueText = new() { Margin = new Thickness(0, 1, 0, 0) };
        valueText.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeFootnote");
        valueText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        Run temperatureLabel = new("气温 ");
        temperatureLabel.SetResourceReference(TextElement.ForegroundProperty, "TextSecondaryBrush");
        valueText.Inlines.Add(temperatureLabel);
        Run temperatureValue = new();
        temperatureValue.SetResourceReference(TextElement.ForegroundProperty, "WeatherWarmBrush");
        valueText.Inlines.Add(temperatureValue);
        _hoverTemperatureRun = temperatureValue;

        Run separator = new("  ·  体感 ");
        separator.SetResourceReference(TextElement.ForegroundProperty, "TextSecondaryBrush");
        valueText.Inlines.Add(separator);
        Run feelsLikeValue = new();
        feelsLikeValue.SetResourceReference(TextElement.ForegroundProperty, "WeatherFeelsLikeBrush");
        valueText.Inlines.Add(feelsLikeValue);
        _hoverFeelsLikeRun = feelsLikeValue;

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

    private string FormatHoverTime(DateTime time)
    {
        int dayOffset = (time.Date - _centerTime.Date).Days;
        string dayLabel = dayOffset switch
        {
            0 => "今天",
            -1 => "昨天",
            1 => "明天",
            _ => time.ToString("M/d", CultureInfo.InvariantCulture)
        };
        return $"{dayLabel} {time.Hour}时";
    }

    private static string FormatHourOffset(int offset)
    {
        if (offset == 0)
            return "现在";
        return offset > 0 ? $"+{offset}h" : $"{offset}h";
    }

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

    internal static bool ShouldUseSeedStyle(WeatherHourlyPoint point, DateTime centerTime)
    {
        return point.IsSeed || (point.Time < centerTime && !point.IsObserved);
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
