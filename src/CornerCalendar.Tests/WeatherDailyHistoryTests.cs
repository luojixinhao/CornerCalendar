using CornerCalendar.Core.Models;
using CornerCalendar.Core.Services;
using Xunit;

namespace CornerCalendar.Tests;

public sealed class WeatherDailyHistoryTests
{
    [Fact]
    public void 种子补齐缺失日期且保留已有历史()
    {
        DateTime referenceDate = new(2026, 12, 28);
        List<WeatherForecastDay> existing = new()
        {
            CreateDay(referenceDate.AddDays(-1), -2, 8)
        };
        List<WeatherForecastDay> seed = new()
        {
            CreateDay(referenceDate.AddDays(-2), -4, 6),
            CreateDay(referenceDate.AddDays(-1), -3, 7),
            CreateDay(referenceDate, -1, 9)
        };

        List<WeatherForecastDay> merged = WeatherDailyHistoryService.MergeSeed(existing, seed);

        Assert.Equal(3, merged.Count);
        Assert.Equal(8, merged[1].MaxTemperature);
        Assert.False(merged[1].IsSeed);
        Assert.Equal(6, merged[0].MaxTemperature);
        Assert.True(merged[0].IsSeed);
        Assert.Equal(9, merged[2].MaxTemperature);
        Assert.True(merged[2].IsSeed);
    }

    [Fact]
    public void 旧版和风逐日历史将过去日期标记为种子()
    {
        DateTime today = new(2026, 12, 29);
        List<WeatherForecastDay> legacy = new()
        {
            CreateDay(today.AddDays(-1), 0, 8),
            CreateDay(today, 1, 9),
            CreateDay(today.AddDays(1), 2, 10)
        };

        List<WeatherForecastDay> migrated =
            WeatherDailyHistoryService.MarkLegacySeedDays(legacy, today);

        Assert.True(migrated[0].IsSeed);
        Assert.False(migrated[1].IsSeed);
        Assert.False(migrated[2].IsSeed);
    }

    [Fact]
    public void 新数据覆盖种子日期后按实时数据展示()
    {
        DateTime referenceDate = new(2026, 12, 28);
        List<WeatherForecastDay> seed = new()
        {
            CreateDay(referenceDate.AddDays(-1), -2, 8),
            CreateDay(referenceDate, -1, 9)
        };
        List<WeatherForecastDay> seededHistory = WeatherDailyHistoryService.MergeSeed(null, seed);
        Assert.All(seededHistory, day => Assert.True(day.IsSeed));

        List<WeatherForecastDay> current = new()
        {
            CreateDay(referenceDate, 0, 20)
        };
        WeatherInfo weather = CreateWeather(current, referenceDate);

        WeatherInfo merged = WeatherDailyHistoryService.MergeForForecast(weather, seededHistory);

        Assert.Equal(2, merged.Forecast.Count);
        Assert.True(merged.Forecast[0].IsSeed);
        Assert.False(merged.Forecast[1].IsSeed);
        Assert.Equal(20, merged.Forecast[1].MaxTemperature);
    }

    [Fact]
    public void 新数据覆盖同日期并滚动保留过去七天()
    {
        DateTime referenceDate = new(2026, 12, 28);
        List<WeatherForecastDay> previous = new();
        for (int offset = -8; offset <= 0; offset++)
            previous.Add(CreateDay(referenceDate.AddDays(offset), offset - 10, offset));

        List<WeatherForecastDay> current = new()
        {
            CreateDay(referenceDate, -1, 20),
            CreateDay(referenceDate.AddDays(1), 0, 21)
        };
        WeatherInfo weather = CreateWeather(current, referenceDate);

        WeatherInfo merged = WeatherDailyHistoryService.MergeForForecast(weather, previous);

        Assert.Equal(9, merged.Forecast.Count);
        Assert.Equal(referenceDate.AddDays(-7), merged.Forecast[0].Date.Date);
        Assert.Equal(referenceDate.AddDays(1), merged.Forecast[^1].Date.Date);
        WeatherForecastDay today = merged.Forecast.Single(day => day.Date.Date == referenceDate);
        Assert.Equal(20, today.MaxTemperature);
        Assert.Equal(-1, today.MinTemperature);
    }

    private static WeatherForecastDay CreateDay(DateTime date, double minTemperature, double maxTemperature)
    {
        return new WeatherForecastDay(
            date,
            maxTemperature,
            minTemperature,
            maxTemperature,
            minTemperature,
            60,
            40,
            30,
            20000,
            "晴",
            WeatherIconKind.Clear,
            10,
            8,
            0,
            2,
            "07:00",
            "17:00");
    }

    private static WeatherInfo CreateWeather(
        IReadOnlyList<WeatherForecastDay> forecast,
        DateTime referenceDate)
    {
        return new WeatherInfo(
            "北京",
            3.0,
            "晴",
            WeatherIconKind.Clear,
            2.0,
            50,
            8,
            0,
            20,
            2.0,
            -4.0,
            20000,
            forecast,
            null,
            Array.Empty<WeatherHourlyPoint>(),
            referenceDate.AddHours(12));
    }
}
