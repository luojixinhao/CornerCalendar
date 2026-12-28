using CornerCalendar.Core.Helpers;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Xunit;

namespace CornerCalendar.Tests;

public class WindowPositionHelperTests
{
    [Fact]
    public void 托盘打开复用窗口时回到主屏且时钟仍可指定副屏()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            Window window = new() { Width = 160, Height = 100, ShowInTaskbar = false };
            try
            {
                nint hwnd = new WindowInteropHelper(window).EnsureHandle();
                nint primary = TaskbarClockHelper.MonitorAt(0, 0);
                List<nint> monitors = new(4);
                Assert.True(EnumDisplayMonitors(0, 0, (monitor, _, _, _) =>
                {
                    monitors.Add(monitor);
                    return true;
                }, 0));
                Assert.Contains(primary, monitors);
                foreach (nint monitor in monitors)
                {
                    WindowPositionHelper.PositionNearTaskbar(window, monitor);
                    Assert.Equal(monitor, MonitorFromWindow(hwnd, 0));

                    WindowPositionHelper.PositionNearTaskbar(window);
                    Assert.Equal(primary, MonitorFromWindow(hwnd, 0));
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                window.Close();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void 主面板靠近屏幕左侧时设置窗口改放到右侧()
    {
        ScreenRect anchor = new(8, 100, 688, 900);
        ScreenRect workArea = new(0, 0, 1920, 1040);

        ScreenRect bounds = WindowPositionHelper.GetLeftBounds(anchor, workArea, 760, 620, 20);

        Assert.Equal(708, bounds.Left);
        Assert.Equal(280, bounds.Top);
        Assert.Equal(1468, bounds.Right);
        Assert.Equal(900, bounds.Bottom);
    }

    [Fact]
    public void 左侧空间足够时设置窗口保持放在主面板左侧()
    {
        ScreenRect anchor = new(1000, 100, 1680, 900);
        ScreenRect workArea = new(0, 0, 1920, 1040);

        ScreenRect bounds = WindowPositionHelper.GetLeftBounds(anchor, workArea, 760, 620, 20);

        Assert.Equal(220, bounds.Left);
        Assert.Equal(280, bounds.Top);
        Assert.Equal(980, bounds.Right);
        Assert.Equal(900, bounds.Bottom);
    }

    private delegate bool MonitorCallback(nint monitor, nint dc, nint rect, nint data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);
}