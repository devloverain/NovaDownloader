# ⚡ NovaDownloader

**NovaDownloader** is an ultra-fast, modern, multi-segmented Download Manager & Media Stream Grabber written in **C# / .NET 10** for Windows.

Designed as a sleek Dark/Light Fluent alternative to legacy download managers, NovaDownloader combines a dynamic work-stealing HTTP(S) engine, FTP/FTPS, BitTorrent/Magnet, HLS/DASH streaming capture, enhanced `yt-dlp` media extraction, named download schedules, built-in power tools, and seamless browser integration.

---

## 🎬 Showcase

### Main Dashboard (Downloading, Paused, Completed & Queued)
![NovaDownloader Main App Demo](docs/demos/main_app_demo.gif)

### Compact Start, Progress & Finish Dialogs
![NovaDownloader Dialogs Demo](docs/demos/dialogs_demo.gif)

### YouTube, X & Reddit Stream Capture
![NovaDownloader YouTube and Social Demo](docs/demos/youtube_social_demo.gif)

---

## 🌟 Key Features (v1.3.0)

### 1. Dynamic Multi-Segment Engine (`NovaDownloader.Core`)
- **Dynamic work-stealing segmentation:** Up to 16 parallel connections per file; idle workers split the largest remaining segment at a 4 KiB-aligned midpoint to eliminate slow tails.
- **Single-round-trip probing:** Uses `GET Range: bytes=0-` to detect size, range support, `ETag`, `Last-Modified`, and final redirect URL in one request.
- **Resilient retries & host limits:** Exponential backoff with jitter and adaptive per-host connection caps when servers throttle (`429`/`503`/`403`/resets).
- **Crash-safe resume & disk I/O:** `If-Range` validator checks, `FlushToDisk` checkpoints, **NTFS sparse file** pre-allocation, and free-space verification before starting.
- **Hierarchical speed limiter:** Live token-bucket throttling across `per-download → per-queue → global`.
- **Advanced HTTP control:** Cookie, `Referer`, `User-Agent`, custom headers, and `POST` forwarding; mirror round-robin; and **Refresh Download Address** without losing progress.
- **Live Segment Map** inside the progress dialog + **MD5 / SHA-1 / SHA-256** checksum verification on finished files.

### 2. Multi-Protocol & Stream Support (`NovaDownloader.Core` & `NovaDownloader.Media`)
- **HTTP / HTTPS** (multi-segment dynamic engine)
- **FTP / FTPS** (explicit TLS with `PASV` and `REST` offset resume)
- **BitTorrent & Magnet Links** (via `MonoTorrent`)
- **HLS (`.m3u8`)** with parallel segment fetching, AES-128 decryption, and `ffmpeg.exe` muxing
- **MPEG-DASH (`.mpd`)** manifest parser and parallel video/audio muxing via `ffmpeg.exe`
- **Enhanced `yt-dlp` integration:** Auto-install with **SHA-256 verification**, automatic **Node/Deno JS runtime** detection (`--js-runtimes`), Netscape `--cookies` file forwarding (no deprecated header warnings), smart format fallback with automatic retry, qualities up to **1440p / 4K / 8K** or **MP3**, optional **subtitles**, **chapters**, **SponsorBlock**, and diagnostics in `%LocalAppData%\NovaDownloader\Logs\ytdlp.log`.

### 3. Crash-Safe Persistence
- **SQLite (WAL mode)** storage (`%LocalAppData%\NovaDownloader\downloads.db`) with automatic migration from legacy `downloads.json`.

### 4. Browser Extension (`extension/` v1.3.0)
- Supports **Chrome, Opera, Opera GX, Edge, Brave, Vivaldi, and Firefox** via Native Messaging Host (`com.novadownloader.host`).
- **Floating Video Grabber** above HTML5 players and **YouTube Shorts** with quality & MP3 options.
- **Selection Link Grabber** floating pill opening the **Batch Download** window with live size probing and smart filters.
- **Right-click context menus:** *Download with NovaDownloader*, *Download all links / images / videos*.
- **Alt-click bypass** (hold `Alt` while clicking any link to use the browser's built-in downloader).
- **Per-site pause/exclude toggle** and **MP3** quick button inside the popup, plus full `.youtube.com` cookie merging for authenticated downloads.
- **SPA-safe stream tracking** and `CHECK_HEALTH` IPC action.

### 5. Built-in Tools & Productivity (`Tools` Menu & `Options → Advanced`)
- **Site Grabber:** Async web crawler with depth, same-domain, and file-extension filters.
- **URL Pattern & `.TXT` Batch Import:** Expand patterns like `file[001-100].zip`, `[1-10:2]`, or `[a-f]`, or import `.txt` link lists.
- **Hugging Face Model Downloader:** Fetch model files by repo ID/URL with mirror, optional access token, and **SHA-256** verification.
- **LAN Share (Local Wi-Fi):** Share files and text snippets directly with phones and PCs on the same network (no cloud or account).
- **Mini Floating Drop Zone:** Always-on-top mini window showing live speed and accepting drag-and-drop URLs / `.torrent` files.
- **Clipboard Monitor** for downloadable URLs, streams, and magnet links.
- **Optional Antivirus Scan** after download (Windows Defender `MpCmdRun.exe` or custom CLI scanner).
- **Named Schedules & Queues:** Per-queue concurrency, **per-queue speed limits**, `Daily` / `One-Time` / `Selected Days` timing, and **post-queue actions** (`PlaySound`, `ExitApp`, `LockScreen`, `Sleep`, `Hibernate`, `Shutdown`, `RunCommand`).
- **Themes, Accents & Languages:** Dark/Light mode, 6 accent colors, 10 languages (including Persian & Arabic RTL support), and an optional loopback-only **MCP / CLI HTTP server** (off by default, bearer-token protected).

---

## 🚀 Quick Start

### 1. Install (Recommended)
Download **`NovaDownloader-Setup.exe`** from the [latest release](https://github.com/devloverain/NovaDownloader/releases/latest) and run it (installs to `%LocalAppData%\Programs\NovaDownloader`, registers shortcuts, uninstaller, and browser native messaging host).

### 2. Build From Source
```powershell
# Build entire solution
dotnet build NovaDownloader.slnx -c Debug

# Run desktop app
dotnet run --project src/NovaDownloader.UI/NovaDownloader.UI.csproj

# Build single-file release installer (outputs releases\NovaDownloader-Setup.exe)
powershell -NoProfile -ExecutionPolicy Bypass -File build_release.ps1
```

### 3. Install / Reload Browser Extension (Chrome, Opera, Edge, Brave, Vivaldi)
1. Open `chrome://extensions` (`opera://extensions`, `edge://extensions`, `brave://extensions`).
2. Enable **Developer mode**.
3. Click **Load unpacked** and select:
   - Installed app: `%LocalAppData%\Programs\NovaDownloader\extension`
   - Or from source: `extension/`
4. If already installed, click **↻ Reload** after updating NovaDownloader.

### 4. Logs & AppData
- `%LocalAppData%\NovaDownloader\downloads.db` — SQLite (WAL) download database
- `%LocalAppData%\NovaDownloader\settings.json` — User preferences
- `%LocalAppData%\NovaDownloader\schedules.json` — Named queues & schedules
- `%LocalAppData%\NovaDownloader\Logs\native_host.log` — Browser native host IPC log
- `%LocalAppData%\NovaDownloader\Logs\ytdlp.log` — `yt-dlp` execution & retry diagnostics
