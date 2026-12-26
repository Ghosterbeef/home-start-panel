# Home Start Panel

Lightweight Windows 11 Start Menu companion panel with native DWM Acrylic glassmorphism for monitoring home power (220V grid + backup power station), dual-WAN/LTE failover, and 24-hour chronological timelines via an OpenWrt router API.

## Features

- **Native Windows 11 Start Menu companion** — attaches cleanly to the left side of the Start Menu with VSync slide animation, live DWM Desktop Acrylic glassmorphism (`DWMSBT_TRANSIENTWINDOW`), and optional Start Menu centering.
- **Themes & Windows 11 accent binding** — follows Windows 11 light/dark mode and system accent color in real time, plus 8 built-in glass presets (dark & light) with live preview.
- **Live telemetry cards:**
  - AC grid status, live voltage, daily min–max range, frequency
  - Backup battery / power station charge level, charge/discharge wattage, remaining time, dynamic charging icon
  - Multi-WAN / LTE status with active channel indicators and 24-hour (`00:00–24:00`) chronological timeline
  - Daily power uptime percentage, 24-hour (`00:00–24:00`) chronological outage timeline, min SoC, and outage count/duration
  - Recent power / network / reboot events
- **Zero dependencies** — compiles to a single ~135 KB executable using the built-in Windows .NET Framework 4.x (`csc.exe`).
- **Token-based auth & in-app GitHub auto-updater** — read-only router token stored locally in `config.json`, automatic update check against GitHub Releases with SHA-256 verification and seamless restart.

## Quick Start (Windows 10/11)

1. Download `HomeDashboardPanel.exe` from the [latest release](https://github.com/Ghosterbeef/home-start-panel/releases/latest) and place it in a convenient folder (e.g. `%LOCALAPPDATA%\Programs\HomeDashboardPanel`).
2. Run `HomeDashboardPanel.exe`.
3. Open **Settings** (from the panel or tray icon right-click menu), enter your OpenWrt router URL and your read-only panel token, click **Проверить** and **Сохранить**.
4. Display names (home title, power station name, ISP labels) are synced automatically from the router API `meta` block.

## Build from Source

Requires Windows with built-in .NET Framework 4.x (no Visual Studio or SDK needed):

```powershell
# Build to .\dist\HomeDashboardPanel.exe + SHA256SUMS.txt
.\build.ps1

# Or build and install directly into %LOCALAPPDATA%\Programs\HomeDashboardPanel
.\build.ps1 -Install
```

## Publishing a New Release

Push a semantic version tag (`vX.Y.Z`):

```bash
git tag v1.0.1
git push origin v1.0.1
```

GitHub Actions automatically stamps the version, compiles `HomeDashboardPanel.exe`, computes `SHA256SUMS.txt`, and publishes a GitHub Release that installed apps can pull via **Настройки → Обновление приложения**.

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
    "lte_name": "LTE"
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
    "ac_out_w": 180,
    "est_min": 0,
    "grid_present": true,
    "grid_v": 228.5,
    "grid_hz": 50.0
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
