# Architecture

How Watchly's seven apps fit together, as of version 2.6.0. The same story for everyone is on the
[website](https://sammyzi.github.io/Watchly/tech.html) (`landing-site/tech.html`): change both together.

Two parts have documents of their own:

- [The streaming engine and its cache](rolling-cache-architecture.md)
- [The watch party](watch-party.md)

## The whole picture

Seven apps come from three codebases. Each family shares one core, so a fix there reaches every app
above it. The apps talk straight to each service, with no Watchly server in between.

```mermaid
flowchart TB
  subgraph android [Android]
    phone["Phone<br/>mobile/app"] --> core["tv/core<br/>Kotlin: engine, players, addons,<br/>accounts, storage, theme"]
    atv["Android TV<br/>tv/app"] --> core
  end
  subgraph desktop [Desktop]
    win["Windows, WPF<br/>windows/Watchly"] --> cs["windows/Watchly/Core and Engine<br/>C#: compiled into both apps"]
    unix["Mac and Linux, Avalonia<br/>linux/Watchly"] --> cs
  end
  subgraph web [Web TV]
    lg["LG<br/>webtv/lg"] --> js["webtv/app and webtv/service<br/>JavaScript: one web app,<br/>one Node.js streaming service"]
    samsung["Samsung<br/>webtv/samsung"] --> js
  end
  core --> net((Internet))
  cs --> net
  js --> net
  net --> added["What the viewer adds<br/>addons, debrid, media servers, peers"]
  net --> meta["Titles and artwork<br/>Cinemeta, TMDB, TVmaze, Kitsu,<br/>AniList, Wikipedia"]
  net --> subs["Subtitles and intros<br/>OpenSubtitles addon, SubDL,<br/>IntroDB, TheIntroDB"]
  net --> accounts["Linked accounts<br/>Stremio, Nuvio, Simkl, MDBList,<br/>AniList, TorBox"]
  net --> own["Watchly's own: party/<br/>Cloudflare Worker for watch parties<br/>and the daily count"]
```

Only `party/` is run by this project. Party messages reach it sealed, and the daily count holds no
titles, IDs or IP addresses.

## Where things are

| Folder | What |
|---|---|
| `tv/core/` | What the phone and Android TV share: engine, players, addon client, account sync, metadata, store, theme |
| `tv/app/`, `mobile/app/` | The two Android interfaces: remote control, and touch |
| `windows/Watchly/Core/`, `Engine/` | What all three desktop apps share. No WPF in here: Linux and the Mac compile the same files |
| `windows/Watchly/Views/` | The Windows interface (WPF) |
| `linux/Watchly/` | The Linux and Mac interface (Avalonia). `Platform/` replaces the few Windows-only pieces |
| `macos/` | Packs `linux/Watchly`, published for Apple Silicon or Intel, into `Watchly.app`. Needs no Mac |
| `webtv/app/` | The LG and Samsung app: plain JavaScript, no framework |
| `webtv/service/` | Its streaming service, which runs on the TV |
| `webtv/lg/`, `webtv/samsung/` | What is each TV's own: its manifest and how the service starts |
| `party/` | The watch party relay and the daily count (Cloudflare Worker) |
| `landing-site/` | The website: static HTML and CSS |

## The stack

| | Android phone and TV | Windows, Mac and Linux | LG and Samsung |
|---|---|---|---|
| Language | Kotlin 2.4, a little C | C# on .NET 8, shipped inside the app | JavaScript, HTML, CSS |
| Interface | Jetpack Compose | WPF on Windows, Avalonia 11 on Mac and Linux | One web app, with its own remote control navigation (`tv.js`) |
| Player | Media3 1.9 with the Jellyfin FFmpeg audio decoders; libVLC 3.6 as the fallback | libVLC 3 through LibVLCSharp | HTML5 video on LG, AVPlay on Samsung |
| Peer-to-peer | libtorrent 2.1 through libtorrent4j, [patched](../tv/core/libtorrent) on ARM; Nuvio Engine as an option on the phone | MonoTorrent 3 with our own `BlockRequester` and `FilmServer` | torrent-stream with our own edits (`patch.js`), IPv6 and encryption |
| Network | OkHttp 5; Coil 3 for pictures | HttpClient, with Cloudflare DNS over HTTPS as a backup | The TV's browser engine |
| Settings and history | SharedPreferences | Files in the user's app data folder | localStorage |
| Sign-ins | AES-GCM, key in the Android Keystore | DPAPI on Windows; AES-GCM on Mac and Linux, key file readable by the user alone | localStorage, no extra encryption |
| Oldest system | Android 7 | Windows 10, macOS 12, 64-bit Linux with Ubuntu 22.04's glibc | 2020 models |
| Ships as | APK per processor type | Inno Setup installer, `.app` in a zip, AppImage | `.ipk`, `.wgt` |

## From Play to picture

Watchly ships no sources, so a film starts with a question to the addons the viewer added.

```mermaid
flowchart TB
  play[Play] --> ask["Addons asked at once<br/>Stremio addon protocol"]
  ask --> sort["Streams sorted; ones the device<br/>can't play smoothly are marked"]
  sort --> kind{What kind?}
  kind -->|a link| https["Debrid, TorBox or<br/>the viewer's own server"]
  https -->|HTTPS| player[Player]
  kind -->|peer-to-peer| engine["Engine<br/>asks peers for what plays next"]
  engine --> disk["Pieces on the device"]
  disk --> server["Film server<br/>on 127.0.0.1"]
  server --> player
  player -.->|where it reads now| engine
```

The film server is the heart of it, and every family has one: `LocalFileServer.kt`, `FilmServer.cs`,
`webtv/service/server.js`. The player opens the film as an ordinary web video. A read for a part that
hasn't arrived waits, and each read tells the engine what to fetch next.

With a TorBox key, a peer-to-peer stream TorBox already holds is played over HTTPS instead. Anything it
can't do falls back to the peers.

## The watch party

Everyone streams their own copy. Only short, sealed messages go between them.

```mermaid
sequenceDiagram
  participant L as Leader
  participant R as Relay (Cloudflare)
  participant G as Guest
  Note over L: Makes a code, K7Q2-M9XD
  Note over L,G: Code, SHA-256 100,000 times: a room id and a key
  L->>R: Joins the room by its id
  L-->>G: Sends the code, in any chat app
  G->>R: Joins the same room
  L->>R: "Playing, at 41:07", sealed with AES-GCM
  R->>G: Passed on. The relay has no key
  Note over G: Adjusts its speed by up to 8%, or jumps
```

## The daily count

On days it is opened, each app posts its name and version to `/ping`, and whether this is the device's
first day this month or ever. The Worker takes the country from the connection and adds one to the day's and
the hour's total in a D1 database. There is no row per device. Settings turns it off.

## A release

```mermaid
flowchart LR
  src["Source on GitHub"] --> build["Builds and tests on one PC<br/>Gradle, .NET, esbuild, Docker"]
  build --> rel["GitHub release<br/>a file for every device"]
  rel --> site["Website: links to each file"]
  rel --> apps["Apps: ask for the latest release<br/>and look for their own file"]
```

Each app finds an update by its file's name, so a release needs all of them:

| App | File | Built by |
|---|---|---|
| Phone, Android TV | `Watchly-phone-v…apk`, `Watchly-tv-v…apk` | Gradle |
| Windows | `Watchly-windows-v…-x64-setup.exe` | `windows/build-installer.ps1` |
| Mac | `Beta-Watchly-mac-v…-arm64.zip`, `Beta-Watchly-intel-mac-v…-x64.zip` | `macos/build-app.py`, and again with `x64` |
| Linux | `Beta-Watchly-linux-v…-x86_64.AppImage` | `linux/build-appimage.sh` |
| LG, Samsung | `Beta-Watchly-lg-v….ipk`, `Beta-Watchly-samsung-v….wgt` | `node build.mjs ipk v…` in `webtv/` |

`Beta-` may come first or not: the Mac, Linux, LG and Samsung apps find their file either way.

API keys come from `mobile/.env` at build time. They are never committed, and an app built without them
leaves those features out.

## Third-party software

Every library, its licence, and the online services are in
[THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md).
