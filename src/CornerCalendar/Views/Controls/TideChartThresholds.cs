using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ShapePath = System.Windows.Shapes.Path;

namespace CornerCalendar.Views.Controls;

internal static class TideChartThresholds
{
    public static readonly (double Height, string BrushKey)[] Levels =
    {
        (1.0, "TideThreshold10Brush"),
        (0.7, "TideThreshold07Brush"),
        (0.5, "TideThreshold05Brush"),
        (0.3, "TideThreshold03Brush")
    };

    public static void DrawZones(
        Canvas canvas,
        double plotLeft,
        double plotRight,
        double plotTop,
        double plotBottom,
        double axisMin,
        double axisMax,
        Func<double, double> mapY)
    {
        DrawZone(canvas, plotLeft, plotRight, plotTop, plotBottom, axisMin, axisMax,
            mapY, 0.7, 1.0, 0.16, "TideZone10Brush");
        DrawZone(canvas, plotLeft, plotRight, plotTop, plotBottom, axisMin, axisMax,
            mapY, 0.5, 0.7, 0.14, "TideZone07Brush");
        DrawZone(canvas, plotLeft, plotRight, plotTop, plotBottom, axisMin, axisMax,
            mapY, 0.3, 0.5, 0.16, "TideZone05Brush");
        DrawZone(canvas, plotLeft, plotRight, plotTop, plotBottom, axisMin, axisMax,
            mapY, double.NegativeInfinity, 0.3, 0.18, "TideZone03Brush");
    }

    public static void DrawLines(
        Canvas canvas,
        double plotLeft,
        double plotRight,
        double plotTop,
        double plotBottom,
        Func<double, double> mapY)
    {
        foreach ((double height, string brushKey) in Levels)
        {
            double y = mapY(height);
            if (y < plotTop || y > plotBottom)
                continue;

            Line line = new()
            {
                X1 = plotLeft,
                Y1 = y,
                X2 = plotRight,
                Y2 = y,
                StrokeThickness = 1,
                Opacity = 0.7,
                IsHitTestVisible = false
            };
            line.SetResourceReference(Shape.StrokeProperty, brushKey);
            canvas.Children.Add(line);

            TextBlock label = new()
            {
                Text = $"{height.ToString("0.0", CultureInfo.InvariantCulture)}m",
                Opacity = 0.9
            };
            label.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeCaption");
            label.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(label, plotRight + 4);
            Canvas.SetTop(label, y - label.DesiredSize.Height / 2);
            canvas.Children.Add(label);
        }
    }

    public static void AddThresholdOverlays(
        Canvas canvas,
        Geometry geometry,
        double strokeThickness,
        PenLineCap lineCap,
        PenLineJoin lineJoin,
        double canvasWidth,
        double canvasHeight,
        Func<double, double> mapY)
    {
        foreach ((double height, string brushKey) in Levels)
        {
            double y = mapY(height);
            if (y >= canvasHeight)
                continue;

            double clipTop = Math.Max(0, y);
            RectangleGeometry clip = new(new Rect(0, clipTop, canvasWidth, canvasHeight - clipTop));
            clip.Freeze();

            ShapePath overlay = new()
            {
                Data = geometry,
                StrokeThickness = strokeThickness,
                StrokeStartLineCap = lineCap,
                StrokeEndLineCap = lineCap,
                StrokeLineJoin = lineJoin,
                Clip = clip,
                IsHitTestVisible = false
            };
            overlay.SetResourceReference(Shape.StrokeProperty, brushKey);
            canvas.Children.Add(overlay);
        }
    }

    public static string ResolveBrushKeyForHeight(double height, string normalBrushKey)
    {
        if (height < 0.3)
            return "TideThreshold03Brush";
        if (height < 0.5)
            return "TideThreshold05Brush";
        if (height < 0.7)
            return "TideThreshold07Brush";
        if (height < 1.0)
            return "TideThreshold10Brush";
        return normalBrushKey;
    }

    private static void DrawZone(
        Canvas canvas,
        double plotLeft,
        double plotRight,
        double plotTop,
        double plotBottom,
        double axisMin,
        double axisMax,
        Func<double, double> mapY,
        double low,
        double high,
        double opacity,
        string brushKey)
    {
        double clippedLow = Math.Max(low, axisMin);
        double clippedHigh = Math.Min(high, axisMax);
        if (clippedHigh <= clippedLow)
            return;

        double yTop = Math.Clamp(mapY(clippedHigh), plotTop, plotBottom);
        double yBottom = Math.Clamp(mapY(clippedLow), plotTop, plotBottom);
        if (yBottom <= yTop)
            return;

        Rectangle zone = new()
        {
            Width = plotRight - plotLeft,
            Height = yBottom - yTop,
            Opacity = opacity,
            IsHitTestVisible = false
        };
        zone.SetResourceReference(Shape.FillProperty, brushKey);
        Canvas.SetLeft(zone, plotLeft);
        Canvas.SetTop(zone, yTop);
        canvas.Children.Add(zone);
    }
}
