# CornerCalendar

[![.NET 8](https://img.shields.io/badge/.NET-8-blue)](https://dotnet.microsoft.com/)
[![WPF](https://img.shields.io/badge/UI-WPF-purple)](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/)
[![Windows](https://img.shields.io/badge/Platform-Windows-0078d4)](https://www.microsoft.com/windows)
[![GitHub Release](https://img.shields.io/github/v/release/Chendaqian/CornerCalendar?label=Release)](https://github.com/Chendaqian/CornerCalendar/releases/latest)
[![Build Status](https://img.shields.io/github/actions/workflow/status/Chendaqian/CornerCalendar/release.yml?label=Build)](https://github.com/Chendaqian/CornerCalendar/actions/workflows/release.yml)
[![License](https://img.shields.io/badge/license-MIT-blue)](LICENSE.txt)
[![GitHub Stars](https://img.shields.io/github/stars/Chendaqian/CornerCalendar?style=flat)](https://github.com/Chendaqian/CornerCalendar/stargazers)
[![GitHub Downloads](https://img.shields.io/github/downloads/Chendaqian/CornerCalendar/total?style=flat)](https://github.com/Chendaqian/CornerCalendar/releases/latest)
[![GitHub Last Commit](https://img.shields.io/github/last-commit/Chendaqian/CornerCalendar?style=flat)](https://github.com/Chendaqian/CornerCalendar/commits/master)

**English | [简体中文](README_zh.md) | [User guide](wiki/wiki.md)**

<div align="center">
  
  ![icon](https://raw.githubusercontent.com/Chendaqian/CornerCalendar/refs/heads/master/src/CornerCalendar/Resources/icon.png)
  
</div>

CornerCalendar is a Windows calendar utility that replaces the taskbar calendar flyout with a compact monthly calendar. It stays in the system tray as an animated runner icon that speeds up with CPU load, opens with a click on the tray runner, and keeps calendar information close without opening a full desktop calendar application.

## Features

- Monthly calendar with lunar dates, traditional festivals, solar terms, legal holidays, and Chinese mainland workday adjustments.
- Four built-in ICS calendars from [YangH9/ChinaCalendar](https://github.com/YangH9/ChinaCalendar): legal holidays and makeup workdays, festivals and observances, solar terms, and lunar dates; plus one supplemental public-festival ICS from [china-holidays-extra](https://wzx-xle.github.io/china-holidays-extra/) (MIT) that includes Christmas and other observances; all use local caching.
- Daily auspicious and inauspicious activities are calculated with the MIT-licensed [6tail/lunar-csharp](https://github.com/6tail/lunar-csharp) library; ICS-provided values take priority when available.
- ICS subscriptions parsed by [Ical.Net](https://github.com/ical-org/ical.net), including multiple subscriptions, aliases, refresh intervals, and event-color dots.
- Click a date to open a separate detail window showing lunar information, holidays, and that day's schedules.
- Optional weather summary at the top of the calendar, including today's high and low temperatures, feels-like temperature, precipitation probability, wind, humidity, UV index, cloud cover, and visibility; click it for a temperature and feels-like chart centered on the current time covering the past and next 24 hours, along with the high and low temperature curves spanning the previous 7 days plus today and the next 7 days, and the 8-day forecast cards; Open-Meteo returns the previous 7 days directly while QWeather seeds missing local daily history from Open-Meteo and then replaces matching dates with its own daily data; when a provider has no historical hourly data and no local history exists, an Open-Meteo hourly snapshot is fetched and cached first, then replaced by the selected provider's newer values for the same times, with seed history and past hours that were not actually refreshed rendered in dimmed colors to distinguish them from live forecasts, with IP-based automatic location or searched and selected locations whose administrative region and coordinates are saved (so duplicate city names resolve to the intended place). Multiple locations can be switched from the main panel. Weather is prefetched in the background, cached locally, and refreshed at a configurable 1/5/10/20/30/60/120/240-minute interval (120 minutes by default). The weather card also provides a tide button that opens a tide card with 10-day hourly tide curves, daily high/low tide curves, and each day's high and low tide times and heights; tide data comes from the QWeather ocean API (finding a nearby tide station for the current location), is fetched and cached on first open, and is fetched again only when the refresh button on the tide card is clicked, with the refresh button limited to once every 12 hours; cached data stays available, expired dates remain visible and are marked as expired, and a refresh merges the latest two history days with the new 10-day data. The tide feature is disabled by default and can be enabled in Settings → Weather.
- Animated tray runner inspired by [RunCat365](https://github.com/runcat-dev/RunCat365) with 40 bundled runners from [RunnerGallery](https://runcat-dev.github.io/RunnerGallery/): animation speed follows CPU load, dark themes are recolored automatically, and a settings tab previews and selects runners.
- Automatic GitHub Release checks with Windows notification center reminders; click a notification to open its release page, or skip that version from the tray menu. The About page includes an automatic-check switch (on by default, checks once 30 seconds after startup) and manual checks.
- Tray context menu, startup option, light/dark/follow-system themes, configurable font size, a large main-panel option, and settings/about/update pages.
- Custom taskbar time is enabled on all displays by default. In Settings → General, choose custom time, Windows time, or hidden time for each display. Templates support spaces, line breaks, weekdays, and lunar dates, and the clock text color and font size can be customized for screens using custom time. Windows controls its own clock format and seconds; exiting restores native clocks.
- No taskbar overlay windows or system file changes. On Windows 11, the app downloads Microsoft public symbols in the background for second-by-second updates and per-display settings. The cache works offline until a Windows update requires new symbols. Without symbols, uniform custom clocks follow the system refresh schedule and mixed configurations show system clocks.

## Requirements

- Windows 10 version 1809 or later, or Windows 11.
- .NET 8 SDK for development.
- The self-contained release does not require a separate .NET runtime.
- Network access is required for fresh ChinaCalendar, user ICS, geocoding, and weather data. Cached ICS and weather data can be used while offline.

## Download

Download the latest release from [GitHub Releases](https://github.com/Chendaqian/CornerCalendar/releases/latest).

Two Windows x64 packages are published:

- `self-contained`: includes the .NET runtime and is the recommended package for most users.
- `framework`: smaller package that requires the .NET 8 Desktop Runtime.

## Build From Source

```powershell
dotnet build src\CornerCalendar.sln
dotnet test src\CornerCalendar.sln
```

On pull requests, [the test workflow](.github/workflows/test.yml) builds the native clock and runs the managed test suite on Windows. Release tags run the same checks before packaging. A failed check stops the release.

Run the debug build with:

```powershell
.\src\CornerCalendar\bin\Debug\net8.0-windows10.0.17763.0\win-x64\CornerCalendar.exe
```

Create both release variants with:

```powershell
pwsh scripts\Publish-Artifacts.ps1
```

The artifacts are written to `release/` and are not committed to the repository.

## Versioning And Releases

`<Version>` in [`CornerCalendar.csproj`](src/CornerCalendar/CornerCalendar.csproj) controls the generated assembly version. The release workflow builds `CornerCalendar.dll`, reads its actual `AssemblyName.Version`, and uses that value for the artifacts and GitHub Release. The tag only triggers the workflow and must match the detected assembly version, with or without a leading `v`.

Release procedure:

1. Update `<Version>` in `src/CornerCalendar/CornerCalendar.csproj`.
2. Add the matching version to `CHANGELOG.md` using a heading such as `## 1.4.0 - 2026-12-12` and a nonempty change list.
3. Run `pwsh scripts/Publish-Release.ps1` to build the current assembly, commit and push the current branch, create the matching `v<Version>` tag, and push it to GitHub.

If the tag already exists, the script deletes the local and remote tag after pushing the branch, then recreates it at the current commit and pushes it to trigger publishing again. `-WhatIf` previews without deleting tags; `-WaitForRelease` waits for the newly triggered run.

The workflow in [`.github/workflows/release.yml`](.github/workflows/release.yml) validates the tag, builds both packages, uploads them, and creates a GitHub Release named `v<Version>` with the complete matching section from CHANGELOG.md. Both the local script and CI stop if the file or version section is missing, the version is duplicated, the date is invalid, or the body is empty. Use `-WhatIf` to preview the version, release notes, pending changes, and tag without committing or pushing. Add `-WaitForRelease` to wait for and verify the Release after the tag is pushed (run `gh auth login` first).

## Data And Privacy

CornerCalendar stores settings, calendar caches, weather cache, and error logs under `%LOCALAPPDATA%\CornerCalendar\`:

- `settings.json`: application settings.
- `cache/`: ICS subscription cache files.
- `weather-cache.json`: locally cached weather results.
- `weather-hourly-history.json`: local hourly history used to fill the past 24 hours for providers without historical hourly data.
- `weather-daily-history.json`: local daily history used to fill the previous 7 days of high/low temperature curves for providers without historical daily data.
- `tide-cache.json`: cached 10-day hourly tide heights and high/low tide data.
- `error.log`: application error log.

Weather automatic location uses a public IP geolocation service. Manually configured cities use Open-Meteo geocoding or the QWeather GeoAPI, depending on the selected provider. Tide data uses the QWeather GeoAPI tide-station POI lookup and ocean data API. Calendar URLs configured by the user are requested directly by the application.

## Configuration

Settings → General provides a main window animation switch and separate opening and closing durations from 0 to 2000 milliseconds. Opening and closing both default to 600 ms. A value of 0 completes the transition immediately. Animations also follow the Windows animation effects setting. Below the font size slider, the large main-panel switch proportionally scales the calendar panel. Above the taskbar clock format, the clock text color and font size can be configured.

The Settings window can configure theme, font size, startup behavior, user ICS subscriptions, ICS refresh frequency, weather provider, weather locations, weather API URL, weather refresh frequency, display options, and the tray runner. The weather provider can be Open-Meteo or QWeather; QWeather uses Ed25519 JWT authentication and requires an API host, developer ID, project ID, key ID, and PEM private key. When adding a weather location, search by name and pick a candidate showing its administrative region; the selected coordinates are saved. Locations saved by name in older versions continue to be resolved by name. The weather refresh frequency can be 1, 5, 10, 20, 30, 60, 120, or 240 minutes and defaults to 120 minutes.

## Project Layout

```text
src/
├── CornerCalendar.sln
├── CornerCalendar.Tests/
└── CornerCalendar/
    ├── App.xaml(.cs)                 # composition root, tray runner animation, lifecycle
    ├── Core/Models/                   # calendar, ChinaCalendar, weather, and runner models
    ├── Core/Services/                 # settings, ICS, ChinaCalendar, and weather services
    ├── Core/Helpers/                  # Win32, theme, lunar, startup, runner animation, and icon helpers
    ├── ViewModels/                    # calendar and event presentation logic
    └── Views/                         # popup, settings, detail, and controls
```

## Calendar Data Source

The application uses ICS subscriptions as its only calendar data source. The built-in ChinaCalendar subscriptions are:

- `中国日历-法定节假日`: legal holidays and makeup workdays — [`cal_holiday.ics`](https://yangh9.github.io/ChinaCalendar/cal_holiday.ics).
- `中国日历-节日纪念日`: festivals and observances — [`cal_festival.ics`](https://yangh9.github.io/ChinaCalendar/cal_festival.ics).
- `中国日历-二十四节气`: the 24 solar terms — [`cal_solarTerm.ics`](https://yangh9.github.io/ChinaCalendar/cal_solarTerm.ics).
- `中国日历-农历`: lunar dates and almanac information — [`cal_lunar.ics`](https://yangh9.github.io/ChinaCalendar/cal_lunar.ics).
- `中国日历-公共节日补充`: supplemental public festivals not covered by the other built-in sources (such as Christmas, Halloween, and Thanksgiving) — [`china-holidays-extra.ics`](https://wzx-xle.github.io/china-holidays-extra/china-holidays-extra.ics), MIT licensed.

User-added calendars are also loaded through ICS. The Windows system calendar is not used by the application.

## License

CornerCalendar is released under the [MIT License](LICENSE.txt).

## Weather Icons

The QWeather icons are provided by [QWeather Icons](https://icons.qweather.com/) and are used under the [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) license; all rights remain with QWeather. The icon font and its license are distributed with the application, with the license text at `Resources/Fonts/qweather-icons-LICENSE.txt`.

## Contributors

<a href="https://github.com/Chendaqian/CornerCalendar/graphs/contributors">
  <img src="https://contrib.rocks/image?repo=Chendaqian/CornerCalendar" />
</a>

## Star History

<a href="https://www.star-history.com/?repos=Chendaqian%2FCornerCalendar&type=date&legend=top-left">
 <picture>
   <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/chart?repos=Chendaqian/CornerCalendar&type=date&theme=dark&legend=top-left&sealed_token=GSQCZEqbIKA2ooC2Ro_m5B-BQOYdGGq1wjfaNu0yuioAu4cB8U4I4SZEkKp8fwhPgbCyRHmroRbKl3rs7RpAYNDVB-HHxiRzhy9KSm61wEvrJtelCgGK1U7DOeMQ5vP9q1Rg57rbJ1Ms6V_GKDx0zdoEw7_ru9hMswBpzHh_Bx6wLYeTSR4ReJW1C0fL" />
   <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/chart?repos=Chendaqian/CornerCalendar&type=date&legend=top-left&sealed_token=GSQCZEqbIKA2ooC2Ro_m5B-BQOYdGGq1wjfaNu0yuioAu4cB8U4I4SZEkKp8fwhPgbCyRHmroRbKl3rs7RpAYNDVB-HHxiRzhy9KSm61wEvrJtelCgGK1U7DOeMQ5vP9q1Rg57rbJ1Ms6V_GKDx0zdoEw7_ru9hMswBpzHh_Bx6wLYeTSR4ReJW1C0fL" />
   <img alt="Star History Chart" src="https://api.star-history.com/chart?repos=Chendaqian/CornerCalendar&type=date&legend=top-left&sealed_token=GSQCZEqbIKA2ooC2Ro_m5B-BQOYdGGq1wjfaNu0yuioAu4cB8U4I4SZEkKp8fwhPgbCyRHmroRbKl3rs7RpAYNDVB-HHxiRzhy9KSm61wEvrJtelCgGK1U7DOeMQ5vP9q1Rg57rbJ1Ms6V_GKDx0zdoEw7_ru9hMswBpzHh_Bx6wLYeTSR4ReJW1C0fL" />
 </picture>
</a>
