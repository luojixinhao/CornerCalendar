using CornerCalendar.Core.Models;
using System.IO;
using System.Text.Json;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 本地逐小时历史缓存：部分数据源（如和风天气）只提供未来小时预报，
/// 按天气缓存键保存已经获取的小时数据，滚动补齐过去 24 小时的曲线。
/// </summary>
internal static class WeatherHourlyHistoryService
{
    private const int StoredPastHours = 48;
    private const int StoredFutureHours = 24;
    private const int CurvePastHours = 24;
    private const int CurveFutureHours = 24;

    private static readonly object Sync = new();
    private static readonly Dictionary<string, List<WeatherHourlyPoint>> History =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly string HistoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CornerCalendar",
        "weather-hourly-history.json");

    private static bool _loaded;

    public static WeatherInfo Apply(string cacheKey, WeatherInfo weather)
    {
        DateTime? referenceTime = ResolveReferenceTime(weather);
        if (referenceTime == null)
            return weather;

        lock (Sync)
        {
            EnsureLoaded();
            History.TryGetValue(cacheKey, out List<WeatherHourlyPoint>? previous);
            Dictionary<DateTime, WeatherHourlyPoint> merged = MergePoints(previous, weather.Hourly);
            DateTime reference = referenceTime.Value;
            History[cacheKey] = FilterRange(merged.Values, reference, StoredPastHours, StoredFutureHours);
            SaveLocked();
            return BuildWeather(weather, merged.Values, reference);
        }
    }

    public static bool HasPastCoverage(string cacheKey, WeatherInfo weather)
    {
        DateTime? referenceTime = ResolveReferenceTime(weather);
        if (referenceTime == null)
            return false;

        lock (Sync)
        {
            EnsureLoaded();
            if (!History.TryGetValue(cacheKey, out List<WeatherHourlyPoint>? points))
                return false;

            DateTime start = referenceTime.Value.AddHours(-CurvePastHours);
            int count = points.Count(point => point.Time >= start && point.Time < referenceTime.Value);
            return count >= CurvePastHours;
        }
    }

    public static void AddSeed(string cacheKey, IReadOnlyList<WeatherHourlyPoint> seed)
    {
        if (seed.Count == 0)
            return;

        lock (Sync)
        {
            EnsureLoaded();
            History.TryGetValue(cacheKey, out List<WeatherHourlyPoint>? existing);
            History[cacheKey] = MergeSeed(existing, seed);
            SaveLocked();
        }
    }

    internal static List<WeatherHourlyPoint> MergeSeed(
        IReadOnlyList<WeatherHourlyPoint>? existing,
        IReadOnlyList<WeatherHourlyPoint> seed)
    {
        Dictionary<DateTime, WeatherHourlyPoint> merged = new();
        foreach (WeatherHourlyPoint point in seed)
            merged[point.Time] = point with { IsSeed = true };

        if (existing != null)
        {
            foreach (WeatherHourlyPoint point in existing)
                merged[point.Time] = point;
        }

        return merged.Values.OrderBy(point => point.Time).ToList();
    }

    internal static List<WeatherHourlyPoint> MarkLegacySeedPoints(
        IReadOnlyList<WeatherHourlyPoint> points,
        DateTime currentHour)
    {
        return points
            .Select(point => point.Time < currentHour ? point with { IsSeed = true } : point)
            .OrderBy(point => point.Time)
            .ToList();
    }

    internal static List<WeatherHourlyPoint> MarkLegacyObservedPoints(
        IReadOnlyList<WeatherHourlyPoint> points,
        DateTime referenceTime)
    {
        return points
            .Select(point => point.Time < referenceTime && !point.IsSeed
                ? point with { IsObserved = true }
                : point)
            .OrderBy(point => point.Time)
            .ToList();
    }

    internal static WeatherInfo MergeForCurve(WeatherInfo weather, IReadOnlyList<WeatherHourlyPoint>? previous)
    {
        DateTime? referenceTime = ResolveReferenceTime(weather);
        if (referenceTime == null)
            return weather;

        Dictionary<DateTime, WeatherHourlyPoint> merged = MergePoints(previous, weather.Hourly);
        return BuildWeather(weather, merged.Values, referenceTime.Value);
    }

    private static WeatherInfo BuildWeather(
        WeatherInfo weather,
        IEnumerable<WeatherHourlyPoint> merged,
        DateTime referenceTime)
    {
        return weather with
        {
            Hourly = FilterRange(merged, referenceTime, CurvePastHours, CurveFutureHours),
            HourlyReferenceTime = referenceTime
        };
    }

    private static DateTime? ResolveReferenceTime(WeatherInfo weather)
    {
        if (weather.HourlyReferenceTime.HasValue)
        {
            DateTime value = weather.HourlyReferenceTime.Value;
            return new DateTime(value.Year, value.Month, value.Day, value.Hour, 0, 0);
        }

        return weather.Hourly is { Count: > 0 } ? weather.Hourly[0].Time : null;
    }

    private static Dictionary<DateTime, WeatherHourlyPoint> MergePoints(
        IReadOnlyList<WeatherHourlyPoint>? previous,
        IReadOnlyList<WeatherHourlyPoint>? current)
    {
        Dictionary<DateTime, WeatherHourlyPoint> merged = new();
        if (previous != null)
        {
            foreach (WeatherHourlyPoint point in previous)
                merged[point.Time] = point;
        }

        if (current != null)
        {
            foreach (WeatherHourlyPoint point in current)
                merged[point.Time] = point;
        }

        return merged;
    }

    private static List<WeatherHourlyPoint> FilterRange(
        IEnumerable<WeatherHourlyPoint> points,
        DateTime referenceTime,
        int pastHours,
        int futureHours)
    {
        DateTime start = referenceTime.AddHours(-pastHours);
        DateTime end = referenceTime.AddHours(futureHours);
        return points
            .Where(point => point.Time >= start && point.Time <= end)
            .OrderBy(point => point.Time)
            .ToList();
    }

    private static void EnsureLoaded()
    {
        if (_loaded)
            return;

        _loaded = true;
        try
        {
            if (!File.Exists(HistoryPath))
                return;

            string json = File.ReadAllText(HistoryPath);
            bool hasSeedMarkers = json.Contains("\"IsSeed\"", StringComparison.Ordinal);
            bool hasObservedMarkers = json.Contains("\"IsObserved\"", StringComparison.Ordinal);
            Dictionary<string, List<WeatherHourlyPoint>>? saved =
                JsonSerializer.Deserialize<Dictionary<string, List<WeatherHourlyPoint>>>(json);
            if (saved == null)
                return;

            DateTime now = DateTime.Now;
            DateTime currentHour = new(now.Year, now.Month, now.Day, now.Hour, 0, 0);
            bool migrated = false;
            foreach ((string key, List<WeatherHourlyPoint> points) in saved)
            {
                if (points.Count == 0)
                    continue;
                if (!hasSeedMarkers && key.StartsWith("qweather://", StringComparison.OrdinalIgnoreCase))
                {
                    History[key] = MarkLegacySeedPoints(points, currentHour);
                    migrated = true;
                }
                else if (!hasObservedMarkers)
                {
                    History[key] = MarkLegacyObservedPoints(points, currentHour);
                    migrated = true;
                }
                else
                {
                    History[key] = points;
                }
            }
            if (migrated)
                SaveLocked();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"CornerCalendar: Failed to load hourly history: {ex.Message}");
        }
    }

    private static void SaveLocked()
    {
        try
        {
            string? directory = Path.GetDirectoryName(HistoryPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            string json = JsonSerializer.Serialize(History, new JsonSerializerOptions { WriteIndented = true });
            string tempPath = HistoryPath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, HistoryPath, overwrite: true);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"CornerCalendar: Failed to save hourly history: {ex.Message}");
        }
    }
}
