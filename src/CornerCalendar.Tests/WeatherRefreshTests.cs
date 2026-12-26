using CornerCalendar.Core.Services;
using Xunit;

namespace CornerCalendar.Tests;

public sealed class WeatherRefreshTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(120)]
    [InlineData(240)]
    public void 支持的天气刷新频率均采用对应缓存时长(int minutes)
    {
        Assert.True(WeatherService.IsSupportedRefreshMinutes(minutes));
        Assert.Equal(TimeSpan.FromMinutes(minutes), WeatherService.GetCacheLifetime(minutes));
    }

    [Fact]
    public void 不支持的天气刷新频率回退默认缓存时长()
    {
        Assert.False(WeatherService.IsSupportedRefreshMinutes(15));
        Assert.Equal(
            TimeSpan.FromMinutes(WeatherService.DefaultWeatherRefreshMinutes),
            WeatherService.GetCacheLifetime(15));
    }
}
