using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CornerCalendar.Core.Helpers;

/// <summary>
/// 文本宽度自适应：按基准字号测量文字宽度，超出可用宽度时按比例缩小字号。
/// </summary>
public static class AutoFitTextHelper
{
    private const double DefaultSafetyFactor = 0.98;

    public static double CalculateFontSize(
        TextBlock reference,
        string text,
        double baseFontSize,
        double maxWidth,
        double minFontSize,
        double safetyFactor = DefaultSafetyFactor)
    {
        if (double.IsNaN(baseFontSize) || double.IsInfinity(baseFontSize) || baseFontSize <= 0)
            return minFontSize;

        if (string.IsNullOrEmpty(text)
            || double.IsNaN(maxWidth)
            || double.IsInfinity(maxWidth)
            || maxWidth <= 0)
        {
            return baseFontSize;
        }

        double textWidth = MeasureTextWidth(reference, text, baseFontSize);
        if (textWidth <= maxWidth)
            return baseFontSize;

        double fittedFontSize = baseFontSize * maxWidth * safetyFactor / textWidth;
        return Math.Max(minFontSize, fittedFontSize);
    }

    private static double MeasureTextWidth(TextBlock reference, string text, double fontSize)
    {
        Typeface typeface = new(
            reference.FontFamily,
            reference.FontStyle,
            reference.FontWeight,
            reference.FontStretch);
        FormattedText formattedText = new(
            text,
            CultureInfo.CurrentUICulture,
            reference.FlowDirection,
            typeface,
            fontSize,
            Brushes.Black,
            1.0);
        return formattedText.WidthIncludingTrailingWhitespace;
    }
}
