# Jellyfin Local Subs (Folder Scanner)

Small Jellyfin 12.x plugin that exposes subtitles stored in release-style local folders, like:

```text
The.Wire.S01.1080p.BluRay.x265-RARBG/
  The.Wire.S01E01.1080p.BluRay.x265-RARBG.mp4
  Subs/
    The.Wire.S01E01.1080p.BluRay.x265-RARBG/
      2_English.srt
      3_English.srt
```

Jellyfin's built-in external subtitle scanner does **not** look inside `Subs/` subfolders. This plugin registers as a subtitle provider (`ISubtitleProvider`) and returns matching local `.srt`/`.ass`/etc. files when Jellyfin searches for subtitles.

## Features

- Jellyfin **12.x / .NET 10** plugin (targets `Jellyfin.Controller` 12.4.0).
- Scans `Subs/` (configurable) next to the media file.
- Matches the common layout: `Subs/<video filename (no ext)>/<n>_<Language>.srt`.
- **Preview/test endpoint + config page** to verify detection for a folder *without running a library scan*.
- No external services, no downloads.

## Build

Requires .NET 10 SDK.

```bash
dotnet build -c Release
```

Output DLL:

```text
Jellyfin.Plugin.LocalSubs/bin/Release/net10.0/Jellyfin.Plugin.LocalSubs.dll
```

## Install via GitHub plugin repository (recommended)

1. Push this repo to GitHub (`jellyfin-subs`) as a public repo.
2. Replace `YOUR_GITHUB_USER` in `manifest.json` with your GitHub username.
3. Push the change, then create and push tag `v0.1.0.0`:
   ```bash
   git tag v0.1.0.0
   git push origin v0.1.0.0
   ```
   The `.github/workflows/release.yml` workflow verifies the zip MD5 checksum and publishes `dist/Jellyfin.Plugin.LocalSubs-0.1.0.0.zip` as a release asset.
4. In Jellyfin: **Dashboard → Plugins → Repositories → +**
   - Name: `Local Subs Folder Scanner`
   - URL: `https://raw.githubusercontent.com/YOUR_GITHUB_USER/jellyfin-subs/main/manifest.json`
5. Go to **Catalog → Subtitles**, install **Local Subs (Folder Scanner)**, and restart Jellyfin.

> Need to bump the version later? Update `build.yaml`, `dist/meta.json` (version + timestamp), and `manifest.json` (version + new MD5 of the rebuilt zip), then tag `vX.Y.Z.W`.

## Install (manual)

1. Build the DLL (or unzip `dist/Jellyfin.Plugin.LocalSubs-0.1.0.0.zip`).
2. Create a folder on your Jellyfin server:
   - Linux: `/var/lib/jellyfin/plugins/Local Subs Folder Scanner/`
   - Docker: `/config/plugins/Local Subs Folder Scanner/` (or your mapped config)
   - macOS: `~/.local/share/jellyfin/plugins/Local Subs Folder Scanner/`
3. Copy `Jellyfin.Plugin.LocalSubs.dll` into that folder.
4. Restart Jellyfin.
5. Confirm it appears in **Dashboard → Plugins**.

> Note: only the plugin DLL is needed (Jellyfin assemblies are provided by the server).

## Use

1. Open **Dashboard → Plugins → Local Subs (Folder Scanner)**.
2. Set subtitle folder names if needed (default: `Subs,Sub,Subtitles`).
3. Use **Preview matches** and paste a real server path (example: `/Volumes/bigboy2tb/series/The Wire/The.Wire.S01.1080p.BluRay.x265-RARBG`) to confirm detection.
4. In Jellyfin, use subtitle search for an episode/movie (or automatic subtitle provider selection, depending on your setup). The provider name is **Local Subs (Folder Scanner)**.

## Notes / limitations

- This is intentionally minimal. It supports the RARBG-style layout you showed and basic same-folder variants.
- Language detection is heuristic (e.g. `2_English.srt` -> English). Unknown names are still shown.
- The preview endpoint is admin-only (`RequiresElevation`).
- Tested layout target: `Subs/<exact media basename>/<number>_<Language>.srt`.

## Dev quick check

The key logic is in `Jellyfin.Plugin.LocalSubs/Providers/LocalSubsProvider.cs`. The preview API is `GET /LocalSubs/Preview?path=...` (admin auth).
