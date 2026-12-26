using CornerCalendar.Core.Models;
using CornerCalendar.Views.Controls;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Xunit;

namespace CornerCalendar.Tests;

public class DayCellIndicatorTests
{
    [Fact]
    public void 事件圆点按数量生成并压暗居中()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                DateTime date = new(2026, 8, 25);
                CalendarEvent sen = new("编码", date, date.AddDays(1), true, "森日程", "#0078D4")
                {
                    ShowDayIndicator = false
                };
                CalendarEvent first = new("会议", date, date.AddDays(1), true, "个人", "#FF0000");
                CalendarEvent second = new("提醒", date, date.AddDays(1), true, "森日程 · 自定义订阅", "#008000");
                CalendarEvent third = new("发布", date, date.AddDays(1), true, "工作", "#0000FF");
                DayCell cell = new();
                CalendarDay day = new(date, true, false, true, string.Empty, string.Empty,
                    string.Empty, string.Empty, false, 0, new List<CalendarEvent> { sen, sen, first, second, third });
                cell.DayData = day;

                WrapPanel indicators = (WrapPanel)cell.FindName("EventDots");
                Assert.Equal(HorizontalAlignment.Center, indicators.HorizontalAlignment);
                Assert.Equal(Visibility.Visible, indicators.Visibility);
                Assert.Equal(3, indicators.Children.Count);

                Ellipse firstDot = Assert.IsType<Ellipse>(indicators.Children[0]);
                Ellipse secondDot = Assert.IsType<Ellipse>(indicators.Children[1]);
                Ellipse thirdDot = Assert.IsType<Ellipse>(indicators.Children[2]);
                Assert.Equal(4, firstDot.Width);
                Assert.Equal(4, firstDot.Height);

                Color firstColor = ((SolidColorBrush)firstDot.Fill).Color;
                Color secondColor = ((SolidColorBrush)secondDot.Fill).Color;
                Color thirdColor = ((SolidColorBrush)thirdDot.Fill).Color;
                Assert.InRange(firstColor.R, (byte)1, (byte)254);
                Assert.Equal(0, firstColor.G);
                Assert.InRange(secondColor.G, (byte)1, (byte)127);
                Assert.InRange(thirdColor.B, (byte)1, (byte)254);

                cell.DayData = day with { Events = new List<CalendarEvent> { sen } };
                Assert.Equal(Visibility.Collapsed, indicators.Visibility);
                Assert.Empty(indicators.Children);
                Assert.True(cell.DayData.HasEvents);

                cell.DayData = day with { Events = new List<CalendarEvent> { first } };
                Assert.Equal(Visibility.Visible, indicators.Visibility);
                Assert.Single(indicators.Children);

                cell.DayData = day with { HasEvents = false, Events = new List<CalendarEvent>() };
                Assert.Equal(Visibility.Collapsed, indicators.Visibility);
                Assert.Empty(indicators.Children);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void 长节日名称自动缩小字号且不显示省略号()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                DateTime date = new(2026, 8, 25);
                const string longFestival = "国际消除对妇女暴力日";
                DayCell cell = new();
                TextBlock infoText = (TextBlock)cell.FindName("CalendarInfoText");
                Assert.Equal(TextTrimming.None, infoText.TextTrimming);
                Assert.Equal(8.0, cell.CalendarInfoBaseFontSize);

                cell.Resources["FontSizeCalendarInfo"] = 10.0;
                Assert.Equal(10.0, cell.CalendarInfoBaseFontSize);
                cell.Resources.Remove("FontSizeCalendarInfo");
                Assert.Equal(8.0, cell.CalendarInfoBaseFontSize);

                cell.DayData = CreateDay(date, longFestival);
                Assert.Equal(longFestival, infoText.Text);
                Assert.True(infoText.FontSize < 8.0);
                Assert.True(infoText.FontSize >= 4.0);
                AssertTextFits(infoText);

                cell.DayData = CreateDay(date, "春节");
                Assert.Equal(8.0, infoText.FontSize);

                cell.DayData = CreateDay(date, "世界红十字日");
                Assert.Equal(8.0, infoText.FontSize);
                cell.CalendarInfoBaseFontSize = 12.0;
                Assert.True(infoText.FontSize < 12.0);
                Assert.True(infoText.FontSize > 8.0);
                AssertTextFits(infoText);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static CalendarDay CreateDay(DateTime date, string lunarFestival)
    {
        return new CalendarDay(date, true, false, false, string.Empty, lunarFestival,
            string.Empty, string.Empty, false, 0, new List<CalendarEvent>());
    }

    private static void AssertTextFits(TextBlock source)
    {
        TextBlock probe = new()
        {
            Text = source.Text,
            FontFamily = source.FontFamily,
            FontSize = source.FontSize,
            FontWeight = source.FontWeight,
            FontStyle = source.FontStyle,
            FontStretch = source.FontStretch,
            TextWrapping = TextWrapping.NoWrap
        };
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Assert.True(
            probe.DesiredSize.Width <= source.MaxWidth,
            $"文字宽度 {probe.DesiredSize.Width} 超过 {source.MaxWidth}");
    }
}
