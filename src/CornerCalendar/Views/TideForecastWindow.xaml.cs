using CornerCalendar.Core.Helpers;
using CornerCalendar.Core.Models;
using CornerCalendar.Core.Services;
using CornerCalendar.Views.Controls;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace CornerCalendar.Views;

public partial class TideForecastWindow : Window
{
    private const double FallbackHeight = 720;
    private WeatherLocation? _location;
    private WeatherLocation? _loadingLocation;
    private TideForecast? _forecast;
    private CancellationTokenSource? _loadCts;
    private string _locationName = string.Empty;
    private readonly DispatcherTimer _refreshCooldownTimer = new();

    public TideForecastWindow()
    {
        InitializeComponent();
        _refreshCooldownTimer.Tick += OnRefreshCooldownTimerTick;
        IsVisibleChanged += OnWindowVisibleChanged;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        DragMove();
    }

    public void ShowTide(WeatherLocation location, Window mainPanel)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(mainPanel);

        bool locationChanged = !Equals(_location, location);
        _location = location;
        _locationName = FormatLocationName(location);
        if (locationChanged)
        {
            _forecast = null;
            RenderEmpty();
        }

        UpdateHeader();
        ApplyMainPanelHeight(mainPanel);
        if (!IsVisible)
            Show();
        WindowPositionHelper.PositionLeftAligned(this, mainPanel);
        UpdateRefreshButtonState();
        if (locationChanged || (_forecast == null && !IsLoadingLocation(location)))
            StartLoad(forceRefresh: false);
    }

    private void ApplyMainPanelHeight(Window mainPanel)
    {
        double height = mainPanel.ActualHeight;
        if (!double.IsFinite(height) || height < 320)
            height = FallbackHeight;
        if (Math.Abs(Height - height) > 0.5)
            Height = height;
    }

    public void UpdateLocation(WeatherLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        if (Equals(_location, location))
            return;

        _location = location;
        _locationName = FormatLocationName(location);
        _forecast = null;
        RenderEmpty();
        UpdateHeader();
        UpdateRefreshButtonState();
        StartLoad(forceRefresh: false);
    }

    private bool IsLoadingLocation(WeatherLocation location)
        => _loadCts != null && Equals(_loadingLocation, location);

    private void StartLoad(bool forceRefresh)
    {
        if (_location is null)
            return;

        if (_loadCts != null)
        {
            try
            {
                _loadCts.Cancel();
            }
            finally
            {
                _loadCts.Dispose();
                _loadCts = null;
                _loadingLocation = null;
            }
        }

        CancellationTokenSource cts = new();
        _loadCts = cts;
        _loadingLocation = _location;
        _ = LoadTideAsync(_location, forceRefresh, cts);
    }

    private async Task LoadTideAsync(
        WeatherLocation location,
        bool forceRefresh,
        CancellationTokenSource cts)
    {
        CancellationToken cancellationToken = cts.Token;
        RefreshTideButton.IsEnabled = false;
        bool hasExisting = _forecast != null;
        StatusText.Text = hasExisting && forceRefresh ? "正在刷新潮汐数据..." : "正在获取潮汐数据...";
        StatusText.Visibility = Visibility.Visible;

        try
        {
            WeatherProviderOptions options = WeatherProviderOptions.FromSettings(AppSettings.Load());
            TideForecast? forecast = await TideService.GetTideAsync(
                location,
                options,
                cancellationToken,
                forceRefresh);
            if (cancellationToken.IsCancellationRequested || !Equals(_location, location))
                return;

            if (forecast == null)
            {
                StatusText.Text = _forecast == null
                    ? "暂无潮汐数据"
                    : "刷新失败，当前显示缓存数据";
                StatusText.Visibility = Visibility.Visible;
                return;
            }

            _forecast = forecast;
            UpdateHeader();
            RenderForecast(forecast);
            StatusText.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (cancellationToken.IsCancellationRequested)
                return;

            string message = FormatErrorMessage(ex);
            StatusText.Text = _forecast == null ? message : $"刷新失败：{message}";
            StatusText.Visibility = Visibility.Visible;
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                _loadCts = null;
                _loadingLocation = null;
                cts.Dispose();
                UpdateRefreshButtonState();
            }
        }
    }

    private void UpdateRefreshButtonState()
    {
        _refreshCooldownTimer.Stop();
        if (_loadCts != null)
        {
            RefreshTideButton.IsEnabled = false;
            return;
        }

        TimeSpan remaining = TideService.GetManualRefreshCooldownRemaining(
            _forecast?.UpdatedAtUtc,
            DateTime.UtcNow);
        if (remaining > TimeSpan.Zero)
        {
            DateTime availableAt = DateTime.UtcNow + remaining;
            RefreshTideButton.IsEnabled = false;
            RefreshTideButton.ToolTip =
                $"每 {TideService.ManualRefreshCooldownHours} 小时可刷新一次，" +
                $"{availableAt.ToLocalTime().ToString("M/d HH:mm", CultureInfo.InvariantCulture)} 后可再次刷新";
            if (IsVisible)
            {
                _refreshCooldownTimer.Interval = remaining + TimeSpan.FromSeconds(1);
                _refreshCooldownTimer.Start();
            }
            return;
        }

        RefreshTideButton.IsEnabled = true;
        RefreshTideButton.ToolTip = "刷新潮汐数据";
    }

    private void OnRefreshCooldownTimerTick(object? sender, EventArgs e)
    {
        _refreshCooldownTimer.Stop();
        UpdateRefreshButtonState();
    }

    private void OnWindowVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
            UpdateRefreshButtonState();
        else
            _refreshCooldownTimer.Stop();
    }

    private static string FormatErrorMessage(Exception exception)
    {
        if (exception is HttpRequestException { StatusCode: HttpStatusCode statusCode })
            return $"潮汐请求失败（HTTP {(int)statusCode}）";
        return string.IsNullOrWhiteSpace(exception.Message)
            ? "潮汐数据获取失败"
            : exception.Message;
    }

    private void RenderForecast(TideForecast forecast)
    {
        HourlyChart.SetPoints(forecast.Hourly);
        IReadOnlyList<TideDaySummary> days = TideService.BuildDailySummaries(forecast);
        TideDayItems.ItemsPanel = (ItemsPanelTemplate)FindResource(
            days.Count > 10 ? "TideDayPanel6" : "TideDayPanel5");
        DailyChart.SetDays(days);
        TideDayItems.ItemsSource = days
            .Select(day => new TideDayDisplayItem(day))
            .ToList();
    }

    private void RenderEmpty()
    {
        HourlyChart.SetPoints(null);
        DailyChart.SetDays(null);
        TideDayItems.ItemsSource = null;
    }

    private void UpdateHeader()
    {
        if (_forecast == null)
        {
            StationText.Text = _locationName;
            return;
        }

        string stationName = string.IsNullOrWhiteSpace(_forecast.StationName)
            ? _forecast.StationId
            : _forecast.StationName;
        string prefix = string.IsNullOrWhiteSpace(_locationName)
            || string.Equals(_locationName, stationName, StringComparison.Ordinal)
            ? stationName
            : $"{_locationName} · {stationName}";
        string updated = _forecast.UpdatedAtUtc
            .ToLocalTime()
            .ToString("M/d HH:mm", CultureInfo.InvariantCulture);
        StationText.Text = $"{prefix} · 更新于 {updated}";
    }

    private static string FormatLocationName(WeatherLocation location)
    {
        if (location.IsAutomatic)
            return "自动定位";

        string name = (location.Name ?? string.Empty).Trim();
        if (name.Length > 0)
            return name;

        if (location.HasCoordinates)
        {
            return $"{location.Latitude!.Value.ToString("0.00", CultureInfo.InvariantCulture)}, " +
                   location.Longitude!.Value.ToString("0.00", CultureInfo.InvariantCulture);
        }

        return "当前位置";
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_loadCts != null)
            return;
        if (TideService.GetManualRefreshCooldownRemaining(_forecast?.UpdatedAtUtc, DateTime.UtcNow) > TimeSpan.Zero)
        {
            UpdateRefreshButtonState();
            return;
        }

        StartLoad(forceRefresh: true);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        Hide();
    }

    protected override void OnClosed(EventArgs e)
    {
        _refreshCooldownTimer.Stop();
        IsVisibleChanged -= OnWindowVisibleChanged;
        _refreshCooldownTimer.Tick -= OnRefreshCooldownTimerTick;
        if (_loadCts != null)
        {
            try
            {
                _loadCts.Cancel();
            }
            finally
            {
                _loadCts.Dispose();
                _loadCts = null;
                _loadingLocation = null;
            }
        }

        base.OnClosed(e);
    }

    private sealed class TideDayDisplayItem
    {
        public string DateLabel { get; }

        public Visibility ExpiredVisibility { get; }

        public IReadOnlyList<TideExtremeDisplayItem> Extremes { get; }

        public TideDayDisplayItem(TideDaySummary day)
        {
            DateLabel = $"{FormatDateLabel(day.Date)} {GetWeekday(day.Date)}";
            ExpiredVisibility = day.Date.Date < DateTime.Today
                ? Visibility.Visible
                : Visibility.Collapsed;
            Extremes = day.Extremes.Count == 0
                ? new[] { new TideExtremeDisplayItem("暂无潮汐数据", "TextSecondaryBrush") }
                : day.Extremes
                    .Select(extreme => new TideExtremeDisplayItem(
                        FormatExtreme(extreme),
                        TideChartThresholds.ResolveBrushKeyForHeight(
                            extreme.Height,
                            "TextSecondaryBrush")))
                    .ToList();
        }

        private static string FormatDateLabel(DateTime date)
        {
            DateTime today = DateTime.Today;
            if (date == today)
                return "今天";
            if (date == today.AddDays(1))
                return "明天";
            return date.ToString("M/d", CultureInfo.InvariantCulture);
        }

        private static string FormatExtreme(TideExtreme extreme)
        {
            string type = extreme.Type == TideExtremeType.High ? "满潮" : "干潮";
            string time = extreme.Time.ToString("HH:mm", CultureInfo.InvariantCulture);
            string height = extreme.Height.ToString("F2", CultureInfo.InvariantCulture);
            return $"{type} {time} {height} m";
        }

        private static string GetWeekday(DateTime date) => date.DayOfWeek switch
        {
            DayOfWeek.Sunday => "周日",
            DayOfWeek.Monday => "周一",
            DayOfWeek.Tuesday => "周二",
            DayOfWeek.Wednesday => "周三",
            DayOfWeek.Thursday => "周四",
            DayOfWeek.Friday => "周五",
            _ => "周六"
        };
    }

    private sealed class TideExtremeDisplayItem
    {
        public string Label { get; }

        public Brush Foreground { get; }

        public TideExtremeDisplayItem(string label, string brushKey)
        {
            Label = label;
            Foreground = Application.Current?.TryFindResource(brushKey) as Brush ?? Brushes.Gray;
        }
    }
}
