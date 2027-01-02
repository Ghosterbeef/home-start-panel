# Changelog

All notable changes to **Home Start Panel** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [v1.2.9] - 2026-12-30

### Fixed
- **Lock Screen Widget config discovery**: Look up `config.json` in the parent application folder (`..\config.json`) before falling back to the default `%LOCALAPPDATA%\Programs\HomeDashboardPanel` directory, fixing authorization errors when the app is installed in a custom location.

## [v1.2.8] - 2026-12-30

### Fixed
- **Multi-monitor Start Menu alignment**: Cache settled Start Menu geometry per monitor (`_settledRectByMonitor`), query DPI for the target monitor via `GetDpiForMonitor` instead of always using the primary display, and perform post-animation geometry refinement (`320 ms` / `540 ms`) with dynamic footer detection so the panel snaps accurately when switching monitors.

## [v1.2.7] - 2026-12-28

### Added
- **Power station Standby anomaly alerts**:
  - Added a per-category toggle in **Settings → Уведомления** to enable/disable Standby-stuck alerts.
  - Added native Windows notifications when a Standby anomaly is detected or cleared.
  - Added a warning indicator in the Start Menu panel and a red `ЗАВИСАНИЕ` status badge in the built-in Dashboard.

### Changed
- Raised the power telemetry staleness threshold to `150 s` to support gentler 60-second Modbus polling intervals without false offline indicators.

## [v1.2.6] - 2026-12-27

### Added
- **Extended power station telemetry in Dashboard**:
  - Display average battery temperature (`°C`) and battery charge cycle count in the Battery card.
  - Display Modbus polling latency (`ms`) and active polling interval (`s`) in the Power section header.

## [v1.2.5] - 2026-12-27

### Added
- **6-step color gradient scale for 220V uptime**: Replaced the binary green/red coloring on uptime progress bars and 12-month calendar day tiles with a 6-step gradient from green (`100%`) through yellow-green, amber, and orange down to red, visually reflecting outage severity at a glance.

## [v1.2.4] - 2026-12-27

### Changed
- **Dashboard Overview layout**: Moved the on-demand **Connectivity Check** (YouTube / Yandex / Telegram) into its own dedicated card instead of nesting it inside the LTE block.

### Fixed
- **Window foreground focus**: Ensured the built-in Dashboard and Settings windows reliably come to the foreground when opened from the Start Menu companion panel or tray icon.

## [v1.2.3] - 2026-12-27

### Added
- **Multi-node Wi-Fi & wired LAN client view**:
  - Display both Wi-Fi (`5 GHz` / `2.4 GHz`) and wired `LAN` clients across the router and all Mesh nodes in the **Devices** tab.
  - Added per-node and connection-type filters (`Все`, `Wi-Fi`, `LAN`) and clickable node overview cards that jump directly to the filtered client list.

## [v1.2.2] - 2026-12-27

### Fixed
- **Lock Screen Widget stability**: Avoid re-sending the Adaptive Card template payload on every lock screen activation and stabilized the compact (`Small`) widget layout to prevent flickering or clipped metrics.

## [v1.2.1] - 2026-12-27

### Fixed
- **Widget installer & packaging**: Fixed the temporary filename handling when downloading `LockScreenWidget.zip` during installation/updates and fixed XML version substitution in `AppxManifest.xml` during builds.

## [v1.2.0] - 2026-12-27

### Added
- **Windows 11 Lock Screen & `Win+W` companion widget** (`LockScreenWidget`, .NET 8):
  - Native Windows App SDK Adaptive Card widget showing 220V grid voltage, power station battery state, and active internet channel on the Windows 11 Lock Screen and Widgets board.
  - One-click **Install / Reinstall / Uninstall** directly from **Settings** (requires Windows Developer Mode).
  - Smart auto-updater support: automatically downloads and updates `LockScreenWidget.zip` alongside `HomeDashboardPanel.exe` when the widget is installed.
- **GitHub Actions packaging**: Automatically builds and attaches `LockScreenWidget.zip` and updates `SHA256SUMS.txt` on release tags.

## [v1.1.0] - 2026-12-27

### Added
- **Built-in native Windows 11 Acrylic Dashboard window** (`DashboardWindow.cs`):
  - **Overview** tab: active automation scenario banner, Dual WAN / LTE channel status, power station & 220V metrics, and Wi-Fi / Mesh node summary.
  - **Statistics** tab: Day / Week / Month / Year power & internet uptime metrics plus an interactive 12-month calendar with per-day event breakdowns.
  - **Devices** tab: live list of connected local network clients.
  - **Logs** tab: live filtered router event log (`mwan3`).
- Opens directly from the panel footer and tray menu with synchronized Acrylic theme styling.

## [v1.0.6] - 2026-12-26

### Changed
- **Admin dashboard & token recovery**: Open the router's LuCI admin dashboard route for token issuance and auth recovery flows.

## [v1.0.5] - 2026-12-26

### Added
- **Windows local notifications**: Native desktop alerts with a master toggle and independent per-category switches in Settings (220V grid outage/recovery, low battery `20%` / `10%`, internet channel switch, and available app updates).

## [v1.0.4] - 2026-12-26

### Added
- **Configurable auto-update check interval**: Added a setting in **Settings → Обновление приложения** to choose how frequently the app checks GitHub Releases in the background.

## [v1.0.3] - 2026-12-26

### Added
- Periodic background update checks against GitHub Releases.

### Fixed
- Resolved HTTP response caching when checking for new releases so newly published tags are detected immediately.

## [v1.0.2] - 2026-12-26

### Changed
- Pass the read-only panel token via URL hash when opening the web dashboard for seamless read-only auto-authentication.

## [v1.0.1] - 2026-12-26

### Fixed
- Deduplicated power wattage display during grid outages and moved AC load wattage readout onto the battery card for clearer power visibility.

## [v1.0.0] - 2026-12-26

### Added
- **Initial release of Home Start Panel**:
  - Windows 11 Start Menu companion panel with DWM Desktop Acrylic glassmorphism, VSync slide animation, Windows 11 light/dark + accent color sync, and 8 built-in glass presets.
  - Real-time monitoring of 220V grid status, backup power station SoC/SoH/load, Dual WAN & LTE internet channels, today's uptime bar, and recent events via OpenWrt router API.
  - Settings window with connection test, theme preview, startup registration, and built-in GitHub Releases auto-updater with SHA-256 verification.
  - Automated GitHub Actions release pipeline (`HomeDashboardPanel.exe` + `SHA256SUMS.txt`).

[v1.2.9]: https://github.com/Ghosterbeef/home-start-panel/compare/v1.2.8...v1.2.9
[v1.2.8]: https://github.com/Ghosterbeef/home-start-panel/compare/v1.2.7...v1.2.8
[v1.2.7]: https://github.com/Ghosterbeef/home-start-panel/compare/v1.2.6...v1.2.7
[v1.2.6]: https://github.com/Ghosterbeef/home-start-panel/compare/v1.2.5...v1.2.6
[v1.2.5]: https://github.com/Ghosterbeef/home-start-panel/compare/v1.2.4...v1.2.5
[v1.2.4]: https://github.com/Ghosterbeef/home-start-panel/compare/v1.2.3...v1.2.4
[v1.2.3]: https://github.com/Ghosterbeef/home-start-panel/compare/v1.2.2...v1.2.3
[v1.2.2]: https://github.com/Ghosterbeef/home-start-panel/compare/v1.2.1...v1.2.2
[v1.2.1]: https://github.com/Ghosterbeef/home-start-panel/compare/v1.2.0...v1.2.1
[v1.2.0]: https://github.com/Ghosterbeef/home-start-panel/compare/v1.1.0...v1.2.0
[v1.1.0]: https://github.com/Ghosterbeef/home-start-panel/compare/v1.0.6...v1.1.0
[v1.0.6]: https://github.com/Ghosterbeef/home-start-panel/compare/v1.0.5...v1.0.6
[v1.0.5]: https://github.com/Ghosterbeef/home-start-panel/compare/v1.0.4...v1.0.5
[v1.0.4]: https://github.com/Ghosterbeef/home-start-panel/compare/v1.0.3...v1.0.4
[v1.0.3]: https://github.com/Ghosterbeef/home-start-panel/compare/v1.0.2...v1.0.3
[v1.0.2]: https://github.com/Ghosterbeef/home-start-panel/compare/v1.0.1...v1.0.2
[v1.0.1]: https://github.com/Ghosterbeef/home-start-panel/compare/v1.0.0...v1.0.1
[v1.0.0]: https://github.com/Ghosterbeef/home-start-panel/releases/tag/v1.0.0
