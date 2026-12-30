using CornerCalendar.Core.Models;
using CornerCalendar.Core.Services;
using System.Globalization;
using System.Text.Json;
using Xunit;

namespace CornerCalendar.Tests;

public sealed class OpenMeteoWeatherTests
{
    [Fact]
    public void ParseHourly_ReadsTemperatureAndFeelsLikeTemperature()
    {
        const string json = """
            {
              "hourly": {
                "time": ["2026-12-28T18:00", "2026-12-28T19:00"],
                "temperature_2m": [-0.7, -1.2],
                "apparent_temperature": [-4.5, -5.1]
              }
            }
            """;
        using JsonDocument document = JsonDocument.Parse(json);

        IReadOnlyList<WeatherHourlyPoint> hourly = OpenMeteoWeatherProvider.ParseHourly(document.RootElement);

        Assert.Equal(2, hourly.Count);
        Assert.Equal(new DateTime(2026, 12, 28, 18, 0, 0), hourly[0].Time);
        Assert.Equal(-0.7, hourly[0].Temperature, 3);
        Assert.Equal(-4.5, hourly[0].FeelsLikeTemperature, 3);
        Assert.Equal(new DateTime(2026, 12, 28, 19, 0, 0), hourly[1].Time);
        Assert.Equal(-1.2, hourly[1].Temperature, 3);
        Assert.Equal(-5.1, hourly[1].FeelsLikeTemperature, 3);
    }

    [Fact]
    public void ParseHourly_KeepsPastAndFutureHours()
    {
        DateTime start = new(2026, 12, 27, 19, 0, 0);
        List<string> times = new(49);
        List<string> temperatures = new(49);
        List<string> feelsLikeTemperatures = new(49);
        for (int index = 0; index < 49; index++)
        {
            times.Add($"\"{start.AddHours(index).ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture)}\"");
            temperatures.Add(index.ToString(CultureInfo.InvariantCulture));
            feelsLikeTemperatures.Add((index - 2).ToString(CultureInfo.InvariantCulture));
        }

        string json = $$"""
            {
              "hourly": {
                "time": [{{string.Join(",", times)}}],
                "temperature_2m": [{{string.Join(",", temperatures)}}],
                "apparent_temperature": [{{string.Join(",", feelsLikeTemperatures)}}]
              }
            }
            """;
        using JsonDocument document = JsonDocument.Parse(json);

        IReadOnlyList<WeatherHourlyPoint> hourly = OpenMeteoWeatherProvider.ParseHourly(document.RootElement);

        Assert.Equal(49, hourly.Count);
        Assert.Equal(start, hourly[0].Time);
        Assert.Equal(new DateTime(2026, 12, 28, 19, 0, 0), hourly[24].Time);
        Assert.Equal(start.AddHours(48), hourly[48].Time);
        Assert.Equal(24, hourly[24].Temperature);
        Assert.Equal(22, hourly[24].FeelsLikeTemperature);
    }

    [Fact]
    public void MarkPastHoursObserved_仅标记参考时间及之前的小时()
    {
        DateTime reference = new(2026, 12, 28, 19, 0, 0);
        List<WeatherHourlyPoint> hourly = new()
        {
            new WeatherHourlyPoint(reference.AddHours(-1), 1.0, 0.0),
            new WeatherHourlyPoint(reference, 2.0, 1.0),
            new WeatherHourlyPoint(reference.AddHours(1), 3.0, 2.0)
        };

        List<WeatherHourlyPoint> marked =
            OpenMeteoWeatherProvider.MarkPastHoursObserved(hourly, reference);

        Assert.True(marked[0].IsObserved);
        Assert.True(marked[1].IsObserved);
        Assert.False(marked[2].IsObserved);
    }

    [Fact]
    public void ResolveHourlyReferenceTime_UsesCurrentLocalHour()
    {
        const string json = """
            {
              "current": { "time": "2026-12-28T19:30" },
              "hourly": {
                "time": ["2026-12-28T19:00"],
                "temperature_2m": [1.0],
                "apparent_temperature": [0.0]
              }
            }
            """;
        using JsonDocument document = JsonDocument.Parse(json);
        IReadOnlyList<WeatherHourlyPoint> hourly = OpenMeteoWeatherProvider.ParseHourly(document.RootElement);

        DateTime? referenceTime = OpenMeteoWeatherProvider.ResolveHourlyReferenceTime(
            document.RootElement,
            hourly);

        Assert.Equal(new DateTime(2026, 12, 28, 19, 0, 0), referenceTime);
    }

    [Fact]
    public void ParseHourly_ReturnsEmptyWhenHourlyMissing()
    {
        using JsonDocument document = JsonDocument.Parse("{}");

        Assert.Empty(OpenMeteoWeatherProvider.ParseHourly(document.RootElement));
    }
}
