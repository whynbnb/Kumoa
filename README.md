# Kumoa

> Vibe-coded with DeepSeek V4.1 Flash 1214 / OpenCode / HITL

English | [简体中文](README.zh-CN.md)

**A calm home for your bookmarks**

Kumoa is a local-first, AI-assisted desktop bookmark manager built with **.NET 10 / C# 14 / Avalonia 12**. Import bookmarks from your browser, keep them organized in nested folders and tags, and optionally enrich them with summaries, tags and categories using any OpenAI-compatible model through Microsoft Agent Framework.

![Kumoa](docs/screenshots/main-light.png)

## Highlights

- Import Netscape HTML, Chromium / Firefox / generic JSON and CSV exports, with folder hierarchy, import tracking, diffs and undo.
- Add-link dialog can load page/GitHub details or preview an AI analysis before importing, with optional auto-focus of newly added or imported links (on by default).
- Link sync sources: track any user's starred repositories or user/org repositories, or parse content links from the HelloGitHub, 科技爱好者周刊 and 学习周刊 weekly repositories (with an optional GitHub-repositories-only filter and flat / by-year / by-month / by-issue virtual folder layouts, defaulting to one subfolder per issue); synced links merge into virtual folders and share existing bookmarks without duplicates; stage synced links separately without auto-merging, browse/filter and selectively merge them, and choose manual or interval-based automatic syncing per source.
- **Virtual folders**: a separate, visibly badged folder tree for reference-counted link sharing. Existing normal folders and tags can be converted into virtual folders; synced links always merge into virtual folders. Shared links survive deleting an external folder and only move to the trash when their last reference (minimum 1 per virtual folder membership) reaches zero. Virtual-only links are excluded from library totals and default AI analysis unless the virtual folder opts in via its context menu.
- Unlimited nested folders, tags with source tracking, favorites, archive, trash and manual drag sorting.
- Optional AI analysis via Microsoft Agent Framework (`AIAgent`) with multiple OpenAI-compatible providers, per-provider temperature, context budget and concurrency, analysis history and offline page snapshots.
- GitHub repository enrichment (stars, forks, language, license, topics, latest release / tag / commit, README) with DMCA handling: HTTP 451 skips the LLM, adds a `DMCA` tag and preserves all other tags.
- Link health checks, offline reader, full backup / restore, HTML / CSV / Markdown export, daily and manual snapshots, bulk cleanup.
- Cross-platform library sync through local / mounted folders or direct Samba (SMB) shares, using a version-marker file (sync version + checksum), automatic three-way merges and pre-sync safety snapshots.
- Manual link cleanup (never automatic): clean by sidebar category or per folder (including subfolders), quick mode with a rule-anomaly list, or a deep panel with rule categories/filtering, selectable styles/rules, live preview, tracking-parameter removal and GitHub repository-root normalization.
- HTTP / HTTPS / SOCKS5 proxy with a master switch, proxy-priority fallback routing (proxy-only / proxy-first / direct-first) and local / LAN bypass; API keys, GitHub token and proxy credentials are encrypted at rest with AES-256-GCM.
- Master-lock encrypted configuration backup: exports all miscellaneous settings (AI providers/keys, GitHub, proxy, folder/Samba sync) protected by a user-set master password using PBKDF2-HMAC-SHA256 + AES-256-GCM; importing requires the same password.
- Integrated title-bar header toolbar with native window controls (macOS traffic lights on the left, Windows / Linux controls on the right), drag / double-click maximize / Windows Snap support, and an option to switch to the system window bar.
- Clean Chinese / English interface with system / light / dark themes.

## Documentation

| | English | 简体中文 |
| --- | --- | --- |
| Guide: features, usage, build, architecture | [docs/en/guide.md](docs/en/guide.md) | [docs/zh-CN/guide.md](docs/zh-CN/guide.md) |
| Database and data policy | [docs/en/database.md](docs/en/database.md) | [docs/zh-CN/database.md](docs/zh-CN/database.md) |

## Quick start

Requires the .NET 10 SDK.

```bash
dotnet restore
dotnet run --project src/Kumoa
```

Build a self-contained macOS app bundle:

```bash
scripts/build-macos-app.sh
open dist/Kumoa.app
```

Run the tests:

```bash
dotnet test tests/Kumoa.Core.Tests/Kumoa.Core.Tests.csproj
```

## License

Kumoa is free software licensed under the **GNU General Public License v3.0 (GPL-3.0-only)**. See [`LICENSE`](LICENSE).

You may use, study, modify and redistribute Kumoa; if you distribute modified versions or derivative works, you must keep them under GPL v3 and provide the corresponding source code. The software is provided without warranty.
