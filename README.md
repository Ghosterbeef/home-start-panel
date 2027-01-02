# Home Start Panel

Lightweight Windows 11 Start Menu companion panel, built-in Acrylic dashboard, and Lock Screen widget for monitoring home power (220V grid + backup power station), dual-WAN/LTE failover, and local network devices via an OpenWrt router API.

<p align="center">
  <img src="docs/screenshots/panel-themes.png" alt="Home Start Panel — Dark, Rose, and Light Glass Themes" width="880" />
</p>

## Features

- **Native Windows 11 Start Menu companion** — attaches cleanly to the left side of the Start Menu with VSync slide animation, live DWM Desktop Acrylic glassmorphism (`DWMSBT_TRANSIENTWINDOW`), per-monitor DPI & layout caching, and optional Start Menu centering.
- **Themes & Windows 11 accent binding** — follows Windows 11 light/dark mode and system accent color in real time, plus 8 built-in glass presets (dark, rose & light) with live preview.
- **Built-in Acrylic Dashboard** — native 4-tab window opened directly from the panel:
  - **Overview** — automation scenario banner, Dual WAN / LTE status, on-demand connectivity check, power station & 220V metrics (SoC, SoH, battery temperature, cycle count, Modbus latency/interval), and clickable Wi-Fi/Mesh node cards.
  - **Statistics & 12-Month Calendar** — Day / Week / Month / Year uptime breakdown, 6-step color gradient for 220V availability, and clickable 12-month calendar with per-day event details.
  - **Devices** — unified Wi-Fi (5 GHz / 2.4 GHz) and wired LAN clients across router and Mesh nodes with per-node and band filters.
  - **Logs** — live filtered router event log (`mwan3`).
- **Windows 11 Lock Screen & `Win+W` Widget** — optional companion widget installed in one click from Settings (requires Windows Developer Mode) and automatically updated alongside the main app.
- **Windows Notifications** — native toast/balloon notifications with master and per-category toggles (220V grid outage/recovery, low battery 20%/10%, station Standby anomaly, internet channel switch, and GitHub updates).
- **Zero external dependencies & GitHub Auto-Updater** — main app compiles to a single ~230 KB executable via built-in .NET Framework 4.x (`csc.exe`), with SHA-256 verified one-click updates and configurable background checks from GitHub Releases.

## Screenshots

### Built-in Dashboard — Overview
<p align="center">
  <img src="docs/screenshots/dashboard-overview.png" alt="Built-in Dashboard Overview" width="760" />
</p>

### Statistics & 12-Month Uptime Calendar
| Period Statistics | 12-Month Calendar (6-Step 220V Gradient) |
| :---: | :---: |
| <img src="docs/screenshots/dashboard-stats.png" alt="Statistics Tab" width="440" /> | <img src="docs/screenshots/dashboard-calendar.png" alt="12-Month Daily Calendar" width="440" /> |

### Network Devices & Settings
| Multi-Node Devices (Wi-Fi & LAN) | Settings, Notifications & Auto-Updater |
| :---: | :---: |
| <img src="docs/screenshots/dashboard-devices.png" alt="Devices Tab" width="520" /> | <img src="docs/screenshots/settings.png" alt="Settings Window" width="320" /> |

## Quick Start (Windows 10/11)

1. Download `HomeDashboardPanel.exe` from the [latest release](https://github.com/Ghosterbeef/home-start-panel/releases/latest) and place it in a convenient folder (e.g. `%LOCALAPPDATA%\Programs\HomeDashboardPanel`).
2. Run `HomeDashboardPanel.exe`.
3. Open **Settings** (from the panel or tray icon right-click menu), enter your OpenWrt router URL and your read-only panel token, click **Проверить** and **Сохранить**.
4. Display names (home title, power station name, ISP and Wi-Fi node labels) are synced automatically from the router API `meta` block.
5. *(Optional)* Enable **Developer Mode** in Windows Settings and click **Установить** next to **Виджет экрана блокировки** to add the companion widget to your Windows 11 Lock Screen and `Win+W` board.

## Build from Source

### Main App (`.NET Framework 4.x`, built into Windows — no Visual Studio needed)

```powershell
# Build to .\dist\HomeDashboardPanel.exe + SHA256SUMS.txt
.\build.ps1

# Or build and install directly into %LOCALAPPDATA%\Programs\HomeDashboardPanel
.\build.ps1 -Install
```

### Lock Screen Widget (`.NET 8 SDK`)

```powershell
.\LockScreenWidget\build-and-register.ps1
```

## Publishing a New Release

1. Add a section for the new version (`## [vX.Y.Z] - YYYY-MM-DD`) to [CHANGELOG.md](CHANGELOG.md).
2. Push a semantic version tag (`vX.Y.Z`):

```bash
git tag v1.3.0
git push origin v1.3.0
```

GitHub Actions automatically stamps the version, compiles `HomeDashboardPanel.exe` and `LockScreenWidget.zip`, computes `SHA256SUMS.txt`, extracts the version notes from [CHANGELOG.md](CHANGELOG.md), and publishes a GitHub Release that installed apps can pull via **Настройки → Обновление приложения**.

## Expected Router API Contract

`GET <router_url>/cgi-bin/api?action=panel_summary` with `Cookie: panel_token=<token>` (or `X-Panel-Token`):

```json
{
  "ok": true,
  "server_time": 1798286514,
  "meta": {
    "home_name": "My Home",
    "station_name": "Power Station",
    "isp1_name": "ISP 1",
    "isp2_name": "ISP 2",
    "lte_name": "LTE",
    "router_wifi_name": "Router Wi-Fi",
    "mesh1_name": "Mesh Main",
    "mesh2_name": "Mesh Node"
  },
  "scenario": "1",
  "wan": "online",
  "wwan": "offline",
  "active_isp": "isp1",
  "uptime": "12d 4h 30m",
  "power": {
    "online": true,
    "soc": 98,
    "soh": 99,
    "bat_w": 0,
    "bat_status": 0,
    "bat_temp_c": 27,
    "bat_cycles": 42,
    "ac_out_w": 180,
    "est_min": 0,
    "grid_present": true,
    "grid_v": 228.5,
    "grid_hz": 50.0,
    "inv_status": 2,
    "stuck": false,
    "poll_ms": 142,
    "poll_interval_s": 60
  },
  "stats_today": {
    "has_data": true,
    "grid_uptime_pct": 100.0,
    "grid_off_sec": 0,
    "outage_count": 0,
    "min_soc": 98,
    "gv_min": 221.0,
    "gv_max": 233.5,
    "day_now_sec": 54000,
    "grid_segments": [[0, 54000, 1]],
    "net_segments": [[0, 54000, "isp1"]]
  },
  "recent_events": []
}
```
