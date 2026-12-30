using CornerCalendar.Core.Models;
using CornerCalendar.Core.Services;
using CornerCalendar.Views.Controls;
using Xunit;

namespace CornerCalendar.Tests;

public sealed class WeatherHourlyHistoryTests
{
    [Fact]
    public void 未实际更新的过去小时使用种子样式而未来预报保持亮色()
    {
        DateTime reference = new(2026, 12, 30, 8, 0, 0);
        WeatherHourlyPoint pastForecast = new(reference.AddHours(-1), 1.0, 0.0);
        WeatherHourlyPoint pastObserved = new(
            reference.AddHours(-2),
            2.0,
            1.0,
            IsObserved: true);
        WeatherHourlyPoint futureForecast = new(reference.AddHours(1), 3.0, 2.0);
        WeatherHourlyPoint pastSeed = new(reference.AddHours(-3), 4.0, 3.0, IsSeed: true);

        Assert.True(WeatherTrendChart.ShouldUseSeedStyle(pastForecast, reference));
        Assert.False(WeatherTrendChart.ShouldUseSeedStyle(pastObserved, reference));
        Assert.False(WeatherTrendChart.ShouldUseSeedStyle(futureForecast, reference));
        Assert.True(WeatherTrendChart.ShouldUseSeedStyle(pastSeed, reference));
    }

    [Fact]
    public void 旧版小时历史将过去非种子点迁移为已观测()
    {
        DateTime reference = new(2026, 12, 30, 8, 0, 0);
        List<WeatherHourlyPoint> legacy = new()
        {
            new WeatherHourlyPoint(reference.AddHours(-2), 1.0, 0.0, IsSeed: true),
            new WeatherHourlyPoint(reference.AddHours(-1), 2.0, 1.0),
            new WeatherHourlyPoint(reference.AddHours(1), 3.0, 2.0)
        };

        List<WeatherHourlyPoint> migrated =
            WeatherHourlyHistoryService.MarkLegacyObservedPoints(legacy, reference);

        Assert.True(migrated[0].IsSeed);
        Assert.False(migrated[0].IsObserved);
        Assert.True(migrated[1].IsObserved);
        Assert.False(migrated[2].IsObserved);
    }

    [Fact]
    public void 合并本地历史后补齐过去小时并保留最新数据()
    {
        DateTime reference = new(2026, 12, 28, 19, 0, 0);
        List<WeatherHourlyPoint> previous = new()
        {
            new WeatherHourlyPoint(reference.AddHours(-2), 1.0, 0.0),
            new WeatherHourlyPoint(reference.AddHours(-1), 2.0, 1.0),
            new WeatherHourlyPoint(reference.AddHours(-30), 9.0, 8.0)
        };
        List<WeatherHourlyPoint> current = new()
        {
            new WeatherHourlyPoint(reference.AddHours(-1), 5.0, 4.0),
            new WeatherHourlyPoint(reference, 3.0, 2.0),
            new WeatherHourlyPoint(reference.AddHours(1), 4.0, 3.0)
        };
        WeatherInfo weather = CreateWeather(current, reference);

        WeatherInfo merged = WeatherHourlyHistoryService.MergeForCurve(weather, previous);

        Assert.NotNull(merged.Hourly);
        Assert.Equal(
            new[]
            {
                reference.AddHours(-2),
                reference.AddHours(-1),
                reference,
                reference.AddHours(1)
            },
            merged.Hourly!.Select(point => point.Time).ToArray());
        Assert.Equal(5.0, merged.Hourly[1].Temperature);
        Assert.Equal(4.0, merged.Hourly[1].FeelsLikeTemperature);
        Assert.Equal(reference, merged.HourlyReferenceTime);
    }

    [Fact]
    public void OpenMeteo种子补齐历史后由新数据覆盖相同时间点()
    {
        DateTime reference = new(2026, 12, 28, 19, 0, 0);
        List<WeatherHourlyPoint> seed = new()
        {
            new WeatherHourlyPoint(reference.AddHours(-1), 1.0, 0.0),
            new WeatherHourlyPoint(reference, 2.0, 1.0)
        };
        List<WeatherHourlyPoint> seededHistory = WeatherHourlyHistoryService.MergeSeed(null, seed);
        Assert.Equal(2, seededHistory.Count);
        Assert.All(seededHistory, point => Assert.True(point.IsSeed));

        List<WeatherHourlyPoint> newWeather = new()
        {
            new WeatherHourlyPoint(reference, 6.0, 5.0),
            new WeatherHourlyPoint(reference.AddHours(1), 7.0, 6.0)
        };
        WeatherInfo weather = CreateWeather(newWeather, reference);

        WeatherInfo merged = WeatherHourlyHistoryService.MergeForCurve(weather, seededHistory);

        Assert.NotNull(merged.Hourly);
        Assert.Equal(3, merged.Hourly!.Count);
        Assert.Equal(1.0, merged.Hourly[0].Temperature);
        Assert.True(merged.Hourly[0].IsSeed);
        Assert.Equal(6.0, merged.Hourly[1].Temperature);
        Assert.Equal(5.0, merged.Hourly[1].FeelsLikeTemperature);
        Assert.False(merged.Hourly[1].IsSeed);
        Assert.Equal(7.0, merged.Hourly[2].Temperature);
        Assert.False(merged.Hourly[2].IsSeed);
    }

    [Fact]
    public void 旧版和风小时历史将过去小时标记为种子()
    {
        DateTime currentHour = new(2026, 12, 29, 12, 0, 0);
        List<WeatherHourlyPoint> legacy = new()
        {
            new WeatherHourlyPoint(currentHour.AddHours(-1), 1.0, 0.0),
            new WeatherHourlyPoint(currentHour, 2.0, 1.0),
            new WeatherHourlyPoint(currentHour.AddHours(1), 3.0, 2.0)
        };

        List<WeatherHourlyPoint> migrated =
            WeatherHourlyHistoryService.MarkLegacySeedPoints(legacy, currentHour);

        Assert.True(migrated[0].IsSeed);
        Assert.False(migrated[1].IsSeed);
        Assert.False(migrated[2].IsSeed);
    }

    [Fact]
    public void 种子不覆盖已有实时小时数据()
    {
        DateTime reference = new(2026, 12, 28, 19, 0, 0);
        List<WeatherHourlyPoint> existing = new()
        {
            new WeatherHourlyPoint(reference.AddHours(-1), 5.0, 4.0)
        };
        List<WeatherHourlyPoint> seed = new()
        {
            new WeatherHourlyPoint(reference.AddHours(-1), 1.0, 0.0),
            new WeatherHourlyPoint(reference, 2.0, 1.0)
        };

        List<WeatherHourlyPoint> merged = WeatherHourlyHistoryService.MergeSeed(existing, seed);

        Assert.Equal(2, merged.Count);
        Assert.Equal(5.0, merged[0].Temperature);
        Assert.False(merged[0].IsSeed);
        Assert.Equal(2.0, merged[1].Temperature);
        Assert.True(merged[1].IsSeed);
    }

    [Fact]
    public void 没有历史数据时保留数据源返回的小时数据()
    {
        DateTime reference = new(2026, 12, 28, 19, 0, 0);
        List<WeatherHourlyPoint> current = new()
        {
            new WeatherHourlyPoint(reference, 3.0, 2.0),
            new WeatherHourlyPoint(reference.AddHours(1), 4.0, 3.0)
        };
        WeatherInfo weather = CreateWeather(current, reference);

        WeatherInfo merged = WeatherHourlyHistoryService.MergeForCurve(weather, previous: null);

        Assert.NotNull(merged.Hourly);
        Assert.Equal(2, merged.Hourly!.Count);
        Assert.Equal(reference, merged.Hourly[0].Time);
        Assert.Equal(reference.AddHours(1), merged.Hourly[1].Time);
    }

    private static WeatherInfo CreateWeather(
        IReadOnlyList<WeatherHourlyPoint> hourly,
        DateTime referenceTime)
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
            Array.Empty<WeatherForecastDay>(),
            null,
            hourly,
            referenceTime);
    }
}
