using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CornerCalendar.Core.Models;

/// <summary>
/// 天气位置：保存搜索选中的具体位置及其坐标；名称为空且无坐标时表示公网 IP 自动定位。
/// </summary>
[JsonConverter(typeof(WeatherLocationJsonConverter))]
public sealed record WeatherLocation
{
    public string Name { get; set; } = string.Empty;

    public string Region { get; set; } = string.Empty;

    public double? Latitude { get; set; }

    public double? Longitude { get; set; }

    public bool HasCoordinates => Latitude.HasValue && Longitude.HasValue;

    public bool IsAutomatic => string.IsNullOrWhiteSpace(Name) && !HasCoordinates;
}

/// <summary>
/// 地理编码搜索返回的候选位置。
/// </summary>
public sealed record WeatherLocationCandidate(
    string Name,
    string Region,
    double Latitude,
    double Longitude);

/// <summary>
/// 兼容旧版字符串位置列表（如 "北京"、""）与新版对象格式的序列化。
/// </summary>
public sealed class WeatherLocationJsonConverter : JsonConverter<WeatherLocation>
{
    public override WeatherLocation? Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return new WeatherLocation();
        if (reader.TokenType == JsonTokenType.String)
            return new WeatherLocation { Name = reader.GetString() ?? string.Empty };
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("天气位置必须是字符串或对象。");

        WeatherLocation location = new();
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
                return location;

            if (reader.TokenType != JsonTokenType.PropertyName)
                throw new JsonException("天气位置对象格式无效。");

            string? propertyName = reader.GetString();
            reader.Read();
            switch (propertyName)
            {
                case nameof(WeatherLocation.Name):
                    location.Name = reader.TokenType == JsonTokenType.String
                        ? reader.GetString() ?? string.Empty
                        : string.Empty;
                    break;
                case nameof(WeatherLocation.Region):
                    location.Region = reader.TokenType == JsonTokenType.String
                        ? reader.GetString() ?? string.Empty
                        : string.Empty;
                    break;
                case nameof(WeatherLocation.Latitude):
                    location.Latitude = ReadNullableDouble(ref reader);
                    break;
                case nameof(WeatherLocation.Longitude):
                    location.Longitude = ReadNullableDouble(ref reader);
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }

        throw new JsonException("天气位置对象未正常结束。");
    }

    public override void Write(
        Utf8JsonWriter writer,
        WeatherLocation value,
        JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString(nameof(WeatherLocation.Name), value.Name ?? string.Empty);
        writer.WriteString(nameof(WeatherLocation.Region), value.Region ?? string.Empty);
        WriteNullableDouble(writer, nameof(WeatherLocation.Latitude), value.Latitude);
        WriteNullableDouble(writer, nameof(WeatherLocation.Longitude), value.Longitude);
        writer.WriteEndObject();
    }

    private static double? ReadNullableDouble(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out double number))
            return number;
        if (reader.TokenType == JsonTokenType.String
            && double.TryParse(
                reader.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double parsed))
        {
            return parsed;
        }
        return null;
    }

    private static void WriteNullableDouble(Utf8JsonWriter writer, string name, double? value)
    {
        if (value.HasValue)
            writer.WriteNumber(name, value.Value);
        else
            writer.WriteNull(name);
    }
}
