using CornerCalendar.Core.Models;
using System.IO;
using System.Text.Json;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 本地逐日历史缓存：和风每日预报不提供过去天气，
/// 按天气缓存键保存每日数据，无历史时由 Open-Meteo 过去 7 天作种子，
/// 之后由当前数据源的新数据覆盖同日期，并滚动保留过去 7 天。
/// </summary>
internal static class WeatherDailyHistoryService
{
    private const int StoredPastDays = 7;
    private const int StoredFutureDays = 7;
    private const int CurvePastDays = 7;
    private const int CurveFutureDays = 7;

    private static readonly object Sync = new();
    private static readonly Dictionary<string, List<WeatherForecastDay>> History =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly string HistoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CornerCalendar",
        "weather-daily-history.json");

    private static bool _loaded;

    public static WeatherInfo Apply(string cacheKey, WeatherInfo weather)
    {
        DateTime referenceDate = ResolveReferenceDate(weather);
        lock (Sync)
        {
            EnsureLoaded();
            History.TryGetValue(cacheKey, out List<WeatherForecastDay>? previous);
            Dictionary<DateTime, WeatherForecastDay> merged = MergeDays(previous, weather.Forecast);
            History[cacheKey] = FilterRange(merged.Values, referenceDate, StoredPastDays, StoredFutureDays);
            SaveLocked();
            return BuildWeather(weather, merged.Values, referenceDate);
        }
    }

    public static bool HasPastCoverage(string cacheKey, WeatherInfo weather)
    {
        DateTime referenceDate = ResolveReferenceDate(weather);
        lock (Sync)
        {
            EnsureLoaded();
            if (!History.TryGetValue(cacheKey, out List<WeatherForecastDay>? days))
                return false;

            DateTime start = referenceDate.AddDays(-CurvePastDays);
            int count = days.Count(day => day.Date.Date >= start && day.Date.Date < referenceDate);
            return count >= CurvePastDays;
        }
    }

    public static void AddSeed(string cacheKey, IReadOnlyList<WeatherForecastDay> seed)
    {
        if (seed.Count == 0)
            return;

        lock (Sync)
        {
            EnsureLoaded();
            History.TryGetValue(cacheKey, out List<WeatherForecastDay>? existing);
            History[cacheKey] = MergeSeed(existing, seed);
            SaveLocked();
        }
    }

    internal static List<WeatherForecastDay> MergeSeed(
        IReadOnlyList<WeatherForecastDay>? existing,
        IReadOnlyList<WeatherForecastDay> seed)
    {
        Dictionary<DateTime, WeatherForecastDay> merged = new();
        foreach (WeatherForecastDay day in seed)
            merged[day.Date.Date] = day with { IsSeed = true };

        if (existing != null)
        {
            foreach (WeatherForecastDay day in existing)
                merged[day.Date.Date] = day;
        }

        return merged.Values.OrderBy(day => day.Date).ToList();
    }

    internal static List<WeatherForecastDay> MarkLegacySeedDays(
        IReadOnlyList<WeatherForecastDay> days,
        DateTime today)
    {
        return days
            .Select(day => day.Date.Date < today ? day with { IsSeed = true } : day)
            .OrderBy(day => day.Date)
            .ToList();
    }

    internal static WeatherInfo MergeForForecast(
        WeatherInfo weather,
        IReadOnlyList<WeatherForecastDay>? previous)
    {
        DateTime referenceDate = ResolveReferenceDate(weather);
        Dictionary<DateTime, WeatherForecastDay> merged = MergeDays(previous, weather.Forecast);
        return BuildWeather(weather, merged.Values, referenceDate);
    }

    private static WeatherInfo BuildWeather(
        WeatherInfo weather,
        IEnumerable<WeatherForecastDay> merged,
        DateTime referenceDate)
    {
        return weather with
        {
            Forecast = FilterRange(merged, referenceDate, CurvePastDays, CurveFutureDays)
        };
    }

    private static DateTime ResolveReferenceDate(WeatherInfo weather)
    {
        return weather.HourlyReferenceTime?.Date ?? DateTime.Today;
    }

    private static Dictionary<DateTime, WeatherForecastDay> MergeDays(
        IReadOnlyList<WeatherForecastDay>? previous,
        IReadOnlyList<WeatherForecastDay>? current)
    {
        Dictionary<DateTime, WeatherForecastDay> merged = new();
        if (previous != null)
        {
            foreach (WeatherForecastDay day in previous)
                merged[day.Date.Date] = day;
        }

        if (current != null)
        {
            foreach (WeatherForecastDay day in current)
                merged[day.Date.Date] = day;
        }

        return merged;
    }

    private static List<WeatherForecastDay> FilterRange(
        IEnumerable<WeatherForecastDay> days,
        DateTime referenceDate,
        int pastDays,
        int futureDays)
    {
        DateTime start = referenceDate.AddDays(-pastDays);
        DateTime end = referenceDate.AddDays(futureDays);
        return days
            .Where(day => day.Date.Date >= start && day.Date.Date <= end)
            .OrderBy(day => day.Date)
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
            Dictionary<string, List<WeatherForecastDay>>? saved =
                JsonSerializer.Deserialize<Dictionary<string, List<WeatherForecastDay>>>(json);
            if (saved == null)
                return;

            DateTime today = DateTime.Today;
            bool migrated = false;
            foreach ((string key, List<WeatherForecastDay> days) in saved)
            {
                if (days.Count == 0)
                    continue;
                if (!hasSeedMarkers && key.StartsWith("qweather://", StringComparison.OrdinalIgnoreCase))
                {
                    History[key] = MarkLegacySeedDays(days, today);
                    migrated = true;
                }
                else
                {
                    History[key] = days;
                }
            }
            if (migrated)
                SaveLocked();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"CornerCalendar: Failed to load daily history: {ex.Message}");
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
            System.Diagnostics.Debug.WriteLine($"CornerCalendar: Failed to save daily history: {ex.Message}");
        }
    }
}
