using CornerCalendar.Core.Models;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace CornerCalendar.Core.Services;

/// <summary>
/// 天气位置搜索：把用户输入的关键词转换为带行政区信息的候选位置列表。
/// Open-Meteo 使用其地理编码接口，和风天气使用 GeoAPI 城市搜索。
/// </summary>
public static class WeatherLocationSearchService
{
    public static async Task<IReadOnlyList<WeatherLocationCandidate>> SearchAsync(
        string query,
        WeatherProviderOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        string keyword = (query ?? string.Empty).Trim();
        if (keyword.Length == 0)
            return Array.Empty<WeatherLocationCandidate>();

        return options.Kind == WeatherProviderKind.QWeather
            ? await SearchQWeatherWithFallbackAsync(keyword, options, cancellationToken)
            : await SearchOpenMeteoAsync(keyword, cancellationToken);
    }

    private static async Task<IReadOnlyList<WeatherLocationCandidate>> SearchQWeatherWithFallbackAsync(
        string query,
        WeatherProviderOptions options,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<WeatherLocationCandidate> qweather =
            await SearchQWeatherAsync(query, options, cancellationToken);
        List<WeatherLocationCandidate> merged = new();
        AddUniqueCandidates(merged, qweather);

        try
        {
            IReadOnlyList<WeatherLocationCandidate> openMeteo =
                await SearchOpenMeteoAsync(query, cancellationToken);
            AddUniqueCandidates(merged, openMeteo);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 补充来源不可用时仍保留和风天气的搜索结果。
        }

        return merged;
    }

    internal static void AddUniqueCandidates(
        List<WeatherLocationCandidate> merged,
        IEnumerable<WeatherLocationCandidate> candidates)
    {
        const double tolerance = 0.02;
        foreach (WeatherLocationCandidate candidate in candidates)
        {
            bool exists = merged.Any(existing =>
                Math.Abs(existing.Latitude - candidate.Latitude) <= tolerance
                && Math.Abs(existing.Longitude - candidate.Longitude) <= tolerance);
            if (!exists)
                merged.Add(candidate);
        }
    }

    internal static string BuildRegion(string name, params string?[] parts)
    {
        string trimmedName = (name ?? string.Empty).Trim();
        List<string> segments = new();
        foreach (string? part in parts)
        {
            string trimmed = (part ?? string.Empty).Trim();
            if (trimmed.Length == 0)
                continue;

            if (string.Equals(trimmed, trimmedName, StringComparison.OrdinalIgnoreCase))
                continue;

            int existingIndex = segments.FindIndex(existing =>
                string.Equals(existing, trimmed, StringComparison.OrdinalIgnoreCase)
                || existing.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
                || trimmed.Contains(existing, StringComparison.OrdinalIgnoreCase));
            if (existingIndex >= 0)
            {
                if (trimmed.Length > segments[existingIndex].Length)
                    segments[existingIndex] = trimmed;
                continue;
            }

            segments.Add(trimmed);
        }

        return string.Join(" · ", segments);
    }

    internal static IReadOnlyList<WeatherLocationCandidate> ParseOpenMeteoResults(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("results", out JsonElement results)
            || results.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<WeatherLocationCandidate>();
        }

        List<WeatherLocationCandidate> candidates = new();
        foreach (JsonElement item in results.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            string name = ReadString(item, "name");
            double latitude = ReadDouble(item, "latitude");
            double longitude = ReadDouble(item, "longitude");
            if (string.IsNullOrWhiteSpace(name) || !IsValidCoordinate(latitude, longitude))
                continue;

            string region = BuildRegion(
                name,
                ReadString(item, "country"),
                ReadString(item, "admin1"),
                ReadString(item, "admin2"),
                ReadString(item, "admin3"));
            candidates.Add(new WeatherLocationCandidate(name.Trim(), region, latitude, longitude));
        }

        return candidates;
    }

    internal static IReadOnlyList<WeatherLocationCandidate> ParseQWeatherLocations(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return Array.Empty<WeatherLocationCandidate>();

        string code = ReadString(root, "code");
        if (code.Length > 0)
        {
            if (code is "404" or "204")
                return Array.Empty<WeatherLocationCandidate>();

            if (!string.Equals(code, "200", StringComparison.Ordinal))
            {
                string message = ReadString(root, "message");
                throw new HttpRequestException(string.IsNullOrWhiteSpace(message)
                    ? $"和风天气位置搜索失败（code {code}）"
                    : $"和风天气位置搜索失败（code {code}）：{message}");
            }
        }

        if (!root.TryGetProperty("location", out JsonElement locations))
            return Array.Empty<WeatherLocationCandidate>();

        List<WeatherLocationCandidate> candidates = new();
        if (locations.ValueKind == JsonValueKind.Object)
        {
            AddQWeatherCandidate(candidates, locations);
            return candidates;
        }

        if (locations.ValueKind != JsonValueKind.Array)
            return candidates;

        foreach (JsonElement item in locations.EnumerateArray())
            AddQWeatherCandidate(candidates, item);
        return candidates;
    }

    private static async Task<IReadOnlyList<WeatherLocationCandidate>> SearchOpenMeteoAsync(
        string query,
        CancellationToken cancellationToken)
    {
        string url =
            "https://geocoding-api.open-meteo.com/v1/search" +
            $"?name={Uri.EscapeDataString(query)}&count=10&language=zh&format=json";
        using JsonDocument document = await WeatherHttpClient.GetJsonAsync(url, cancellationToken);
        return ParseOpenMeteoResults(document.RootElement);
    }

    private static async Task<IReadOnlyList<WeatherLocationCandidate>> SearchQWeatherAsync(
        string query,
        WeatherProviderOptions options,
        CancellationToken cancellationToken)
    {
        if (!QWeatherWeatherProvider.TryNormalizeApiHost(options.ApiHost, out string host))
            throw new InvalidOperationException("和风天气 API Host 无效。");

        if (string.IsNullOrWhiteSpace(options.DeveloperId)
            || string.IsNullOrWhiteSpace(options.ProjectId)
            || string.IsNullOrWhiteSpace(options.KeyId)
            || string.IsNullOrWhiteSpace(options.PrivateKey))
        {
            throw new InvalidOperationException("和风天气 JWT 凭据不完整。");
        }

        string token = QWeatherTokenCache.GetToken(options);
        string url =
            $"https://{host}/geo/v2/city/lookup?location={Uri.EscapeDataString(query)}&number=10&lang=zh";
        try
        {
            using JsonDocument document = await WeatherHttpClient.GetJsonAsync(
                url,
                cancellationToken,
                request => request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}"));
            return ParseQWeatherLocations(document.RootElement);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
        {
            // 和风 GeoAPI 对不存在的查询返回 400 No Such Location，由 Open-Meteo 补充结果。
            return Array.Empty<WeatherLocationCandidate>();
        }
    }

    private static void AddQWeatherCandidate(
        List<WeatherLocationCandidate> candidates,
        JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
            return;

        string name = ReadString(item, "name");
        double latitude = ReadDouble(item, "lat");
        double longitude = ReadDouble(item, "lon");
        if (string.IsNullOrWhiteSpace(name) || !IsValidCoordinate(latitude, longitude))
            return;

        string region = BuildRegion(
            name,
            ReadString(item, "country"),
            ReadString(item, "adm1"),
            ReadString(item, "adm2"));
        candidates.Add(new WeatherLocationCandidate(name.Trim(), region, latitude, longitude));
    }

    private static string ReadString(JsonElement item, string propertyName)
    {
        if (!item.TryGetProperty(propertyName, out JsonElement value))
            return string.Empty;
        if (value.ValueKind == JsonValueKind.String)
            return value.GetString() ?? string.Empty;
        if (value.ValueKind == JsonValueKind.Number)
            return value.GetRawText();
        return string.Empty;
    }

    private static double ReadDouble(JsonElement item, string propertyName)
    {
        if (!item.TryGetProperty(propertyName, out JsonElement value))
            return double.NaN;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number))
            return number;
        if (value.ValueKind == JsonValueKind.String
            && double.TryParse(
                value.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double parsed))
        {
            return parsed;
        }
        return double.NaN;
    }

    private static bool IsValidCoordinate(double latitude, double longitude)
        => double.IsFinite(latitude)
            && double.IsFinite(longitude)
            && latitude is >= -90 and <= 90
            && longitude is >= -180 and <= 180;
}
