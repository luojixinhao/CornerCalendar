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

public partial class TideHourlyChart : UserControl
{
    private const double LeftPadding = 40;
    private const double RightPadding = 42;
    private const double TopPadding = 10;
    private const double BottomPadding = 24;
    private const double HoverMarkerRadius = 4;

    private IReadOnlyList<TideHourlyPoint> _points = Array.Empty<TideHourlyPoint>();
    private Point[] _chartPoints = Array.Empty<Point>();
    private DateTime _rangeStart;
    private DateTime _rangeEnd;
    private bool _hasChart;
    private double _plotLeft;
    private double _plotRight;
    private double _plotTop;
    private double _plotBottom;
    private Line? _hoverLine;
    private Ellipse? _hoverMarker;
    private Border? _hoverCard;
    private TextBlock? _hoverTimeText;
    private Run? _hoverValueRun;

    public TideHourlyChart()
    {
        InitializeComponent();
    }

    public void SetPoints(IReadOnlyList<TideHourlyPoint>? points)
    {
        _points = (points ?? Array.Empty<TideHourlyPoint>())
            .OrderBy(point => point.Time)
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
            || _points.Count < 2
            || _hoverLine is null
            || _hoverMarker is null
            || _hoverCard is null
            || _hoverTimeText is null
            || _hoverValueRun is null)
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
        for (int index = 0; index < _chartPoints.Length; index++)
        {
            double distance = Math.Abs(_chartPoints[index].X - position.X);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                nearestIndex = index;
            }
        }

        Point point = _chartPoints[nearestIndex];
        TideHourlyPoint source = _points[nearestIndex];
        double x = point.X;
        _hoverLine.X1 = x;
        _hoverLine.X2 = x;
        Canvas.SetLeft(_hoverMarker, point.X - HoverMarkerRadius);
        Canvas.SetTop(_hoverMarker, point.Y - HoverMarkerRadius);
        _hoverTimeText.Text = FormatHoverTime(source.Time);
        _hoverValueRun.Text = FormatHeight(source.Height);

        _hoverCard.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size cardSize = _hoverCard.DesiredSize;
        double maxLeft = Math.Max(2, ChartCanvas.ActualWidth - cardSize.Width - 2);
        double cardLeft = Math.Clamp(x - cardSize.Width / 2, 2, maxLeft);
        double cardTop = point.Y - cardSize.Height - 8;
        if (cardTop < 2)
            cardTop = point.Y + 8;
        double maxTop = Math.Max(2, ChartCanvas.ActualHeight - cardSize.Height - 2);
        cardTop = Math.Clamp(cardTop, 2, maxTop);
        Canvas.SetLeft(_hoverCard, cardLeft);
        Canvas.SetTop(_hoverCard, cardTop);

        _hoverLine.Visibility = Visibility.Visible;
        _hoverMarker.Visibility = Visibility.Visible;
        _hoverCard.Visibility = Visibility.Visible;
    }

    private void HideHover()
    {
        if (_hoverLine is not null)
            _hoverLine.Visibility = Visibility.Collapsed;
        if (_hoverMarker is not null)
            _hoverMarker.Visibility = Visibility.Collapsed;
        if (_hoverCard is not null)
            _hoverCard.Visibility = Visibility.Collapsed;
    }

    private void Redraw()
    {
        ChartCanvas.Children.Clear();
        ResetHoverElements();
        _hasChart = false;
        _chartPoints = Array.Empty<Point>();

        if (_points.Count < 2)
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

        _rangeStart = _points[0].Time;
        _rangeEnd = _points[_points.Count - 1].Time;
        double rangeHours = (_rangeEnd - _rangeStart).TotalHours;
        if (rangeHours <= 0)
            rangeHours = 1;

        double minValue = _points.Min(point => point.Height);
        double maxValue = _points.Max(point => point.Height);
        double span = maxValue - minValue;
        double padding = Math.Max(0.1, span * 0.12);
        double axisMin = Math.Floor((minValue - padding) * 10) / 10;
        double axisMax = Math.Ceiling((maxValue + padding) * 10) / 10;
        axisMin = Math.Min(axisMin, 0);
        if (axisMax - axisMin < 0.5)
            axisMax = axisMin + 0.5;
        double axisSpan = axisMax - axisMin;

        double MapX(DateTime time) =>
            plotLeft + (time - _rangeStart).TotalHours / rangeHours * plotWidth;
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

        DateTime tomorrowBoundary = DateTime.Today.AddDays(1);
        if (tomorrowBoundary > _rangeStart && tomorrowBoundary <= _rangeEnd)
        {
            double tomorrowX = MapX(tomorrowBoundary);
            Line tomorrowLine = new()
            {
                X1 = tomorrowX,
                Y1 = plotTop,
                X2 = tomorrowX,
                Y2 = plotBottom,
                StrokeThickness = 1,
                Opacity = 0.75
            };
            tomorrowLine.SetResourceReference(Shape.StrokeProperty, "TextDisabledBrush");
            ChartCanvas.Children.Add(tomorrowLine);
        }

        DateTime now = DateTime.Now;
        if (now >= _rangeStart && now <= _rangeEnd)
        {
            double nowX = MapX(now);
            Line nowLine = new()
            {
                X1 = nowX,
                Y1 = plotTop,
                X2 = nowX,
                Y2 = plotBottom,
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 3, 3 },
                Opacity = 0.8
            };
            nowLine.SetResourceReference(Shape.StrokeProperty, "TodayAccentBrush");
            ChartCanvas.Children.Add(nowLine);
        }

        DateTime firstDate = _rangeStart.Date;
        DateTime lastDate = _rangeEnd.Date;
        for (DateTime date = firstDate; date <= lastDate; date = date.AddDays(1))
        {
            double x = Math.Clamp(MapX(date), plotLeft, plotRight);
            TextBlock dayLabel = CreateAxisLabel(FormatDayLabel(date));
            if (date == DateTime.Today)
                dayLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            else if (date < DateTime.Today)
                dayLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextDisabledBrush");
            ChartCanvas.Children.Add(dayLabel);
            dayLabel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double left = Math.Clamp(
                x - dayLabel.DesiredSize.Width / 2,
                2,
                Math.Max(2, width - dayLabel.DesiredSize.Width - 2));
            Canvas.SetLeft(dayLabel, left);
            Canvas.SetTop(dayLabel, plotBottom + 5);
        }

        Point[] chartPoints = new Point[_points.Count];
        for (int index = 0; index < _points.Count; index++)
        {
            TideHourlyPoint point = _points[index];
            chartPoints[index] = new Point(MapX(point.Time), MapY(point.Height));
        }

        _chartPoints = chartPoints;

        DateTime todayStart = DateTime.Today;
        int firstCurrentIndex = 0;
        while (firstCurrentIndex < _points.Count && _points[firstCurrentIndex].Time < todayStart)
            firstCurrentIndex++;

        if (firstCurrentIndex > 0)
        {
            int pastEndIndex = Math.Min(firstCurrentIndex, _points.Count - 1);
            if (pastEndIndex > 0)
            {
                StreamGeometry pastGeometry = BuildLineGeometry(chartPoints, 0, pastEndIndex);
                ShapePath pastPath = new()
                {
                    Data = pastGeometry,
                    StrokeThickness = 2,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeDashArray = new DoubleCollection { 4, 3 },
                    Opacity = 0.7
                };
                pastPath.SetResourceReference(Shape.StrokeProperty, "TextSecondaryBrush");
                ChartCanvas.Children.Add(pastPath);
            }
        }

        if (firstCurrentIndex < _points.Count && _points.Count - firstCurrentIndex >= 2)
        {
            StreamGeometry geometry = BuildLineGeometry(
                chartPoints,
                firstCurrentIndex,
                _points.Count - 1);

            ShapePath path = new()
            {
                Data = geometry,
                StrokeThickness = 2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            path.SetResourceReference(Shape.StrokeProperty, "TodayAccentBrush");
            ChartCanvas.Children.Add(path);

            TideChartThresholds.AddThresholdOverlays(
                ChartCanvas,
                geometry,
                2,
                PenLineCap.Round,
                PenLineJoin.Round,
                width,
                height,
                MapY);
        }

        CreateHoverOverlay(plotTop, plotBottom);
        _hasChart = true;
    }

    private static StreamGeometry BuildLineGeometry(Point[] points, int startIndex, int endIndex)
    {
        StreamGeometry geometry = new();
        using (StreamGeometryContext context = geometry.Open())
        {
            context.BeginFigure(points[startIndex], false, false);
            for (int index = startIndex + 1; index <= endIndex; index++)
                context.LineTo(points[index], true, true);
        }

        geometry.Freeze();
        return geometry;
    }

    private void ResetHoverElements()
    {
        _hoverLine = null;
        _hoverMarker = null;
        _hoverCard = null;
        _hoverTimeText = null;
        _hoverValueRun = null;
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

        Ellipse marker = new()
        {
            Width = HoverMarkerRadius * 2,
            Height = HoverMarkerRadius * 2,
            StrokeThickness = 1.5,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        marker.SetResourceReference(Shape.FillProperty, "TodayAccentBrush");
        marker.SetResourceReference(Shape.StrokeProperty, "BackgroundBrush");
        ChartCanvas.Children.Add(marker);
        _hoverMarker = marker;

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

        Run label = new("潮位 ");
        label.SetResourceReference(TextElement.ForegroundProperty, "TextSecondaryBrush");
        valueText.Inlines.Add(label);
        Run value = new();
        value.SetResourceReference(TextElement.ForegroundProperty, "TodayAccentBrush");
        valueText.Inlines.Add(value);
        _hoverValueRun = value;

        content.Children.Add(valueText);
        card.Child = content;
        ChartCanvas.Children.Add(card);
        _hoverCard = card;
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

    private static string FormatHeight(double height)
        => $"{height.ToString("F2", CultureInfo.InvariantCulture)} m";

    private static string FormatDayLabel(DateTime date)
    {
        DateTime today = DateTime.Today;
        if (date == today)
            return "今天";
        if (date == today.AddDays(1))
            return "明天";
        return date.ToString("M/d", CultureInfo.InvariantCulture);
    }

    private static string FormatHoverTime(DateTime time)
    {
        DateTime today = DateTime.Today;
        string dayLabel = time.Date == today
            ? "今天"
            : time.Date == today.AddDays(1)
                ? "明天"
                : time.ToString("M/d", CultureInfo.InvariantCulture);
        return $"{dayLabel} {time.ToString("HH:mm", CultureInfo.InvariantCulture)}";
    }
}
