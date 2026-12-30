using CornerCalendar.Core.Models;
using CornerCalendar.Core.Services;
using System.Text.Json;
using Xunit;

namespace CornerCalendar.Tests;

public sealed class WeatherRefreshTests
{
    [Fact]
    public void 旧版天气缓存缺少逐小时字段时仍可反序列化()
    {
        const string json = """
            {
              "City": "北京",
              "Temperature": 1.2,
              "Description": "晴",
              "IconKind": 0,
              "FeelsLikeTemperature": -2.5,
              "RelativeHumidity": 46,
              "WindSpeed": 9,
              "Precipitation": 0,
              "CloudCover": 18,
              "UvIndex": 2.4,
              "DewPoint": -8.1,
              "Visibility": 22000,
              "Forecast": []
            }
            """;

        WeatherInfo? weather = JsonSerializer.Deserialize<WeatherInfo>(json);

        Assert.NotNull(weather);
        Assert.Equal("北京", weather!.City);
        Assert.Null(weather.Hourly);
        Assert.Null(weather.HourlyReferenceTime);
    }

    [Fact]
    public void 旧版历史缓存缺少种子标记时按实时数据反序列化()
    {
        const string hourlyJson = """
            [
              {
                "Time": "2026-12-28T10:00:00",
                "Temperature": 1.5,
                "FeelsLikeTemperature": 0.5
              }
            ]
            """;
        const string dailyJson = """
            [
              {
                "Date": "2026-12-28T00:00:00",
                "MaxTemperature": 2.0,
                "MinTemperature": -1.0,
                "FeelsLikeMaxTemperature": 2.0,
                "FeelsLikeMinTemperature": -1.0,
                "RelativeHumidityMax": 60,
                "RelativeHumidityMin": 40,
                "CloudCover": 30,
                "Visibility": 20000,
                "Description": "晴",
                "IconKind": 0,
                "PrecipitationProbability": 10,
                "WindSpeed": 8,
                "PrecipitationSum": 0,
                "UvIndexMax": 2,
                "Sunrise": "07:00",
                "Sunset": "17:00"
              }
            ]
            """;

        List<WeatherHourlyPoint>? hourly =
            JsonSerializer.Deserialize<List<WeatherHourlyPoint>>(hourlyJson);
        List<WeatherForecastDay>? daily =
            JsonSerializer.Deserialize<List<WeatherForecastDay>>(dailyJson);

        Assert.NotNull(hourly);
        Assert.Single(hourly!);
        Assert.False(hourly![0].IsSeed);
        Assert.NotNull(daily);
        Assert.Single(daily!);
        Assert.False(daily![0].IsSeed);
    }

    [Fact]
    public void 旧版和风天气缓存将过去数据标记为种子()
    {
        DateTime reference = new(2026, 12, 29, 12, 0, 0);
        WeatherInfo weather = new(
            "淡水",
            9.51,
            "多云",
            WeatherIconKind.Cloudy,
            6.67,
            60,
            8,
            0,
            40,
            1.0,
            10.0,
            20000,
            new[]
            {
                new WeatherForecastDay(
                    reference.Date.AddDays(-1), 10, 5, 10, 5, 60, 40, 30, 20000,
                    "晴", WeatherIconKind.Clear, 10, 8, 0, 2, "07:00", "17:00"),
                new WeatherForecastDay(
                    reference.Date, 12, 6, 12, 6, 60, 40, 30, 20000,
                    "晴", WeatherIconKind.Clear, 10, 8, 0, 2, "07:00", "17:00"),
                new WeatherForecastDay(
                    reference.Date.AddDays(1), 13, 7, 13, 7, 60, 40, 30, 20000,
                    "晴", WeatherIconKind.Clear, 10, 8, 0, 2, "07:00", "17:00")
            },
            null,
            new[]
            {
                new WeatherHourlyPoint(reference.AddHours(-1), 8.0, 6.0),
                new WeatherHourlyPoint(reference, 9.0, 7.0),
                new WeatherHourlyPoint(reference.AddHours(1), 10.0, 8.0)
            },
            reference);

        WeatherInfo migrated = WeatherService.MarkLegacySeedWeather(weather);

        Assert.NotNull(migrated.Hourly);
        Assert.True(migrated.Hourly![0].IsSeed);
        Assert.False(migrated.Hourly[1].IsSeed);
        Assert.False(migrated.Hourly[2].IsSeed);
        Assert.True(migrated.Forecast[0].IsSeed);
        Assert.False(migrated.Forecast[1].IsSeed);
        Assert.False(migrated.Forecast[2].IsSeed);
    }

    [Fact]
    public void 当前小时曲线使用实时天气覆盖同时间预报()
    {
        DateTime currentHour = new(2026, 12, 28, 22, 0, 0);
        WeatherInfo weather = new(
            "淡水",
            9.51,
            "多云",
            WeatherIconKind.Cloudy,
            6.67,
            60,
            8,
            0,
            40,
            1.0,
            10.0,
            20000,
            Array.Empty<WeatherForecastDay>(),
            null,
            new[]
            {
                new WeatherHourlyPoint(currentHour, 12.47, 10.31),
                new WeatherHourlyPoint(currentHour.AddHours(1), 13.36, 11.21)
            },
            currentHour);

        WeatherInfo updated = WeatherService.ApplyCurrentObservation(weather);

        Assert.NotNull(updated.Hourly);
        Assert.Equal(2, updated.Hourly!.Count);
        Assert.Equal(currentHour, updated.Hourly[0].Time);
        Assert.Equal(9.51, updated.Hourly[0].Temperature, 3);
        Assert.Equal(6.67, updated.Hourly[0].FeelsLikeTemperature, 3);
        Assert.True(updated.Hourly[0].IsObserved);
        Assert.False(updated.Hourly[1].IsObserved);
        Assert.Equal(13.36, updated.Hourly[1].Temperature, 3);
        Assert.Equal(currentHour, updated.HourlyReferenceTime);
    }

    [Fact]
    public void 旧版小时缓存将参考时间之前的非种子点迁移为已观测()
    {
        DateTime reference = new(2026, 12, 30, 8, 0, 0);
        WeatherInfo weather = new(
            "淡水",
            9.51,
            "多云",
            WeatherIconKind.Cloudy,
            6.67,
            60,
            8,
            0,
            40,
            1.0,
            10.0,
            20000,
            Array.Empty<WeatherForecastDay>(),
            null,
            new[]
            {
                new WeatherHourlyPoint(reference.AddHours(-2), 1.0, 0.0, IsSeed: true),
                new WeatherHourlyPoint(reference.AddHours(-1), 2.0, 1.0),
                new WeatherHourlyPoint(reference.AddHours(1), 3.0, 2.0)
            },
            reference);

        WeatherInfo migrated = WeatherService.MarkLegacyObservedWeather(weather);

        Assert.NotNull(migrated.Hourly);
        Assert.True(migrated.Hourly![0].IsSeed);
        Assert.False(migrated.Hourly[0].IsObserved);
        Assert.True(migrated.Hourly[1].IsObserved);
        Assert.False(migrated.Hourly[2].IsObserved);
    }

    [Fact]
    public void 当前小时缺失时用实时天气补齐曲线起点()
    {
        DateTime currentHour = new(2026, 12, 28, 22, 0, 0);
        WeatherInfo weather = new(
            "淡水",
            9.51,
            "多云",
            WeatherIconKind.Cloudy,
            6.67,
            60,
            8,
            0,
            40,
            1.0,
            10.0,
            20000,
            Array.Empty<WeatherForecastDay>(),
            null,
            new[] { new WeatherHourlyPoint(currentHour.AddHours(1), 13.36, 11.21) },
            currentHour);

        WeatherInfo updated = WeatherService.ApplyCurrentObservation(weather);

        Assert.NotNull(updated.Hourly);
        Assert.Equal(2, updated.Hourly!.Count);
        Assert.Equal(currentHour, updated.Hourly[0].Time);
        Assert.Equal(9.51, updated.Hourly[0].Temperature, 3);
        Assert.Equal(13.36, updated.Hourly[1].Temperature, 3);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(120)]
    [InlineData(240)]
    public void 支持的天气刷新频率均采用对应缓存时长(int minutes)
    {
        Assert.True(WeatherService.IsSupportedRefreshMinutes(minutes));
        Assert.Equal(TimeSpan.FromMinutes(minutes), WeatherService.GetCacheLifetime(minutes));
    }

    [Fact]
    public void 不支持的天气刷新频率回退默认缓存时长()
    {
        Assert.False(WeatherService.IsSupportedRefreshMinutes(15));
        Assert.Equal(
            TimeSpan.FromMinutes(WeatherService.DefaultWeatherRefreshMinutes),
            WeatherService.GetCacheLifetime(15));
    }
}
