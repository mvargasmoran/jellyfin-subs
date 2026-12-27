# Jellyfin Local Subs (Folder Scanner)

Small Jellyfin 12.x plugin that makes subtitles stored in release-style local folders visible to Jellyfin:

```text
The.Wire.S01.1080p.BluRay.x265-RARBG/
  The.Wire.S01E01.1080p.BluRay.x265-RARBG.mp4
  Subs/
    The.Wire.S01E01.1080p.BluRay.x265-RARBG/
      2_English.srt
      3_English.srt
```

Jellyfin's built-in external subtitle scanner does **not** look inside `Subs/` subfolders. This plugin does two things:

1. Registers an `ISubtitleProvider` (so it appears under **Subtitle downloaders** in library settings and in subtitle search).
2. Adds a one-click **Sync subtitles now** button that creates Jellyfin-compatible `.eng.srt` hardlinks next to each video and refreshes those items — no library scan needed, no extra disk space used.

## Features

- Jellyfin **12.x / .NET 10** plugin (built against `Jellyfin.Controller` 12.4.0, `targetAbi: 12.0.0.0`).
- Scans `Subs/` (configurable) next to the media file.
- Matches `Subs/<video filename (no ext)>/<n>_<Language>.srt`.
- **Preview matches** to verify detection for a folder *without running a library scan*.
- **Sync subtitles now** to attach subs immediately (hardlinks with copy fallback + per-item metadata refresh).
- No external services, no downloads.

## Build

Requires .NET 10 SDK.

```bash
cd Jellyfin.Plugin.LocalSubs
dotnet build -c Release
```

Output DLL:

```text
Jellyfin.Plugin.LocalSubs/bin/Release/net10.0/Jellyfin.Plugin.LocalSubs.dll
```

## Install via GitHub plugin repository (recommended)

1. In Jellyfin: **Dashboard → Plugins → Repositories → +**
   - Name: `Local Subs Folder Scanner`
   - URL: `https://raw.githubusercontent.com/mvargasmoran/jellyfin-subs/main/manifest.json`
2. Go to **Plugins → Catalog → Subtitles**, install **Local Subs (Folder Scanner)**, and restart Jellyfin.
3. Open **Plugins → Local Subs (Folder Scanner) → Settings**.

> To release a new version: update `version` in `build.yaml` and `Jellyfin.Plugin.LocalSubs.csproj`, rebuild, repackage `dist/meta.json` + DLL into `dist/Jellyfin.Plugin.LocalSubs-<version>.zip`, update `manifest.json` (new version, URL, MD5), update the zip filename in `.github/workflows/release.yml`, then tag `v<version>` and push.

## Install (manual)

1. Build the DLL (or unzip `dist/Jellyfin.Plugin.LocalSubs-0.2.0.0.zip`).
2. Create a folder on your Jellyfin server:
   - Linux: `/var/lib/jellyfin/plugins/Local Subs Folder Scanner/`
   - Docker: `/config/plugins/Local Subs Folder Scanner/` (or your mapped config)
   - macOS: `~/.local/share/jellyfin/plugins/Local Subs Folder Scanner/`
3. Copy `Jellyfin.Plugin.LocalSubs.dll` into that folder.
4. Restart Jellyfin.

> Note: only the plugin DLL is needed (Jellyfin assemblies are provided by the server).

## Use

1. Open **Dashboard → Plugins → Local Subs (Folder Scanner) → Settings**.
2. Set subtitle folder names if needed (default: `Subs,Sub,Subtitles`).
3. Paste a season/movie folder path (example: `/Volumes/bigboy2tb/series/The Wire/The.Wire.S01.1080p.BluRay.x265-RARBG`) and click **Preview matches** to confirm detection.
4. Click **Sync subtitles now**. This creates hardlinks like `The.Wire.S01E01...eng.srt` next to each video and refreshes those episodes in Jellyfin. Open an episode — the English subtitle track is now available immediately.
5. Alternatively, the plugin is also listed as **Local Subs (Folder Scanner)** under subtitle search / library **Subtitle downloaders** (e.g. for the **Download missing subtitles** task).

## Notes / limitations

- Focused on the RARBG-style layout (`Subs/<exact media basename>/<number>_<Language>.srt`) plus basic same-folder variants.
- Language detection is heuristic (`2_English.srt` -> `eng`); unknown names default to `eng`.
- When multiple files map to the same language for one episode, the first (lowest number) is chosen; others are reported as skipped.
- The preview and sync endpoints are admin-only (`RequiresElevation`).
- Hardlinks require the source and target to be on the same filesystem; otherwise the plugin falls back to copying the file.

## API

- `GET /LocalSubs/Preview?path=...` — inspect detected videos, subtitle folders, and matches.
- `POST /LocalSubs/Sync` with `{ "path": "..." }` — create subtitle links and refresh items.

Key logic: `Jellyfin.Plugin.LocalSubs/Providers/LocalSubsProvider.cs` and `Jellyfin.Plugin.LocalSubs/Api/LocalSubsController.cs`.
