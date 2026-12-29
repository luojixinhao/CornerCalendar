namespace CornerCalendar.Core.Models;

public enum TideExtremeType
{
    High,
    Low
}

public sealed record TideExtreme(DateTime Time, double Height, TideExtremeType Type);

public sealed record TideHourlyPoint(DateTime Time, double Height);

public sealed record TideForecast(
    string StationId,
    string StationName,
    double Latitude,
    double Longitude,
    DateTime UpdatedAtUtc,
    IReadOnlyList<TideExtreme> Extremes,
    IReadOnlyList<TideHourlyPoint> Hourly);

public sealed record TideDaySummary(
    DateTime Date,
    IReadOnlyList<TideExtreme> Extremes,
    TideExtreme? High,
    TideExtreme? Low);
