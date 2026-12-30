using CornerCalendar.Core.Models;
using System.Globalization;
using System.Text.Json;

namespace CornerCalendar.Core.Services;

/// <summary>
/// Open-Meteo 数据源：IP 定位或地理编码后读取当前天气和八天预报。
/// </summary>
internal sealed class OpenMeteoWeatherProvider : IWeatherProvider
{
    private readonly string _baseUrl;

    public OpenMeteoWeatherProvider(string? apiUrl)
    {
        _baseUrl = NormalizeWeatherApiUrl(apiUrl);
    }

    public WeatherProviderKind Kind => WeatherProviderKind.OpenMeteo;

    public string CacheIdentity => _baseUrl;

    public async Task<WeatherInfo?> GetWeatherAsync(
        WeatherLocation location,
        CancellationToken cancellationToken)
    {
        double latitude;
        double longitude;
        string city;

        if (location.IsAutomatic)
        {
            IpLocation? ipLocation = await IpGeolocationService.LocateAsync(cancellationToken);
            if (ipLocation is not IpLocation valid)
                return null;

            (latitude, longitude, city) = (valid.Latitude, valid.Longitude, valid.City);
            city = string.IsNullOrWhiteSpace(city) ? "当前位置" : city;
        }
        else if (location.HasCoordinates)
        {
            latitude = location.Latitude!.Value;
            longitude = location.Longitude!.Value;
            city = location.Name.Trim();
        }
        else
        {
            city = location.Name.Trim();
            (latitude, longitude) = await GeocodeAsync(city, cancellationToken);
            if (double.IsNaN(latitude) || double.IsNaN(longitude))
                return null;
        }

        string separator = _baseUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        string url =
            $"{_baseUrl}{separator}latitude={latitude.ToString(CultureInfo.InvariantCulture)}" +
            $"&longitude={longitude.ToString(CultureInfo.InvariantCulture)}" +
            "&current=temperature_2m,weather_code,apparent_temperature,relative_humidity_2m,wind_speed_10m,precipitation,cloud_cover,uv_index,dew_point_2m,visibility" +
            "&daily=weather_code,temperature_2m_max,temperature_2m_min,apparent_temperature_max,apparent_temperature_min," +
            "relative_humidity_2m_max,relative_humidity_2m_min,cloud_cover_max,visibility_mean," +
            "precipitation_probability_max,wind_speed_10m_max,precipitation_sum,uv_index_max,sunrise,sunset" +
            "&hourly=temperature_2m,apparent_temperature" +
            "&past_days=7&forecast_days=8&past_hours=24&forecast_hours=25&timezone=auto";

        using JsonDocument document = await WeatherHttpClient.GetJsonAsync(url, cancellationToken);
        JsonElement current = document.RootElement.GetProperty("current");
        double temperature = current.GetProperty("temperature_2m").GetDouble();
        int weatherCode = current.GetProperty("weather_code").GetInt32();
        double feelsLikeTemperature = current.GetProperty("apparent_temperature").GetDouble();
        double relativeHumidity = current.GetProperty("relative_humidity_2m").GetDouble();
        double windSpeed = current.GetProperty("wind_speed_10m").GetDouble();
        double precipitation = current.GetProperty("precipitation").GetDouble();
        double cloudCover = current.GetProperty("cloud_cover").GetDouble();
        double uvIndex = current.GetProperty("uv_index").GetDouble();
        double dewPoint = current.GetProperty("dew_point_2m").GetDouble();
        double visibility = current.GetProperty("visibility").GetDouble();
        (string description, WeatherIconKind iconKind) = MapWeatherCode(weatherCode);
        List<WeatherForecastDay> forecast = ParseForecast(document.RootElement);
        List<WeatherHourlyPoint> hourly = ParseHourly(document.RootElement);
        DateTime? hourlyReferenceTime = ResolveHourlyReferenceTime(document.RootElement, hourly);
        if (hourlyReferenceTime.HasValue)
            hourly = MarkPastHoursObserved(hourly, hourlyReferenceTime.Value);

        return new WeatherInfo(
            city,
            temperature,
            description,
            iconKind,
            feelsLikeTemperature,
            relativeHumidity,
            windSpeed,
            precipitation,
            cloudCover,
            uvIndex,
            dewPoint,
            visibility,
            forecast,
            Hourly: hourly,
            HourlyReferenceTime: hourlyReferenceTime);
    }

    internal static string NormalizeWeatherApiUrl(string? weatherApiUrl)
    {
        if (!Uri.TryCreate(weatherApiUrl, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return WeatherService.DefaultWeatherApiUrl;
        }

        return weatherApiUrl!.TrimEnd('&', '?');
    }

    private static List<WeatherForecastDay> ParseForecast(JsonElement root)
    {
        JsonElement daily = root.GetProperty("daily");
        JsonElement dates = daily.GetProperty("time");
        JsonElement codes = daily.GetProperty("weather_code");
        JsonElement maxTemperatures = daily.GetProperty("temperature_2m_max");
        JsonElement minTemperatures = daily.GetProperty("temperature_2m_min");
        JsonElement feelsLikeMaxTemperatures = daily.GetProperty("apparent_temperature_max");
        JsonElement feelsLikeMinTemperatures = daily.GetProperty("apparent_temperature_min");
        JsonElement humidityMax = daily.GetProperty("relative_humidity_2m_max");
        JsonElement humidityMin = daily.GetProperty("relative_humidity_2m_min");
        JsonElement cloudCovers = daily.GetProperty("cloud_cover_max");
        JsonElement visibilities = daily.GetProperty("visibility_mean");
        JsonElement precipitationProbabilities = daily.GetProperty("precipitation_probability_max");
        JsonElement windSpeeds = daily.GetProperty("wind_speed_10m_max");
        JsonElement precipitationSums = daily.GetProperty("precipitation_sum");
        JsonElement uvIndexes = daily.GetProperty("uv_index_max");
        JsonElement sunrises = daily.GetProperty("sunrise");
        JsonElement sunsets = daily.GetProperty("sunset");
        int count = Math.Min(15, dates.GetArrayLength());
        List<WeatherForecastDay> forecast = new(count);

        for (int index = 0; index < count; index++)
        {
            DateTime date = DateTime.Parse(
                dates[index].GetString()!,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None);
            int code = codes[index].GetInt32();
            (string description, WeatherIconKind iconKind) = MapWeatherCode(code);
            forecast.Add(new WeatherForecastDay(
                date,
                maxTemperatures[index].GetDouble(),
                minTemperatures[index].GetDouble(),
                feelsLikeMaxTemperatures[index].GetDouble(),
                feelsLikeMinTemperatures[index].GetDouble(),
                humidityMax[index].GetDouble(),
                humidityMin[index].GetDouble(),
                cloudCovers[index].GetDouble(),
                visibilities[index].GetDouble(),
                description,
                iconKind,
                precipitationProbabilities[index].GetDouble(),
                windSpeeds[index].GetDouble(),
                precipitationSums[index].GetDouble(),
                uvIndexes[index].GetDouble(),
                FormatTime(sunrises[index].GetString()),
                FormatTime(sunsets[index].GetString())));
        }

        return forecast;
    }

    internal static List<WeatherHourlyPoint> ParseHourly(JsonElement root)
    {
        List<WeatherHourlyPoint> hourly = new(49);
        if (!root.TryGetProperty("hourly", out JsonElement hourlyElement)
            || hourlyElement.ValueKind != JsonValueKind.Object
            || !hourlyElement.TryGetProperty("time", out JsonElement times)
            || !hourlyElement.TryGetProperty("temperature_2m", out JsonElement temperatures)
            || !hourlyElement.TryGetProperty("apparent_temperature", out JsonElement feelsLikeTemperatures))
        {
            return hourly;
        }

        int count = Math.Min(
            times.GetArrayLength(),
            Math.Min(temperatures.GetArrayLength(), feelsLikeTemperatures.GetArrayLength()));
        for (int index = 0; index < count; index++)
        {
            if (!DateTime.TryParse(
                    times[index].GetString(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out DateTime time))
            {
                continue;
            }

            hourly.Add(new WeatherHourlyPoint(
                time,
                temperatures[index].GetDouble(),
                feelsLikeTemperatures[index].GetDouble()));
        }

        return hourly;
    }

    internal static List<WeatherHourlyPoint> MarkPastHoursObserved(
        IReadOnlyList<WeatherHourlyPoint> hourly,
        DateTime referenceTime)
    {
        return hourly
            .Select(point => point.Time <= referenceTime ? point with { IsObserved = true } : point)
            .ToList();
    }

    internal static DateTime? ResolveHourlyReferenceTime(
        JsonElement root,
        IReadOnlyList<WeatherHourlyPoint> hourly)
    {
        if (root.TryGetProperty("current", out JsonElement current)
            && current.ValueKind == JsonValueKind.Object
            && current.TryGetProperty("time", out JsonElement timeElement)
            && timeElement.ValueKind == JsonValueKind.String
            && DateTime.TryParse(
                timeElement.GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateTime currentTime))
        {
            return new DateTime(currentTime.Year, currentTime.Month, currentTime.Day, currentTime.Hour, 0, 0);
        }

        if (hourly.Count == 0)
            return null;

        int centerIndex = hourly.Count == 49 ? 24 : 0;
        return hourly[centerIndex].Time;
    }

    private static string FormatTime(string? value)
    {
        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime time)
            ? time.ToString("HH:mm")
            : "--:--";
    }

    private static async Task<(double latitude, double longitude)> GeocodeAsync(
        string cityName,
        CancellationToken cancellationToken)
    {
        string url =
            "https://geocoding-api.open-meteo.com/v1/search" +
            $"?name={Uri.EscapeDataString(cityName)}&count=1&language=zh&format=json";

        using JsonDocument document = await WeatherHttpClient.GetJsonAsync(url, cancellationToken);
        if (!document.RootElement.TryGetProperty("results", out JsonElement results)
            || results.GetArrayLength() == 0)
        {
            return (double.NaN, double.NaN);
        }

        JsonElement first = results[0];
        return (
            first.GetProperty("latitude").GetDouble(),
            first.GetProperty("longitude").GetDouble());
    }

    internal static (string description, WeatherIconKind kind) MapWeatherCode(int code) => code switch
    {
        0 => ("晴", WeatherIconKind.Clear),
        1 => ("大致晴朗", WeatherIconKind.PartlyCloudy),
        2 => ("多云", WeatherIconKind.PartlyCloudy),
        3 => ("阴", WeatherIconKind.Cloudy),
        45 or 48 => ("雾", WeatherIconKind.Fog),
        51 or 53 or 55 or 56 or 57 => ("毛毛雨", WeatherIconKind.Rain),
        61 or 63 or 65 or 66 or 67 => ("雨", WeatherIconKind.Rain),
        71 or 73 or 75 or 77 or 85 or 86 => ("雪", WeatherIconKind.Snow),
        80 or 81 or 82 => ("阵雨", WeatherIconKind.Rain),
        95 or 96 or 99 => ("雷暴", WeatherIconKind.Thunder),
        _ => ("未知", WeatherIconKind.Unknown)
    };
}