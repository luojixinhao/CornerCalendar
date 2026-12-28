using CornerCalendar.Core.Helpers;
using CornerCalendar.Core.Models;
using System.Windows;
using System.Windows.Input;

namespace CornerCalendar.Views;

public partial class WeatherForecastWindow : Window
{
    public WeatherForecastWindow()
    {
        InitializeComponent();
    }

    /// <summary>
    /// 按住窗口任意非按钮区域可拖动（无边框窗口没有标题栏）。
    /// </summary>
    /// <remark>
    /// 按钮按下事件被 ButtonBase 标记已处理、不会冒泡到窗口，故关闭按钮不受拖动影响；
    /// 拖动后的位置保持到下次重新打开（ShowForecast 才会重新靠主面板定位）。
    /// </remark>
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        DragMove();
    }

    public void ShowForecast(WeatherInfo weather, Window mainPanel)
    {
        UpdateForecast(weather);
        Show();
        UpdatePosition(mainPanel);
    }

    /// <summary>
    /// 仅刷新城市、趋势曲线与七天预报数据，不改变窗口可见性和位置（主窗口切换城市时联动用）。
    /// </summary>
    public void UpdateForecast(WeatherInfo weather)
    {
        CityText.Text = weather.City;
        IReadOnlyList<WeatherHourlyPoint> hourly = weather.Hourly ?? Array.Empty<WeatherHourlyPoint>();
        TrendLegend.Visibility = hourly.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
        TrendChart.SetPoints(hourly, weather.HourlyReferenceTime);
        DateTime today = DateTime.Today;
        List<WeatherForecastDay> allDays = weather.Forecast
            .Where(day => day.Date.Date >= today.AddDays(-7) && day.Date.Date <= today.AddDays(7))
            .GroupBy(day => day.Date.Date)
            .Select(group => group.First())
            .OrderBy(day => day.Date)
            .Take(15)
            .ToList();
        List<WeatherForecastDay> forecastDays = allDays
            .Where(day => day.Date.Date >= today)
            .Take(8)
            .ToList();
        int pastDayCount = allDays.Count(day => day.Date.Date < today);
        int futureDayCount = forecastDays.Count(day => day.Date.Date > today);
        DailyTrendTitle.Text = pastDayCount > 0
            ? $"过去{pastDayCount}天 · 未来{futureDayCount}天"
            : $"未来{futureDayCount}天";
        DailyTrendLegend.Visibility = allDays.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
        DailyTrendChart.SetDays(allDays);
        ForecastItems.ItemsSource = forecastDays
            .Select(day => new ForecastDisplayItem(
                day,
                WeatherIconFactory.Create(day.IconKind, day.ProviderIconCode, 34)))
            .ToList();
    }

    private void UpdatePosition(Window mainPanel)
    {
        WindowPositionHelper.PositionLeftAligned(this, mainPanel);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Hide();
    }

    private sealed class ForecastDisplayItem
    {
        public string DateLabel { get; }
        public FrameworkElement Icon { get; }
        public string Description { get; }
        public string TemperatureRange { get; }
        public string ToolTip { get; }

        public ForecastDisplayItem(WeatherForecastDay day, FrameworkElement icon)
        {
            DateTime date = day.Date.Date;
            string dayLabel = date == DateTime.Today
                ? "今天"
                : date == DateTime.Today.AddDays(1)
                    ? "明天"
                    : $"{date.Day}日";
            DateLabel = $"{dayLabel} {GetWeekday(date)}";
            Icon = icon;
            Description = day.Description;
            TemperatureRange = $"{day.MinTemperature:F0}° / {day.MaxTemperature:F0}°";
            string visibilityText = day.Visibility > 0
                ? $"能见度：{day.Visibility / 1000:F1} km\n"
                : string.Empty;
            ToolTip =
                $"{DateLabel}\n" +
                $"天气：{Description}\n" +
                $"温度：最低 {day.MinTemperature:F0}°，最高 {day.MaxTemperature:F0}°\n" +
                $"体感：最低 {day.FeelsLikeMinTemperature:F0}°，最高 {day.FeelsLikeMaxTemperature:F0}°\n" +
                $"湿度：{day.RelativeHumidityMin:F0}% - {day.RelativeHumidityMax:F0}%\n" +
                $"云量：最高 {day.CloudCover:F0}%\n" +
                $"风速：最大 {day.WindSpeed:F0} km/h\n" +
                $"降水：概率 {day.PrecipitationProbability:F0}%，累计 {day.PrecipitationSum:F1} mm\n" +
                $"紫外线：{day.UvIndexMax:F1}\n" +
                visibilityText +
                $"日出日落：{day.Sunrise} / {day.Sunset}";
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
    }
}