using CornerCalendar.Core.Models;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace CornerCalendar.Core.Services;

public static class TideService
{
    public const int ForecastDayCount = 10;
    public const double StationSearchRadiusKm = 50;
    public const int ManualRefreshCooldownHours = 12;
    private const int MaxConcurrentRequests = 4;
    private static readonly TimeSpan ManualRefreshCooldown =
        TimeSpan.FromHours(ManualRefreshCooldownHours);

    private static readonly object CacheSync = new();
    private static readonly Dictionary<string, TideForecast> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly string CachePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CornerCalendar",
        "tide-cache.json");

    private static bool _cacheLoaded;

    public static async Task<TideForecast?> GetTideAsync(
        WeatherLocation location,
        WeatherProviderOptions providerOptions,
        CancellationToken cancellationToken = default,
        bool forceRefresh = false)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(providerOptions);

        string cacheKey = BuildCacheKey(providerOptions, location);
        if (!forceRefresh)
        {
            TideForecast? cached = GetCachedTide(cacheKey);
            if (cached != null
                && ((cached.Extremes?.Count ?? 0) > 0 || (cached.Hourly?.Count ?? 0) > 0))
            {
                return cached;
            }
        }

        return await RefreshTideCoreAsync(cacheKey, location, providerOptions, cancellationToken);
    }

    internal static string BuildCacheKey(WeatherProviderOptions options, WeatherLocation location)
    {
        string host = QWeatherWeatherProvider.TryNormalizeApiHost(options.ApiHost, out string normalized)
            ? normalized
            : (options.ApiHost ?? string.Empty).Trim();
        return WeatherService.BuildCacheKey($"qweather-tide://{host}", location);
    }

    internal static TimeSpan GetManualRefreshCooldownRemaining(
        DateTime? lastUpdatedAtUtc,
        DateTime utcNow)
    {
        if (lastUpdatedAtUtc is not DateTime lastUpdated)
            return TimeSpan.Zero;

        DateTime availableAt = lastUpdated + ManualRefreshCooldown;
        if (utcNow >= availableAt)
            return TimeSpan.Zero;

        TimeSpan remaining = availableAt - utcNow;
        return remaining > ManualRefreshCooldown ? ManualRefreshCooldown : remaining;
    }

    internal static string BuildTideRequestUrl(string host, string stationId, DateTime date)
        => $"https://{host}/v7/ocean/tide?location={Uri.EscapeDataString(stationId)}" +
           $"&date={date.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}";

    internal static string FormatPoiCoordinate(double value)
    {
        double rounded = Math.Round(value, 2);
        if (rounded == 0)
            rounded = 0;

        return rounded.ToString("0.##", CultureInfo.InvariantCulture);
    }

    internal static TideDayData ParseTideDay(JsonElement root)
    {
        if (TryReadError(root, out string code, out string message))
            throw new HttpRequestException(FormatError("和风天气潮汐请求", code, message));

        List<TideExtreme> extremes = new();
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("tideTable", out JsonElement table)
            && table.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in table.EnumerateArray())
            {
                DateTime? time = ParseTime(Text(item, string.Empty, "fxTime"));
                TideExtremeType? type = ParseExtremeType(Text(item, string.Empty, "type"));
                if (time == null
                    || type == null
                    || !TryReadNumber(item, "height", out double height))
                {
                    continue;
                }

                extremes.Add(new TideExtreme(time.Value, height, type.Value));
            }
        }

        List<TideHourlyPoint> hourly = new();
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("tideHourly", out JsonElement hourlyElement)
            && hourlyElement.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in hourlyElement.EnumerateArray())
            {
                DateTime? time = ParseTime(Text(item, string.Empty, "fxTime"));
                if (time == null || !TryReadNumber(item, "height", out double height))
                    continue;

                hourly.Add(new TideHourlyPoint(time.Value, height));
            }
        }

        return new TideDayData(extremes, hourly);
    }

    internal static TideDayData MergeTideDays(IEnumerable<TideDayData> days)
    {
        Dictionary<DateTime, TideExtreme> extremes = new();
        Dictionary<DateTime, TideHourlyPoint> hourly = new();
        foreach (TideDayData day in days)
        {
            foreach (TideExtreme extreme in day.Extremes)
                extremes.TryAdd(extreme.Time, extreme);
            foreach (TideHourlyPoint point in day.Hourly)
                hourly.TryAdd(point.Time, point);
        }

        return new TideDayData(
            extremes.Values.OrderBy(extreme => extreme.Time).ToArray(),
            hourly.Values.OrderBy(point => point.Time).ToArray());
    }

    internal static TideDayData ExtractRecentHistory(
        TideForecast? cached,
        DateTime today,
        int historyDays = 2)
    {
        if (cached == null || historyDays <= 0)
            return new TideDayData(Array.Empty<TideExtreme>(), Array.Empty<TideHourlyPoint>());

        DateTime todayDate = today.Date;
        DateTime cutoff = todayDate.AddDays(-historyDays);
        TideExtreme[] extremes = (cached.Extremes ?? Array.Empty<TideExtreme>())
            .Where(extreme => extreme.Time.Date >= cutoff && extreme.Time.Date < todayDate)
            .OrderBy(extreme => extreme.Time)
            .ToArray();
        TideHourlyPoint[] hourly = (cached.Hourly ?? Array.Empty<TideHourlyPoint>())
            .Where(point => point.Time.Date >= cutoff && point.Time.Date < todayDate)
            .OrderBy(point => point.Time)
            .ToArray();
        return new TideDayData(extremes, hourly);
    }

    internal static IReadOnlyList<TideDaySummary> BuildDailySummaries(TideForecast forecast)
    {
        ArgumentNullException.ThrowIfNull(forecast);

        IReadOnlyList<TideExtreme> extremes = forecast.Extremes ?? Array.Empty<TideExtreme>();
        IReadOnlyList<TideHourlyPoint> hourly = forecast.Hourly ?? Array.Empty<TideHourlyPoint>();

        SortedSet<DateTime> dates = new();
        foreach (TideExtreme extreme in extremes)
            dates.Add(extreme.Time.Date);
        foreach (TideHourlyPoint point in hourly)
            dates.Add(point.Time.Date);

        List<TideDaySummary> days = new(dates.Count);
        foreach (DateTime date in dates)
        {
            List<TideExtreme> dayExtremes = extremes
                .Where(extreme => extreme.Time.Date == date)
                .OrderBy(extreme => extreme.Time)
                .ToList();
            TideExtreme? high = dayExtremes
                .Where(extreme => extreme.Type == TideExtremeType.High)
                .OrderByDescending(extreme => extreme.Height)
                .ThenBy(extreme => extreme.Time)
                .FirstOrDefault();
            TideExtreme? low = dayExtremes
                .Where(extreme => extreme.Type == TideExtremeType.Low)
                .OrderBy(extreme => extreme.Height)
                .ThenBy(extreme => extreme.Time)
                .FirstOrDefault();
            days.Add(new TideDaySummary(date, dayExtremes, high, low));
        }

        return days;
    }

    internal static (double Latitude, double Longitude, string Name) ParseCityLocation(JsonElement root)
    {
        if (TryReadError(root, out string code, out string message))
        {
            if (code is "404" or "204")
                return (double.NaN, double.NaN, string.Empty);

            throw new HttpRequestException(FormatError("和风天气城市查询", code, message));
        }

        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("location", out JsonElement locations))
        {
            return (double.NaN, double.NaN, string.Empty);
        }

        JsonElement first = locations.ValueKind == JsonValueKind.Array
            ? locations.EnumerateArray().FirstOrDefault()
            : locations;
        if (first.ValueKind != JsonValueKind.Object
            || !TryReadNumber(first, "lat", out double latitude)
            || !TryReadNumber(first, "lon", out double longitude)
            || !IsValidCoordinate(latitude, longitude))
        {
            return (double.NaN, double.NaN, string.Empty);
        }

        return (latitude, longitude, Text(first, string.Empty, "name"));
    }

    internal static IReadOnlyList<TideStation> ParseTideStations(
        JsonElement root,
        double originLatitude,
        double originLongitude)
    {
        if (TryReadError(root, out string code, out string message))
        {
            if (code is "404" or "204")
                return Array.Empty<TideStation>();

            throw new HttpRequestException(FormatError("和风天气潮汐站查询", code, message));
        }

        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("poi", out JsonElement pois))
        {
            return Array.Empty<TideStation>();
        }

        List<TideStation> stations = new();
        if (pois.ValueKind == JsonValueKind.Object)
            AddStation(stations, pois);
        else if (pois.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in pois.EnumerateArray())
                AddStation(stations, item);
        }

        return stations
            .OrderBy(station => DistanceSquared(
                originLatitude,
                originLongitude,
                station.Latitude,
                station.Longitude))
            .ToArray();
    }

    private static void AddStation(List<TideStation> stations, JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
            return;

        string id = Text(item, string.Empty, "id");
        if (string.IsNullOrWhiteSpace(id))
            return;

        if (!TryReadNumber(item, "lat", out double latitude)
            || !TryReadNumber(item, "lon", out double longitude)
            || !IsValidCoordinate(latitude, longitude))
        {
            return;
        }

        string name = Text(item, string.Empty, "name");
        stations.Add(new TideStation(
            id.Trim(),
            string.IsNullOrWhiteSpace(name) ? id.Trim() : name.Trim(),
            latitude,
            longitude));
    }

    private static double DistanceSquared(
        double latitude1,
        double longitude1,
        double latitude2,
        double longitude2)
    {
        double latitudeScale = Math.Cos((latitude1 + latitude2) * 0.5 * Math.PI / 180);
        double latitudeDelta = latitude2 - latitude1;
        double longitudeDelta = (longitude2 - longitude1) * latitudeScale;
        return latitudeDelta * latitudeDelta + longitudeDelta * longitudeDelta;
    }

    private static async Task<TideForecast?> RefreshTideCoreAsync(
        string cacheKey,
        WeatherLocation location,
        WeatherProviderOptions options,
        CancellationToken cancellationToken)
    {
        (string host, string token) = ResolveConfiguration(options);
        TideForecast? existing = GetCachedTide(cacheKey);
        TideStation station = await ResolveStationAsync(host, token, location, cancellationToken);
        TideDayData[] dayResults = await FetchTideDaysAsync(
            host,
            station.Id,
            token,
            cancellationToken);
        TideDayData merged = MergeTideDays(dayResults);
        if (merged.Extremes.Count == 0 && merged.Hourly.Count == 0)
            return null;

        TideDayData history = ExtractRecentHistory(existing, DateTime.Today);
        TideDayData combined = MergeTideDays(new[] { merged, history });
        TideForecast forecast = new(
            station.Id,
            station.Name,
            station.Latitude,
            station.Longitude,
            DateTime.UtcNow,
            combined.Extremes,
            combined.Hourly);
        SaveCachedTide(cacheKey, forecast);
        return forecast;
    }

    private static (string Host, string Token) ResolveConfiguration(WeatherProviderOptions options)
    {
        if (!QWeatherWeatherProvider.TryNormalizeApiHost(options.ApiHost, out string host)
            || string.IsNullOrWhiteSpace(options.DeveloperId)
            || string.IsNullOrWhiteSpace(options.ProjectId)
            || string.IsNullOrWhiteSpace(options.KeyId)
            || string.IsNullOrWhiteSpace(options.PrivateKey))
        {
            throw new InvalidOperationException(
                "潮汐数据需要和风天气配置。请在“设置 → 天气”中填写和风天气 API Host 与 JWT 凭据。");
        }

        string token = QWeatherTokenCache.GetToken(options);
        return (host, token);
    }

    private static async Task<TideStation> ResolveStationAsync(
        string host,
        string token,
        WeatherLocation location,
        CancellationToken cancellationToken)
    {
        double latitude;
        double longitude;
        if (location.IsAutomatic)
        {
            IpLocation? ipLocation = await IpGeolocationService.LocateAsync(cancellationToken);
            if (ipLocation is not IpLocation valid)
                throw new InvalidOperationException("自动定位失败，无法查找潮汐站。");

            latitude = valid.Latitude;
            longitude = valid.Longitude;
        }
        else if (location.HasCoordinates)
        {
            latitude = location.Latitude!.Value;
            longitude = location.Longitude!.Value;
        }
        else
        {
            string cityName = location.Name.Trim();
            string lookupUrl =
                $"https://{host}/geo/v2/city/lookup" +
                $"?location={Uri.EscapeDataString(cityName)}&number=1&lang=zh";
            JsonDocument cityDocument;
            try
            {
                cityDocument = await WeatherHttpClient.GetJsonAsync(
                    lookupUrl,
                    cancellationToken,
                    request => AddBearer(request, token));
            }
            catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.BadRequest
                or HttpStatusCode.NotFound)
            {
                throw new InvalidOperationException($"未找到天气位置“{cityName}”，无法查找潮汐站。", ex);
            }

            using (cityDocument)
            {
                (latitude, longitude, string _) = ParseCityLocation(cityDocument.RootElement);
            }
            if (!IsValidCoordinate(latitude, longitude))
                throw new InvalidOperationException($"未找到天气位置“{cityName}”，无法查找潮汐站。");
        }

        string radius = FormatPoiCoordinate(StationSearchRadiusKm);
        string poiUrl =
            $"https://{host}/geo/v2/poi/range" +
            $"?location={FormatPoiCoordinate(longitude)},{FormatPoiCoordinate(latitude)}" +
            $"&type=TSTA&radius={radius}&number=20&lang=zh";
        IReadOnlyList<TideStation> stations;
        try
        {
            using JsonDocument poiDocument = await WeatherHttpClient.GetJsonAsync(
                poiUrl,
                cancellationToken,
                request => AddBearer(request, token));
            stations = ParseTideStations(poiDocument.RootElement, latitude, longitude);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.BadRequest
            or HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException("当前位置附近没有可用的和风天气潮汐站。", ex);
        }

        if (stations.Count == 0)
            throw new InvalidOperationException("当前位置附近没有可用的和风天气潮汐站。");

        return stations[0];
    }

    private static async Task<TideDayData[]> FetchTideDaysAsync(
        string host,
        string stationId,
        string token,
        CancellationToken cancellationToken)
    {
        DateTime today = DateTime.Today;
        using SemaphoreSlim gate = new(MaxConcurrentRequests);
        Task<TideDayData>[] tasks = new Task<TideDayData>[ForecastDayCount];
        for (int index = 0; index < ForecastDayCount; index++)
        {
            DateTime date = today.AddDays(index);
            tasks[index] = FetchTideDayAsync(host, stationId, token, date, gate, cancellationToken);
        }

        return await Task.WhenAll(tasks);
    }

    private static async Task<TideDayData> FetchTideDayAsync(
        string host,
        string stationId,
        string token,
        DateTime date,
        SemaphoreSlim gate,
        CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            using JsonDocument document = await WeatherHttpClient.GetJsonAsync(
                BuildTideRequestUrl(host, stationId, date),
                cancellationToken,
                request => AddBearer(request, token));
            return ParseTideDay(document.RootElement);
        }
        finally
        {
            gate.Release();
        }
    }

    private static void AddBearer(HttpRequestMessage request, string token)
        => request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");

    private static TideForecast? GetCachedTide(string cacheKey)
    {
        EnsureCacheLoaded();
        lock (CacheSync)
            return Cache.TryGetValue(cacheKey, out TideForecast? forecast) ? forecast : null;
    }

    private static void SaveCachedTide(string cacheKey, TideForecast forecast)
    {
        EnsureCacheLoaded();
        lock (CacheSync)
        {
            Cache[cacheKey] = forecast;
            try
            {
                string? directory = Path.GetDirectoryName(CachePath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                string json = JsonSerializer.Serialize(Cache, new JsonSerializerOptions { WriteIndented = true });
                string tempPath = CachePath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, CachePath, overwrite: true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"CornerCalendar: Failed to save tide cache: {ex.Message}");
            }
        }
    }

    private static void EnsureCacheLoaded()
    {
        lock (CacheSync)
        {
            if (_cacheLoaded)
                return;

            _cacheLoaded = true;
            try
            {
                if (!File.Exists(CachePath))
                    return;

                string json = File.ReadAllText(CachePath);
                Dictionary<string, TideForecast>? saved =
                    JsonSerializer.Deserialize<Dictionary<string, TideForecast>>(json);
                if (saved == null)
                    return;

                foreach ((string key, TideForecast value) in saved)
                {
                    if (value != null)
                        Cache[key] = value;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"CornerCalendar: Failed to load tide cache: {ex.Message}");
            }
        }
    }

    private static bool TryReadError(JsonElement root, out string code, out string message)
    {
        code = string.Empty;
        message = string.Empty;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("code", out JsonElement codeElement))
        {
            return false;
        }

        code = codeElement.ValueKind switch
        {
            JsonValueKind.String => codeElement.GetString() ?? string.Empty,
            JsonValueKind.Number => codeElement.GetRawText(),
            _ => string.Empty
        };
        if (code.Length == 0 || string.Equals(code, "200", StringComparison.Ordinal))
            return false;

        if (root.TryGetProperty("message", out JsonElement messageElement)
            && messageElement.ValueKind == JsonValueKind.String)
        {
            message = messageElement.GetString() ?? string.Empty;
        }

        return true;
    }

    private static string FormatError(string action, string code, string message)
        => string.IsNullOrWhiteSpace(message)
            ? $"{action}失败（code {code}）"
            : $"{action}失败（code {code}）：{message}";

    private static TideExtremeType? ParseExtremeType(string value)
        => value.Trim().ToUpperInvariant() switch
        {
            "H" or "HIGH" => TideExtremeType.High,
            "L" or "LOW" => TideExtremeType.Low,
            _ => null
        };

    private static DateTime? ParseTime(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces,
                out DateTimeOffset offset))
        {
            return offset.DateTime;
        }

        return DateTime.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces,
            out DateTime time)
            ? time
            : null;
    }

    private static string Text(JsonElement root, string fallback, params string[] path)
    {
        JsonElement value = root;
        foreach (string name in path)
        {
            if (value.ValueKind != JsonValueKind.Object
                || !value.TryGetProperty(name, out value))
            {
                return fallback;
            }
        }

        if (value.ValueKind != JsonValueKind.String)
            return fallback;

        string? text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? fallback : text;
    }

    private static bool TryReadNumber(JsonElement root, string name, out double value)
    {
        value = 0;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty(name, out JsonElement element))
        {
            return false;
        }

        if (element.ValueKind == JsonValueKind.Number)
            return element.TryGetDouble(out value) && double.IsFinite(value);

        return element.ValueKind == JsonValueKind.String
            && double.TryParse(
                element.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out value)
            && double.IsFinite(value);
    }

    private static bool IsValidCoordinate(double latitude, double longitude)
        => double.IsFinite(latitude)
            && double.IsFinite(longitude)
            && latitude is >= -90 and <= 90
            && longitude is >= -180 and <= 180;
}

internal sealed record TideDayData(
    IReadOnlyList<TideExtreme> Extremes,
    IReadOnlyList<TideHourlyPoint> Hourly);

internal sealed record TideStation(string Id, string Name, double Latitude, double Longitude);
