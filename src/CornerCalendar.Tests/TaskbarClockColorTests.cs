using CornerCalendar.Core.Helpers;
using CornerCalendar.Core.Services;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xunit;

namespace CornerCalendar.Tests;

public sealed class TaskbarClockColorTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Theory]
    [InlineData("#FF0000", 0x000000FF)]
    [InlineData("#00FF00", 0x0000FF00)]
    [InlineData("#0000FF", 0x00FF0000)]
    [InlineData("#FFFFFF", 0x00FFFFFF)]
    [InlineData("#1E88E5", 0x00E5881E)]
    [InlineData("1e88e5", 0x00E5881E)]
    public void ToColorRef_ConvertsHexToColorRef(string hex, int expected)
    {
        Assert.Equal(expected, TaskbarClockColorHelper.ToColorRef(hex));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("#12345")]
    [InlineData("#GGGGGG")]
    [InlineData("#1234567")]
    public void ToColorRef_ReturnsAutoForInvalidValues(string? value)
    {
        Assert.Equal(TaskbarClockColorHelper.AutoColorRef, TaskbarClockColorHelper.ToColorRef(value));
    }

    [Theory]
    [InlineData("#FFFFFF")]
    [InlineData("#1E88E5")]
    public void ToHexColor_RoundTripsColorRef(string hex)
    {
        Assert.Equal(hex, TaskbarClockColorHelper.ToHexColor(TaskbarClockColorHelper.ToColorRef(hex)));
    }

    [Fact]
    public void ToHexColor_ReturnsEmptyForAuto()
    {
        Assert.Equal(string.Empty, TaskbarClockColorHelper.ToHexColor(TaskbarClockColorHelper.AutoColorRef));
    }

    [Fact]
    public void ClockStyleAndLargePanelSettings_HaveExpectedDefaultsAndRoundTrip()
    {
        AppSettings defaults = AppSettings.CreateDefaults();
        Assert.Equal(string.Empty, defaults.TaskbarClockTextColor);
        Assert.Equal(12, defaults.TaskbarClockFontSize);
        Assert.False(defaults.PopupLargePanel);

        AppSettings settings = new()
        {
            TaskbarClockTextColor = "#1E88E5",
            TaskbarClockFontSize = 16,
            PopupLargePanel = true
        };
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        AppSettings restored = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions)!;

        Assert.Equal("#1E88E5", restored.TaskbarClockTextColor);
        Assert.Equal(16, restored.TaskbarClockFontSize);
        Assert.True(restored.PopupLargePanel);
    }
}
