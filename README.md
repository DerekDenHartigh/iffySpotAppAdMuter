# Spotify Ad Muter (Windows)

A tiny system-tray app that mutes the Spotify desktop client while an ad plays and
unmutes it as soon as a song (or podcast episode) starts. No dependencies beyond the
.NET 8 Desktop Runtime. It doesn't log in to Spotify, call any API, or change Spotify itself.

## How it works

- **Detection:** Spotify sets its window title to `Artist - Song` during music, and
  to `Advertisement`, an advertiser's name, or `Spotify` / `Spotify Free` during ads
  and pauses. The app reads that title (even when Spotify is minimized or hidden in the
  tray). A WinEvent hook means it reacts the instant the title changes, and a 250 ms
  timer backs it up.
  - Title contains ` - ` → song → unmute
  - `Advertisement` or any other title → ad → mute
  - `Spotify` / `Spotify Free` / `Spotify Premium` → paused, *unless* Spotify is actually
    producing sound (checked with the audio peak meter), which means it's an ad → mute
- **Muting:** it uses the Windows Core Audio per-app session mute, the same switch as
  muting Spotify in the Volume Mixer. Other apps and your system volume aren't touched.
- It only unmutes what it muted. If you muted Spotify yourself, it leaves it muted.
- When you exit the app, it unmutes Spotify if it was the one that muted it.

## Why a tray app and not a Windows Service

A true Windows Service runs in session 0. From there it can't see your desktop windows
or your audio sessions, so it can't detect or mute Spotify. A per-user app that starts at
logon is the standard approach for this. Tick **Start with Windows** in the tray menu to
register it under `HKCU\...\CurrentVersion\Run`.

## Build

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o ..\publish
```

This produces `publish\SpotifyAdMuter.exe` (about 200 KB, needs the .NET 8 Desktop Runtime).
For a fully standalone exe, use `--self-contained true` (about 150 MB).

The included `nuget.config` limits package restore to nuget.org.

## Install

1. Copy `SpotifyAdMuter.exe` somewhere permanent, for example `%LOCALAPPDATA%\Programs\SpotifyAdMuter\`.
2. Run it. A round speaker icon appears in the tray:
   - green = song playing, red with an X = ad muted, gray = paused, not running, or disabled.
3. Right-click it and tick **Start with Windows**.

Tray menu: current status, **Mute ads** (on/off toggle), **Start with Windows**, **Open log**, **Exit**.

## Troubleshooting

```powershell
.\SpotifyAdMuter.exe --diagnose | Out-String
```

This prints the Spotify windows and titles the app sees, how it classifies the current
title, and Spotify's audio sessions with their mute state and peak level. Add
`--mute-test` to mute Spotify for 1.5 seconds and then unmute it.

The log is at `%LOCALAPPDATA%\SpotifyAdMuter\SpotifyAdMuter.log`. It records every title
change and every mute and unmute. If an ad slips through, its title will be in the log.
Add that title to `AdTitles` in `AdMuter.cs`.

## Known limits

- It depends on how Spotify titles its window. If Spotify changes that, the rules in
  `TitleClassifier` need updating.
- Local files without artist metadata show a title with no ` - `, so they'll be treated as ads.
- Only the Spotify desktop app is supported, not the web player in a browser.
# iffySpotAppAdMuter
