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
        Assert.Equal(13.36, updated.Hourly[1].Temperature, 3);
        Assert.Equal(currentHour, updated.HourlyReferenceTime);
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
