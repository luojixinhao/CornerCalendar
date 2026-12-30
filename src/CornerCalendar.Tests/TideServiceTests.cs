using CornerCalendar.Core.Models;
using CornerCalendar.Core.Services;
using CornerCalendar.Views.Controls;
using System.Net.Http;
using System.Text.Json;
using Xunit;

namespace CornerCalendar.Tests;

public sealed class TideServiceTests
{
    private const string TideDayJson = """
        {
          "code": "200",
          "updateTime": "2021-02-04T05:02+08:00",
          "tideTable": [
            { "fxTime": "2021-02-06T03:48+08:00", "height": "2.17", "type": "H" },
            { "fxTime": "2021-02-06T10:12+08:00", "height": "0.21", "type": "L" },
            { "fxTime": "2021-02-06T16:53+08:00", "height": "2.47", "type": "H" },
            { "fxTime": "2021-02-06T23:22+08:00", "height": "0.73", "type": "L" }
          ],
          "tideHourly": [
            { "fxTime": "2021-02-06T00:00+08:00", "height": "1.02" },
            { "fxTime": "2021-02-06T01:00+08:00", "height": 1.42 }
          ]
        }
        """;

    [Fact]
    public void ParseTideDay_读取满潮干潮和逐小时数据()
    {
        using JsonDocument document = JsonDocument.Parse(TideDayJson);

        TideDayData data = TideService.ParseTideDay(document.RootElement);

        Assert.Equal(4, data.Extremes.Count);
        Assert.Equal(new DateTime(2021, 2, 6, 3, 48, 0), data.Extremes[0].Time);
        Assert.Equal(2.17, data.Extremes[0].Height, 3);
        Assert.Equal(TideExtremeType.High, data.Extremes[0].Type);
        Assert.Equal(TideExtremeType.Low, data.Extremes[1].Type);
        Assert.Equal(TideExtremeType.High, data.Extremes[2].Type);
        Assert.Equal(2.47, data.Extremes[2].Height, 3);
        Assert.Equal(TideExtremeType.Low, data.Extremes[3].Type);

        Assert.Equal(2, data.Hourly.Count);
        Assert.Equal(new DateTime(2021, 2, 6, 0, 0, 0), data.Hourly[0].Time);
        Assert.Equal(1.02, data.Hourly[0].Height, 3);
        Assert.Equal(1.42, data.Hourly[1].Height, 3);
    }

    [Fact]
    public void ParseTideDay_错误响应抛出异常()
    {
        using JsonDocument document = JsonDocument.Parse("""{"code":"401","message":"unauthorized"}""");

        HttpRequestException exception = Assert.Throws<HttpRequestException>(
            () => TideService.ParseTideDay(document.RootElement));

        Assert.Contains("401", exception.Message);
        Assert.Contains("unauthorized", exception.Message);
    }

    [Fact]
    public void MergeTideDays_按时间排序并去重()
    {
        DateTime dayOne = new(2026, 12, 29, 0, 0, 0);
        TideDayData first = new(
            new[]
            {
                new TideExtreme(dayOne.AddHours(3), 1.0, TideExtremeType.High),
                new TideExtreme(dayOne.AddHours(10), 0.2, TideExtremeType.Low)
            },
            new[]
            {
                new TideHourlyPoint(dayOne, 0.5),
                new TideHourlyPoint(dayOne.AddHours(1), 0.8)
            });
        TideDayData second = new(
            new[]
            {
                new TideExtreme(dayOne.AddHours(3), 2.0, TideExtremeType.High),
                new TideExtreme(dayOne.AddDays(1).AddHours(4), 2.5, TideExtremeType.High)
            },
            new[]
            {
                new TideHourlyPoint(dayOne.AddHours(1), 0.9),
                new TideHourlyPoint(dayOne.AddDays(1), 1.2)
            });

        TideDayData merged = TideService.MergeTideDays(new[] { second, first });

        Assert.Equal(3, merged.Extremes.Count);
        Assert.Equal(
            new[]
            {
                dayOne.AddHours(3),
                dayOne.AddHours(10),
                dayOne.AddDays(1).AddHours(4)
            },
            merged.Extremes.Select(extreme => extreme.Time).ToArray());
        Assert.Equal(2.0, merged.Extremes[0].Height, 3);
        Assert.Equal(3, merged.Hourly.Count);
        Assert.Equal(
            new[] { dayOne, dayOne.AddHours(1), dayOne.AddDays(1) },
            merged.Hourly.Select(point => point.Time).ToArray());
        Assert.Equal(0.9, merged.Hourly[1].Height, 3);
    }

    [Fact]
    public void BuildDailySummaries_按天汇总最高满潮与最低干潮()
    {
        TideForecast forecast = new(
            "P66981",
            "老虎滩",
            38.9,
            121.6,
            new DateTime(2026, 12, 29, 1, 2, 3, DateTimeKind.Utc),
            new[]
            {
                new TideExtreme(new DateTime(2026, 12, 29, 3, 48, 0), 2.17, TideExtremeType.High),
                new TideExtreme(new DateTime(2026, 12, 29, 10, 12, 0), 0.21, TideExtremeType.Low),
                new TideExtreme(new DateTime(2026, 12, 29, 16, 53, 0), 2.47, TideExtremeType.High),
                new TideExtreme(new DateTime(2026, 12, 29, 23, 22, 0), 0.73, TideExtremeType.Low),
                new TideExtreme(new DateTime(2026, 12, 30, 4, 10, 0), 2.30, TideExtremeType.High),
                new TideExtreme(new DateTime(2026, 12, 30, 11, 5, 0), 0.15, TideExtremeType.Low)
            },
            new[]
            {
                new TideHourlyPoint(new DateTime(2026, 12, 29, 0, 0, 0), 1.02),
                new TideHourlyPoint(new DateTime(2026, 12, 30, 0, 0, 0), 1.10),
                new TideHourlyPoint(new DateTime(2026, 12, 31, 0, 0, 0), 1.20)
            });

        IReadOnlyList<TideDaySummary> days = TideService.BuildDailySummaries(forecast);

        Assert.Equal(3, days.Count);
        Assert.Equal(new DateTime(2026, 12, 29), days[0].Date);
        Assert.Equal(4, days[0].Extremes.Count);
        Assert.NotNull(days[0].High);
        TideExtreme high0 = days[0].High!;
        Assert.Equal(16, high0.Time.Hour);
        Assert.Equal(2.47, high0.Height, 3);
        Assert.NotNull(days[0].Low);
        TideExtreme low0 = days[0].Low!;
        Assert.Equal(10, low0.Time.Hour);
        Assert.Equal(0.21, low0.Height, 3);

        Assert.Equal(2, days[1].Extremes.Count);
        Assert.Equal(2.30, days[1].High!.Height, 3);
        Assert.Equal(0.15, days[1].Low!.Height, 3);

        Assert.Empty(days[2].Extremes);
        Assert.Null(days[2].High);
        Assert.Null(days[2].Low);
    }

    [Fact]
    public void ParseTideStations_按距离排序并忽略无效条目()
    {
        const string json = """
            {
              "code": "200",
              "poi": [
                { "name": "远站", "id": "P00002", "lat": "39.20", "lon": "116.20", "type": "TSTA" },
                { "name": "近站", "id": "P00001", "lat": "39.00", "lon": "116.00", "type": "TSTA" },
                { "name": "无效站", "id": "", "lat": "39.00", "lon": "116.00", "type": "TSTA" }
              ]
            }
            """;
        using JsonDocument document = JsonDocument.Parse(json);

        IReadOnlyList<TideStation> stations =
            TideService.ParseTideStations(document.RootElement, 39.0, 116.0);

        Assert.Equal(2, stations.Count);
        Assert.Equal("P00001", stations[0].Id);
        Assert.Equal("近站", stations[0].Name);
        Assert.Equal("P00002", stations[1].Id);
    }

    [Fact]
    public void ParseTideStations_无结果代码返回空集合()
    {
        using JsonDocument document = JsonDocument.Parse("""{"code":"404"}""");

        IReadOnlyList<TideStation> stations =
            TideService.ParseTideStations(document.RootElement, 39.0, 116.0);

        Assert.Empty(stations);
    }

    [Fact]
    public void ParseCityLocation_读取城市坐标和名称()
    {
        const string json = """
            {
              "code": "200",
              "location": [
                { "name": "大连", "id": "101070200", "lat": "38.91418", "lon": "121.61047" }
              ]
            }
            """;
        using JsonDocument document = JsonDocument.Parse(json);

        (double latitude, double longitude, string name) =
            TideService.ParseCityLocation(document.RootElement);

        Assert.Equal(38.91418, latitude, 5);
        Assert.Equal(121.61047, longitude, 5);
        Assert.Equal("大连", name);
    }

    [Fact]
    public void BuildCacheKey_区分同名位置的不同坐标()
    {
        WeatherProviderOptions options = new(
            WeatherProviderKind.QWeather,
            string.Empty,
            "https://abc.qweatherapi.com/",
            "developer",
            "project",
            "key",
            "private-key");
        WeatherLocation nameOnly = new() { Name = "大连" };
        WeatherLocation withCoordinates = new()
        {
            Name = "大连",
            Latitude = 38.91,
            Longitude = 121.61
        };

        string firstKey = TideService.BuildCacheKey(options, nameOnly);
        string secondKey = TideService.BuildCacheKey(options, withCoordinates);

        Assert.NotEqual(firstKey, secondKey);
        Assert.Contains("qweather-tide://abc.qweatherapi.com", firstKey);
    }

    [Fact]
    public void BuildTideRequestUrl_包含站点和日期()
    {
        string url = TideService.BuildTideRequestUrl(
            "abc.qweatherapi.com",
            "P66981",
            new DateTime(2026, 12, 29));

        Assert.Equal(
            "https://abc.qweatherapi.com/v7/ocean/tide?location=P66981&date=20261229",
            url);
    }

    [Fact]
    public void FormatPoiCoordinate_保留最多两位小数并规范零值()
    {
        Assert.Equal("116.4", TideService.FormatPoiCoordinate(116.4));
        Assert.Equal("39.92", TideService.FormatPoiCoordinate(39.916));
        Assert.Equal("0", TideService.FormatPoiCoordinate(-0.001));
    }

    [Fact]
    public void TideForecast_序列化往返保留数据()
    {
        TideForecast forecast = new(
            "P66981",
            "老虎滩",
            38.9,
            121.6,
            new DateTime(2026, 12, 29, 1, 2, 3, DateTimeKind.Utc),
            new[]
            {
                new TideExtreme(new DateTime(2026, 12, 29, 3, 48, 0), 2.17, TideExtremeType.High),
                new TideExtreme(new DateTime(2026, 12, 29, 10, 12, 0), 0.21, TideExtremeType.Low)
            },
            new[]
            {
                new TideHourlyPoint(new DateTime(2026, 12, 29, 0, 0, 0), 1.02),
                new TideHourlyPoint(new DateTime(2026, 12, 29, 1, 0, 0), 1.42)
            });

        string json = JsonSerializer.Serialize(forecast);
        TideForecast? restored = JsonSerializer.Deserialize<TideForecast>(json);

        Assert.NotNull(restored);
        Assert.Equal("P66981", restored!.StationId);
        Assert.Equal("老虎滩", restored.StationName);
        Assert.Equal(2, restored.Extremes.Count);
        Assert.Equal(TideExtremeType.High, restored.Extremes[0].Type);
        Assert.Equal(2.17, restored.Extremes[0].Height, 3);
        Assert.Equal(2, restored.Hourly.Count);
        Assert.Equal(1.42, restored.Hourly[1].Height, 3);
    }

    [Fact]
    public void 默认设置不启用潮汐功能()
    {
        Assert.False(new AppSettings().TideEnabled);
        Assert.False(AppSettings.CreateDefaults().TideEnabled);
    }

    [Fact]
    public void 潮汐阈值提供四个档位()
    {
        Assert.Equal(
            new[] { 1.0, 0.7, 0.5, 0.3 },
            TideChartThresholds.Levels.Select(level => level.Height).ToArray());
        Assert.Equal("TideThreshold03Brush", TideChartThresholds.ResolveBrushKeyForHeight(0.29, "Normal"));
        Assert.Equal("TideThreshold05Brush", TideChartThresholds.ResolveBrushKeyForHeight(0.49, "Normal"));
        Assert.Equal("TideThreshold07Brush", TideChartThresholds.ResolveBrushKeyForHeight(0.69, "Normal"));
        Assert.Equal("TideThreshold10Brush", TideChartThresholds.ResolveBrushKeyForHeight(0.99, "Normal"));
        Assert.Equal("Normal", TideChartThresholds.ResolveBrushKeyForHeight(1.0, "Normal"));
    }

    [Fact]
    public void 潮汐手动刷新冷却为十二小时()
    {
        DateTime lastUpdated = new(2026, 12, 29, 9, 39, 0, DateTimeKind.Utc);

        Assert.Equal(TimeSpan.FromHours(12), TideService.GetManualRefreshCooldownRemaining(lastUpdated, lastUpdated));
        Assert.Equal(TimeSpan.FromHours(1), TideService.GetManualRefreshCooldownRemaining(lastUpdated, lastUpdated.AddHours(11)));
        Assert.Equal(TimeSpan.Zero, TideService.GetManualRefreshCooldownRemaining(lastUpdated, lastUpdated.AddHours(12)));
        Assert.Equal(TimeSpan.Zero, TideService.GetManualRefreshCooldownRemaining(null, lastUpdated));
        Assert.Equal(TimeSpan.FromHours(12), TideService.GetManualRefreshCooldownRemaining(lastUpdated.AddHours(1), lastUpdated));
    }

    [Fact]
    public void 刷新时只保留今天前两天的潮汐历史()
    {
        DateTime today = new(2027, 1, 3);
        List<TideExtreme> extremes = new();
        List<TideHourlyPoint> hourly = new();
        for (int offset = -3; offset <= 1; offset++)
        {
            DateTime date = today.AddDays(offset);
            extremes.Add(new TideExtreme(date.AddHours(3), 2.0 + offset, TideExtremeType.High));
            hourly.Add(new TideHourlyPoint(date.AddHours(1), 1.0 + offset));
        }

        TideForecast cached = new(
            "P2895",
            "惠州港",
            22.7,
            114.5,
            new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc),
            extremes,
            hourly);

        TideDayData history = TideService.ExtractRecentHistory(cached, today);

        Assert.Equal(
            new[] { today.AddDays(-2).AddHours(3), today.AddDays(-1).AddHours(3) },
            history.Extremes.Select(extreme => extreme.Time).ToArray());
        Assert.Equal(
            new[] { today.AddDays(-2).AddHours(1), today.AddDays(-1).AddHours(1) },
            history.Hourly.Select(point => point.Time).ToArray());
    }

    [Fact]
    public void 合并历史与新数据时新数据覆盖相同时间点()
    {
        DateTime historyTime = new(2027, 1, 2, 3, 0, 0);
        TideDayData history = new(
            new[] { new TideExtreme(historyTime, 1.1, TideExtremeType.High) },
            new[] { new TideHourlyPoint(historyTime, 1.2) });
        TideDayData fresh = new(
            new[] { new TideExtreme(historyTime, 2.2, TideExtremeType.High) },
            new[] { new TideHourlyPoint(historyTime, 2.3) });

        TideDayData combined = TideService.MergeTideDays(new[] { fresh, history });

        Assert.Single(combined.Extremes);
        Assert.Equal(2.2, combined.Extremes[0].Height, 3);
        Assert.Single(combined.Hourly);
        Assert.Equal(2.3, combined.Hourly[0].Height, 3);
    }
}
