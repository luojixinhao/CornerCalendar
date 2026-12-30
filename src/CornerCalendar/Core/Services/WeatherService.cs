using CornerCalendar.Core.Models;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 天气服务入口：按设置选择 Open-Meteo 或和风天气数据源，
/// 统一负责本地缓存、后台刷新和请求去重。不在本地内置天气数据；
/// 网络失败时由界面显示失败状态。
/// </summary>
public static class WeatherService
{
    public const string DefaultWeatherApiUrl = "https://api.open-meteo.com/v1/forecast";
    public const int DefaultWeatherRefreshMinutes = 120;

    internal static readonly int[] RefreshMinuteIntervals = { 1, 5, 10, 20, 30, 60, 120, 240 };

    private static readonly object CacheSync = new();
    private static readonly ConcurrentDictionary<string, Task<WeatherInfo?>> RefreshTasks = new();
    private static readonly Dictionary<string, CachedWeather> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly string CachePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CornerCalendar",
        "weather-cache.json");

    private static bool _cacheLoaded;

    public static async Task<WeatherInfo?> GetWeatherAsync(
        WeatherLocation location,
        CancellationToken cancellationToken = default,
        WeatherProviderOptions? providerOptions = null,
        int refreshMinutes = DefaultWeatherRefreshMinutes,
        bool forceRefresh = false)
    {
        WeatherProviderOptions options = providerOptions ?? WeatherProviderOptions.Default;
        IWeatherProvider provider = WeatherProviderFactory.Create(options);
        string cacheKey = BuildCacheKey(provider.CacheIdentity, location);
        TimeSpan cacheLifetime = GetCacheLifetime(refreshMinutes);
        CachedWeather? cached = GetCachedWeather(cacheKey);
        if (!forceRefresh && cached?.Weather != null)
        {
            if (DateTime.UtcNow - cached.UpdatedAtUtc >= cacheLifetime)
            {
                _ = RefreshWeatherAsync(
                    provider,
                    location,
                    cacheKey,
                    refreshMinutes,
                    options.ApiUrl,
                    CancellationToken.None,
                    force: true);
            }

            return cached.Weather with { UpdatedAtUtc = cached.UpdatedAtUtc };
        }

        return await RefreshWeatherAsync(
            provider,
            location,
            cacheKey,
            refreshMinutes,
            options.ApiUrl,
            cancellationToken,
            force: true);
    }

    /// <summary>
    /// 后台刷新多个位置。请求并行执行，避免逐个位置等待网络响应。
    /// </summary>
    public static async Task RefreshAllAsync(
        IEnumerable<WeatherLocation> locations,
        WeatherProviderOptions? providerOptions = null,
        int refreshMinutes = DefaultWeatherRefreshMinutes,
        CancellationToken cancellationToken = default)
    {
        WeatherProviderOptions options = providerOptions ?? WeatherProviderOptions.Default;
        IWeatherProvider provider = WeatherProviderFactory.Create(options);
        Dictionary<string, WeatherLocation> uniqueLocations = new(StringComparer.OrdinalIgnoreCase);
        foreach (WeatherLocation location in locations)
        {
            string cacheKey = BuildCacheKey(provider.CacheIdentity, location);
            if (!uniqueLocations.ContainsKey(cacheKey))
                uniqueLocations[cacheKey] = location;
        }

        Task<WeatherInfo?>[] refreshTasks = uniqueLocations
            .Select(pair => RefreshWeatherAsync(
                provider,
                pair.Value,
                pair.Key,
                refreshMinutes,
                options.ApiUrl,
                cancellationToken,
                force: true))
            .ToArray();

        await Task.WhenAll(refreshTasks);
    }

    private static Task<WeatherInfo?> RefreshWeatherAsync(
        IWeatherProvider provider,
        WeatherLocation location,
        string cacheKey,
        int refreshMinutes,
        string? openMeteoApiUrl,
        CancellationToken cancellationToken,
        bool force)
    {
        return RefreshTasks.GetOrAdd(
            cacheKey,
            _ => RefreshWeatherCoreAsync(
                provider,
                location,
                cacheKey,
                refreshMinutes,
                openMeteoApiUrl,
                cancellationToken,
                force));
    }

    private static async Task<WeatherInfo?> RefreshWeatherCoreAsync(
        IWeatherProvider provider,
        WeatherLocation location,
        string cacheKey,
        int refreshMinutes,
        string? openMeteoApiUrl,
        CancellationToken cancellationToken,
        bool force)
    {
        try
        {
            CachedWeather? cached = GetCachedWeather(cacheKey);
            if (!force
                && cached?.Weather != null
                && DateTime.UtcNow - cached.UpdatedAtUtc < GetCacheLifetime(refreshMinutes))
                return cached.Weather with { UpdatedAtUtc = cached.UpdatedAtUtc };

            WeatherInfo? weather = await provider.GetWeatherAsync(location, cancellationToken);
            if (weather != null)
            {
                weather = ApplyCurrentObservation(weather);
                bool needsHourlySeed = provider.Kind == WeatherProviderKind.QWeather
                    && !WeatherHourlyHistoryService.HasPastCoverage(cacheKey, weather);
                bool needsDailySeed = provider.Kind == WeatherProviderKind.QWeather
                    && !WeatherDailyHistoryService.HasPastCoverage(cacheKey, weather);
                if (needsHourlySeed || needsDailySeed)
                {
                    WeatherInfo? seedWeather = await TryFetchOpenMeteoSeedAsync(
                        location,
                        openMeteoApiUrl,
                        cancellationToken);
                    if (seedWeather != null)
                    {
                        if (needsHourlySeed && seedWeather.Hourly is { Count: > 0 })
                            WeatherHourlyHistoryService.AddSeed(cacheKey, seedWeather.Hourly);
                        if (needsDailySeed && seedWeather.Forecast.Count > 0)
                            WeatherDailyHistoryService.AddSeed(cacheKey, seedWeather.Forecast);
                    }
                }

                weather = WeatherHourlyHistoryService.Apply(cacheKey, weather);
                weather = WeatherDailyHistoryService.Apply(cacheKey, weather);
                weather = weather with { UpdatedAtUtc = DateTime.UtcNow };
                SaveCachedWeather(cacheKey, weather);
            }

            return weather;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"CornerCalendar: Weather refresh failed: {ex.Message}");
            CachedWeather? fallback = GetCachedWeather(cacheKey);
            if (fallback?.Weather == null)
                return null;

            return fallback.Weather with { UpdatedAtUtc = fallback.UpdatedAtUtc };
        }
        finally
        {
            RefreshTasks.TryRemove(cacheKey, out _);
        }
    }

    internal static WeatherInfo ApplyCurrentObservation(WeatherInfo weather)
    {
        if (weather.HourlyReferenceTime is not DateTime referenceTime)
            return weather;

        DateTime currentHour = new(
            referenceTime.Year,
            referenceTime.Month,
            referenceTime.Day,
            referenceTime.Hour,
            0,
            0);
        List<WeatherHourlyPoint> hourly = weather.Hourly?.ToList() ?? new List<WeatherHourlyPoint>();
        hourly.RemoveAll(point => point.Time == currentHour);
        hourly.Add(new WeatherHourlyPoint(
            currentHour,
            weather.Temperature,
            weather.FeelsLikeTemperature,
            IsObserved: true));
        hourly.Sort((left, right) => left.Time.CompareTo(right.Time));

        return weather with
        {
            Hourly = hourly,
            HourlyReferenceTime = currentHour
        };
    }

    private static async Task<WeatherInfo?> TryFetchOpenMeteoSeedAsync(
        WeatherLocation location,
        string? openMeteoApiUrl,
        CancellationToken cancellationToken)
    {
        try
        {
            OpenMeteoWeatherProvider openMeteo = new(openMeteoApiUrl);
            return await openMeteo.GetWeatherAsync(location, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"CornerCalendar: Failed to seed weather history from Open-Meteo: {ex.Message}");
            return null;
        }
    }

    internal static string BuildCacheKey(string providerIdentity, WeatherLocation location)
    {
        string locationKey;
        if (location.IsAutomatic)
        {
            locationKey = string.Empty;
        }
        else if (location.HasCoordinates)
        {
            locationKey =
                $"geo:{location.Latitude!.Value.ToString("F5", CultureInfo.InvariantCulture)}," +
                $"{location.Longitude!.Value.ToString("F5", CultureInfo.InvariantCulture)}|" +
                location.Name.Trim();
        }
        else
        {
            locationKey = location.Name.Trim();
        }

        return $"{providerIdentity}\n{locationKey}";
    }

    internal static bool IsSupportedRefreshMinutes(int refreshMinutes)
        => Array.IndexOf(RefreshMinuteIntervals, refreshMinutes) >= 0;

    internal static TimeSpan GetCacheLifetime(int refreshMinutes)
        => TimeSpan.FromMinutes(IsSupportedRefreshMinutes(refreshMinutes)
            ? refreshMinutes
            : DefaultWeatherRefreshMinutes);

    internal static WeatherInfo MarkLegacySeedWeather(WeatherInfo weather)
    {
        DateTime reference = weather.HourlyReferenceTime ?? DateTime.Now;
        DateTime referenceHour = new(
            reference.Year,
            reference.Month,
            reference.Day,
            reference.Hour,
            0,
            0);
        IReadOnlyList<WeatherHourlyPoint>? hourly = weather.Hourly;
        if (hourly != null)
            hourly = WeatherHourlyHistoryService.MarkLegacySeedPoints(hourly, referenceHour);

        IReadOnlyList<WeatherForecastDay> forecast =
            WeatherDailyHistoryService.MarkLegacySeedDays(weather.Forecast, referenceHour.Date);
        return weather with
        {
            Hourly = hourly,
            Forecast = forecast
        };
    }

    internal static WeatherInfo MarkLegacyObservedWeather(WeatherInfo weather)
    {
        if (weather.HourlyReferenceTime is not DateTime reference
            || weather.Hourly is not { Count: > 0 })
        {
            return weather;
        }

        DateTime referenceHour = new(
            reference.Year,
            reference.Month,
            reference.Day,
            reference.Hour,
            0,
            0);
        IReadOnlyList<WeatherHourlyPoint> hourly =
            WeatherHourlyHistoryService.MarkLegacyObservedPoints(weather.Hourly, referenceHour);
        return weather with { Hourly = hourly };
    }

    private static CachedWeather? GetCachedWeather(string cacheKey)
    {
        EnsureCacheLoaded();
        lock (CacheSync)
            return Cache.TryGetValue(cacheKey, out CachedWeather? cached) ? cached : null;
    }

    private static void SaveCachedWeather(string cacheKey, WeatherInfo weather)
    {
        EnsureCacheLoaded();
        lock (CacheSync)
        {
            DateTime updatedAtUtc = weather.UpdatedAtUtc ?? DateTime.UtcNow;
            Cache[cacheKey] = new CachedWeather
            {
                UpdatedAtUtc = updatedAtUtc,
                Weather = weather with { UpdatedAtUtc = updatedAtUtc }
            };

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
                System.Diagnostics.Debug.WriteLine($"CornerCalendar: Failed to save weather cache: {ex.Message}");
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
                bool hasSeedMarkers = json.Contains("\"IsSeed\"", StringComparison.Ordinal);
                bool hasObservedMarkers = json.Contains("\"IsObserved\"", StringComparison.Ordinal);
                Dictionary<string, CachedWeather>? saved = JsonSerializer.Deserialize<Dictionary<string, CachedWeather>>(json);
                if (saved == null)
                    return;

                foreach ((string key, CachedWeather value) in saved)
                {
                    if (value.Weather == null)
                        continue;
                    if (!hasSeedMarkers
                        && key.StartsWith("qweather://", StringComparison.OrdinalIgnoreCase))
                    {
                        value.Weather = MarkLegacySeedWeather(value.Weather);
                    }
                    else if (!hasObservedMarkers)
                    {
                        value.Weather = MarkLegacyObservedWeather(value.Weather);
                    }
                    Cache[key] = value;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"CornerCalendar: Failed to load weather cache: {ex.Message}");
            }
        }
    }

    private sealed class CachedWeather
    {
        public DateTime UpdatedAtUtc { get; set; }
        public WeatherInfo? Weather { get; set; }
    }
}