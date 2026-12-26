using CornerCalendar.Core.Models;
using CornerCalendar.Core.Services;
using System.Net.Http;
using System.Text.Json;
using Xunit;

namespace CornerCalendar.Tests;

public sealed class WeatherLocationSearchTests
{
    [Fact]
    public void ParseOpenMeteoResults_ReturnsRegionForDuplicateCityNames()
    {
        const string json = """
        {
          "results": [
            { "name": "淡水", "country": "台湾", "admin1": "中国台北", "admin2": "新北市", "admin3": "淡水區", "latitude": 25.17196, "longitude": 121.4429 },
            { "name": "淡水", "country": "中国", "admin1": "广东", "admin2": "惠州市", "admin3": "惠阳区", "latitude": 22.7984, "longitude": 114.46716 },
            { "name": "淡水", "country": "中国", "admin1": "广东", "latitude": 22.91319, "longitude": 115.67995 }
          ]
        }
        """;

        using JsonDocument document = JsonDocument.Parse(json);
        IReadOnlyList<WeatherLocationCandidate> candidates =
            WeatherLocationSearchService.ParseOpenMeteoResults(document.RootElement);

        Assert.Equal(3, candidates.Count);
        Assert.Equal("淡水", candidates[0].Name);
        Assert.Equal("台湾 · 中国台北 · 新北市 · 淡水區", candidates[0].Region);
        Assert.Equal(25.17196, candidates[0].Latitude, 5);
        Assert.Equal("中国 · 广东 · 惠州市 · 惠阳区", candidates[1].Region);
        Assert.Equal(22.7984, candidates[1].Latitude, 4);
        Assert.Equal("中国 · 广东", candidates[2].Region);
    }

    [Fact]
    public void ParseOpenMeteoResults_ReturnsEmptyWithoutResults()
    {
        using JsonDocument document = JsonDocument.Parse("""{"generationtime_ms":0.1}""");

        Assert.Empty(WeatherLocationSearchService.ParseOpenMeteoResults(document.RootElement));
    }

    [Fact]
    public void ParseQWeatherLocations_ReadsCandidatesAndRegion()
    {
        const string json = """
        {
          "code": "200",
          "location": [
            { "name": "淡水", "id": "101280601", "lat": "22.79", "lon": "114.46", "adm2": "惠州市", "adm1": "广东省", "country": "中国" },
            { "name": "淡水", "id": "101340101", "lat": "25.17", "lon": "121.44", "adm2": "新北市", "adm1": "台湾省", "country": "中国" }
          ]
        }
        """;

        using JsonDocument document = JsonDocument.Parse(json);
        IReadOnlyList<WeatherLocationCandidate> candidates =
            WeatherLocationSearchService.ParseQWeatherLocations(document.RootElement);

        Assert.Equal(2, candidates.Count);
        Assert.Equal("淡水", candidates[0].Name);
        Assert.Equal("中国 · 广东省 · 惠州市", candidates[0].Region);
        Assert.Equal(22.79, candidates[0].Latitude, 2);
        Assert.Equal(114.46, candidates[0].Longitude, 2);
        Assert.Equal("中国 · 台湾省 · 新北市", candidates[1].Region);
    }

    [Fact]
    public void ParseQWeatherLocations_AcceptsSingleLocationWithoutCode()
    {
        const string json = """
        {
          "location": { "name": "惠阳", "lat": 22.79, "lon": 114.46, "adm2": "惠州市", "adm1": "广东省", "country": "中国" }
        }
        """;

        using JsonDocument document = JsonDocument.Parse(json);
        WeatherLocationCandidate candidate = Assert.Single(
            WeatherLocationSearchService.ParseQWeatherLocations(document.RootElement));

        Assert.Equal("惠阳", candidate.Name);
        Assert.Equal("中国 · 广东省 · 惠州市", candidate.Region);
    }

    [Fact]
    public void ParseQWeatherLocations_ReturnsEmptyForNoMatchCode()
    {
        using JsonDocument document = JsonDocument.Parse("""{"code":"404"}""");

        Assert.Empty(WeatherLocationSearchService.ParseQWeatherLocations(document.RootElement));
    }

    [Fact]
    public void ParseQWeatherLocations_ThrowsForErrorCode()
    {
        using JsonDocument document = JsonDocument.Parse("""{"code":"401","message":"unauthorized"}""");

        HttpRequestException ex = Assert.Throws<HttpRequestException>(
            () => WeatherLocationSearchService.ParseQWeatherLocations(document.RootElement));
        Assert.Contains("401", ex.Message);
    }

    [Fact]
    public void BuildRegion_RemovesDuplicateAndEmptyParts()
    {
        Assert.Equal(
            "中国 · 北京市",
            WeatherLocationSearchService.BuildRegion("东城", "中国", "北京市", "北京", ""));
        Assert.Equal(
            "中国 · 北京市",
            WeatherLocationSearchService.BuildRegion("东城", "中国", "北京", "北京市"));
        Assert.Equal(
            "中国 · 广东 · 惠州市",
            WeatherLocationSearchService.BuildRegion("惠州", "中国", "广东", "惠州市", "惠州"));
    }

    [Fact]
    public void AddUniqueCandidates_MergesOpenMeteoWithoutDuplicateTaiwanDanshui()
    {
        List<WeatherLocationCandidate> merged = new();
        WeatherLocationSearchService.AddUniqueCandidates(merged, new[]
        {
            new WeatherLocationCandidate("淡水区", "中国 · 台湾省 · 新北市", 25.16667, 121.43333)
        });
        WeatherLocationSearchService.AddUniqueCandidates(merged, new[]
        {
            new WeatherLocationCandidate("淡水", "台湾 · 中国台北 · 新北市 · 淡水區", 25.17196, 121.4429),
            new WeatherLocationCandidate("淡水", "中国 · 广东 · 惠州市 · 惠阳区", 22.7984, 114.46716)
        });

        Assert.Equal(2, merged.Count);
        Assert.Contains(merged, candidate => candidate.Region.Contains("新北市"));
        Assert.Contains(merged, candidate => candidate.Region.Contains("惠阳区"));
    }

    [Fact]
    public void BuildCacheKey_KeepsLegacyNameKeyAndDistinguishesCoordinates()
    {
        string legacy = WeatherService.BuildCacheKey(
            "open-meteo", new WeatherLocation { Name = "淡水" });
        Assert.Equal("open-meteo\n淡水", legacy);

        string automatic = WeatherService.BuildCacheKey(
            "open-meteo", new WeatherLocation());
        Assert.Equal("open-meteo\n", automatic);

        string coordinates = WeatherService.BuildCacheKey(
            "open-meteo",
            new WeatherLocation
            {
                Name = "淡水",
                Latitude = 22.7984,
                Longitude = 114.46716
            });
        Assert.Equal("open-meteo\ngeo:22.79840,114.46716|淡水", coordinates);
    }
}
