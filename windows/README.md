# Watchly for Windows

The phone app as a native Windows desktop app, in the look the phone and the TV share — same screens, same
catalogue, plus a download manager. Like the phone and the TV it ships with no sources
(see the [disclaimer](../README.md#disclaimer)):
streams and subtitles come from the Stremio-protocol addons you add under Settings → Addons, or from a
link you paste into Search → Streams. A torrent stream goes to the torrent engine; a link plays as it is.
Addon catalogues become home rows and are searched too. An addon site's Install button (`stremio://`)
opens in Watchly when the installer's "Open addon Install links" box is ticked (offered only when
Stremio doesn't already own those links). Settings → Account signs in to Stremio by its link code,
with a QR for approving on a phone, and to Nuvio by its email and password, sent only to Nuvio, with a
choice of Nuvio profile; the library, Continue Watching and My List then stay in step, and each
account's addons can be imported.

| Part | Library |
|---|---|
| App / UI | .NET 8 + WPF |
| Player | [LibVLCSharp](https://code.videolan.org/videolan/LibVLCSharp) (VideoLAN's official libVLC binding) — every format VLC plays: HEVC, 10-bit, AV1, EAC3, AC-3, DTS, TrueHD, MKV, AVI; all audio tracks and subtitle formats, GPU decoding |
| Torrents | [MonoTorrent](https://github.com/alanmcgovern/monotorrent) — streaming (serves the file over a loopback HTTP server with range support, fetching around wherever the player reads) and downloading, one engine for both |
| Titles, streams, subtitles | Plain HTTP: Cinemeta, TMDB, your own addons ([Stremio addon protocol](https://github.com/Stremio/stremio-addon-sdk/blob/master/docs/protocol.md)), SubDL, IntroDB |

## Build and run

Needs the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```bash
dotnet run --project windows/Watchly
```

A distributable folder (runs on any Windows 10/11 x64 PC, no .NET install needed):

```bash
dotnet publish windows/Watchly -c Release -r win-x64 --self-contained -o windows/dist
```

`windows/dist` is a single `Watchly.exe` (~270 MB): the .NET runtime, WPF and
libVLC with its codecs are all inside. VLC can only load codecs from disk, so the
first launch of each build unpacks everything (~250 MB, a few seconds) to
`%TEMP%\.net\Watchly\` and runs from there; later launches start straight away.
Each build unpacks to a folder of its own, so the first launch after every
publish is the slow one — unpacking, Defender scanning the new files, and libVLC
building its plugin cache. At startup the app deletes earlier builds' folders
(≈240 MB each), skipping any whose build is still running.
Publish doesn't clear old files, so delete `windows/dist` before re-publishing,
and close the app first — a running `Watchly.exe` can't be overwritten.

### Installer

```powershell
powershell -ExecutionPolicy Bypass -File windows/build-installer.ps1
```

Publishes `windows/dist`, then builds `windows/installer/Output/Watchly-Setup-<version>-x64.exe`
with [Inno Setup 6](https://jrsoftware.org/isdl.php) from `windows/installer/Watchly.iss`:
installs for the current Windows account (no administrator prompt; everyone, if chosen),
a Start menu entry and an optional desktop shortcut, and closes a running Watchly
before replacing it. Uninstall from Settings → Apps: it removes the app and what it
unpacked to `%TEMP%\.net\Watchly`, then asks before deleting profiles, history and
settings (`%APPDATA%\Watchly`, `%LOCALAPPDATA%\Watchly`). Downloaded videos stay.

### Signing — the "Unknown publisher" / SmartScreen warning

Windows warns about any exe or installer without an Authenticode signature from a
certificate it trusts. Only a real code-signing certificate makes the warning go away
on other PCs — a self-signed one doesn't:

| Option | Roughly | Notes |
|---|---|---|
| [Azure Trusted Signing](https://learn.microsoft.com/azure/trusted-signing/) | ~$10/month | Cheapest; needs identity validation (individuals in some countries, else an organisation). |
| OV code-signing certificate (Sectigo, SSL.com, DigiCert…) | ~$200–400/year | Ships on a hardware token or cloud HSM; SmartScreen trust builds up over downloads. |
| EV code-signing certificate | ~$300–600/year | Organisations only; on a hardware token. |

With a certificate, set it before running the build and both the exe and the
installer (and its uninstaller) are signed and timestamped:

```powershell
$env:WATCHLY_SIGN_PFX = 'C:\path\cert.pfx'; $env:WATCHLY_SIGN_PASSWORD = '…'   # a .pfx file
$env:WATCHLY_SIGN_THUMBPRINT = 'AB12…'                                         # or one in the certificate store / on a token
```

`signtool.exe` comes from the Windows SDK.

Online subtitles come from the subtitle addons you add; SubDL's join in once a SubDL key is
pasted into Settings → Subtitles, as on the phone and TV. It is kept encrypted with Windows'
DPAPI in `%APPDATA%\Watchly\secrets.bin`, and the addons' links (which can carry a debrid key)
likewise in `%APPDATA%\Watchly\addons.bin`. A key in `mobile/.env` (`SUBDL_KEY` or
`EXPO_PUBLIC_SUBDL_KEY`) at build time still works as a fallback.

Picked for you, age ratings, cast pages and film collections need a TMDB key: `TMDB_KEY` in
`mobile/.env` at build time, embedded in the app's metadata and never committed. Without it they are
left out. Watch orders read `tv/core`'s `watch-orders.json`, the file the phone and TV use, and the
IMDb charts need no key.

### Self-check

```bash
windows/Watchly/bin/Debug/net8.0-windows/win-x64/Watchly.exe --smoke
```

Runs the old Expo phone app's `src/lib/*.test.ts` cases (ported) against the C# code, then builds
and lays out every screen offscreen. Exit code 0 = pass; details in
`%TEMP%\watchly-smoke.log`. No window opens and no torrent is touched.

## How it maps to the phone app

The C# was ported from the retired React Native / Expo phone app; its `src/` is gone
from the repo now (see git history before the Expo removal), and the comments that
name `src/...` files point there.

| Phone (`src/`) | Windows (`windows/Watchly/`) |
|---|---|
| `App.tsx` (shell, tabs, open → pick file → play) | `MainWindow.xaml.cs` |
| `theme.ts` | `Theme/Dark.xaml`, `Theme/Light.xaml`, `Theme/Styles.xaml` |
| `components/Icon.tsx` (Feather) | `Controls/Icon.cs` |
| `screens/HomeScreen.tsx` | `Views/HomeView.cs` |
| `screens/SearchScreen.tsx` | `Views/SearchView.cs` |
| `screens/DetailScreen.tsx` | `Views/DetailView.cs` |
| `screens/CatalogScreen.tsx` | `Views/CatalogView.cs` |
| Added since, from the Kotlin phone app: Watch orders, Top on IMDb, actor pages | `Views/WatchOrderView.cs`, `Core/WatchOrders.cs` |
| `screens/HistoryScreen.tsx` + `HistoryRow.tsx` | `Views/LibraryView.cs` |
| `screens/DownloadsScreen.tsx` + `hooks/useDownloads.ts` | `Views/DownloadsView.xaml` + `Engine/Downloads.cs` |
| `screens/FilesScreen.tsx` | `Views/FilesView.cs` |
| `screens/PlayerScreen.tsx` + `modules/vlc-player` | `Views/PlayerView.cs` |
| `screens/SettingsScreen.tsx` | `Views/SettingsView.cs` |
| `hooks/useTorrent.ts` + `modules/torrent-stream` | `Engine/TorrentEngine.cs` |
| `lib/search.ts`, `meta.ts`, `pick.ts`, `title.ts`, `magnet.ts`, `format.ts`, `net.ts` | `Core/Search.cs`, `Meta.cs`, `Pick.cs`, `TitleText.cs`, `Format.cs`, `Net.cs` |
| `lib/history.ts`, `saved.ts`, `settings.ts`, `watched.ts`, `searches.ts`, `downloadJob.ts` | `Core/Library.cs`, `Engine/Downloads.cs` |
| AsyncStorage | `Core/Store.cs` — JSON files in `%APPDATA%\Watchly` |

## Downloads

- Start from a title page (Play's download button, *Download season*), a search
  result, the file list, a Library row, the player's *Save*, or paste a magnet /
  pick a `.torrent` on the Downloads tab (downloads every file in it).
- Jobs run side by side, survive restarts (fast resume), pause/resume, and each
  file in a pack can be skipped or put back while it runs.
- Files land in `Downloads\Watchly\<title>` (changeable in Settings);
  unfinished files carry a `.!mt` suffix until complete.
- Settings: download/upload speed limits, keep seeding when done.

## Player

- Streams fetch only the next five minutes past the playhead (*Next 5 min*), or
  switch to *Whole file* to fetch everything; the choice is remembered. The
  seek bar shows what is already on disk as a white strip, gaps included.
- *Change stream* (the layers button by More): the title's other releases with
  quality chips, each row as the title page shows it; one picked opens from the
  same spot. It is there from Continue Watching too: with no title page open, the
  title is looked up by the IMDb id the history entry kept.
- A film closed part-way keeps its start in the stream cache (`Engine/StartKits.cs`):
  its header, index and the stretch about its spot, the rest of the sparse file
  freed and MonoTorrent's fast-resume rewritten to own just that, so it opens again
  at once. Kept starts go after 14 days unplayed or past 1 GB; see
  [the architecture doc](../docs/rolling-cache-architecture.md#9-windows-mac-and-linux).
- *Mini player* (P): a borderless, always-on-top window in a corner of the
  screen, shaped like the video. Drag the picture to move it; hover for
  play/pause, back to the full player, and close.
- Stats panel (ⓘ next to the swarm pill, or I): a graph of download speed
  against the video's own bitrate, then the swarm (seeders, leechers,
  connections, up/down, pieces), codecs, resolution, frame rate, lost frames and
  audio buffers, and libVLC's bitrates. It stays up with the controls hidden and
  shrinks to fit between the top bar and the seek bar.
- Picture modes (best fit, stretch, crop, 16:9, 4:3, original) are applied once
  libVLC's video output exists and only when they change, and Stretch/Crop are
  re-applied after a resize. Setting them while the output was still being
  created crashed libVLC natively on some files.

## Watch party

The player's party button starts a room and copies its invite; the panel holds the link, chat,
reactions (Fluent Emoji, in colour) and who's there. A `watchly://party` link, registered by the
installer, opens a join screen laid out like the title page: **Join the party** on the leader's
torrent, or **Pick my own source**. After leaving, a bar offers Rejoin (or Reopen for the leader).
`Core/Party.cs` and `Core/PartyDriver.cs` are the C# port of the phone's; see
[the watch party doc](../docs/watch-party.md). The relay's address is `PARTY_URL` in `mobile/.env`,
baked in at build time. A worktree has no `.env` of its own, so copy it in before building.

## Incoming connections

Peers can only connect to you through an open port. The engine listens on a
fixed port, **51413** (peers over TCP on IPv4 and IPv6, DHT over UDP on IPv4), and asks the router to
forward it over UPnP/NAT-PMP. With UPnP on in the router nothing needs setting
up; otherwise forward 51413 (TCP/UDP) to this PC by hand. If another program
already holds 51413 the app falls back to a random port and says so in the log.
The phone (6882) and TV (6881) builds use ports of their own, so all three can
take incoming peers on one network.

## Desktop differences from the phone

- Keyboard: Space/K play-pause, ←/→ skip 10 s, ↑/↓ volume, M mute, F / double-click
  fullscreen, P mini player, I stats, N next episode, Esc back. Mouse back button
  and Esc close pages.
- The brightness rail is a volume rail; the wheel over the video changes volume.
- Shelves page with arrow buttons on hover (Shift+wheel scrolls them).
- Drop a `.torrent` file or a magnet link anywhere on the window, or pass one on
  the command line (`Watchly.exe "magnet:?..."`), for the stream / download picker.
- Casting and "Open in" another app are phone-only.
- The first run shows a Windows Firewall prompt: allow it, or peers cannot
  connect in and torrents are slower.
- Cast photos on title pages come from Wikipedia (Cinemeta has names only), used
  only when the page describes the person as a performer; otherwise initials.
