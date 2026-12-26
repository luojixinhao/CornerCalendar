using System.Globalization;

namespace CornerCalendar.Core.Helpers;

/// <summary>
/// 任务栏时钟文字颜色：在设置使用的 #RRGGBB 与共享内存 COLORREF（0x00BBGGRR）之间转换。
/// COLORREF 为 0 表示跟随系统主题。
/// </summary>
public static class TaskbarClockColorHelper
{
    public const int AutoColorRef = 0;

    public static bool TryParseHexColor(
        string? value,
        out byte red,
        out byte green,
        out byte blue)
    {
        red = 0;
        green = 0;
        blue = 0;

        string text = (value ?? string.Empty).Trim();
        if (text.StartsWith('#'))
            text = text[1..];

        if (text.Length != 6)
            return false;

        if (!byte.TryParse(text.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte parsedRed)
            || !byte.TryParse(text.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte parsedGreen)
            || !byte.TryParse(text.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte parsedBlue))
        {
            return false;
        }

        red = parsedRed;
        green = parsedGreen;
        blue = parsedBlue;
        return true;
    }

    public static int ToColorRef(string? value)
    {
        if (!TryParseHexColor(value, out byte red, out byte green, out byte blue))
            return AutoColorRef;

        return red | (green << 8) | (blue << 16);
    }

    public static string ToHexColor(int colorRef)
    {
        if (colorRef == 0)
            return string.Empty;

        byte red = (byte)(colorRef & 0xFF);
        byte green = (byte)((colorRef >> 8) & 0xFF);
        byte blue = (byte)((colorRef >> 16) & 0xFF);
        return $"#{red:X2}{green:X2}{blue:X2}";
    }
}
