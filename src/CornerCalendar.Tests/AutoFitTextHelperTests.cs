using CornerCalendar.Core.Helpers;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using Xunit;

namespace CornerCalendar.Tests;

public class AutoFitTextHelperTests
{
    [Fact]
    public void 文本超过可用宽度时按比例缩小字号()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                TextBlock template = new()
                {
                    FontSize = 10,
                    TextWrapping = TextWrapping.NoWrap
                };

                Assert.Equal(10.0, AutoFitTextHelper.CalculateFontSize(
                    template, "春节", 10.0, 58.0, 4.0));

                const string longText = "国际消除对妇女暴力日";
                double fittedFontSize = AutoFitTextHelper.CalculateFontSize(
                    template, longText, 10.0, 58.0, 4.0);
                Assert.True(fittedFontSize < 10.0);
                Assert.True(fittedFontSize >= 4.0);

                TextBlock probe = new()
                {
                    Text = longText,
                    FontFamily = template.FontFamily,
                    FontSize = fittedFontSize,
                    FontWeight = template.FontWeight,
                    FontStyle = template.FontStyle,
                    FontStretch = template.FontStretch,
                    TextWrapping = TextWrapping.NoWrap
                };
                probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Assert.True(probe.DesiredSize.Width <= 58.0);

                Assert.Equal(4.0, AutoFitTextHelper.CalculateFontSize(
                    template, longText, 10.0, 20.0, 4.0));
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
