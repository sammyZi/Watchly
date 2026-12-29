# Watchly — phone

A media player for Android phones. It plays films and series from the
[Stremio-compatible addons](https://github.com/Stremio/stremio-addon-sdk/blob/master/docs/protocol.md),
debrid service or media server you add yourself, and ships with no sources of
its own (see the [disclaimer](../README.md#disclaimer)). Native
Kotlin + Jetpack Compose, with the TV app's look: the dark Ink palette, hero art
under scrims, title logos, the facts row, the player's loading screen and its
"You're watching" pause card.

Browse a catalogue, open a title, pick a stream from your addons, watch it.
Links and files shared in from other apps open in the same player.

The repo holds two more apps, each with its own README:

| App | Where | Engine |
|---|---|---|
| Phone (Android) | `mobile/app/` + [`tv/core`](../tv/README.md) | Kotlin + Compose; libtorrent4j + Media3 / libVLC |
| Television (Android TV) | [`tv/`](../tv/README.md) | Kotlin + Compose; libtorrent4j + Media3 / libVLC |
| Windows desktop | [`windows/`](../windows/README.md) | MonoTorrent + LibVLCSharp (.NET 8, WPF) |

The phone and the TV build against one shared module, `tv/core` (package
`com.torrentviewer.core`): the streaming engine, the Media3 and libVLC players,
the addon client, Cinemeta metadata, the store and the theme. `mobile/settings.gradle.kts`
includes it from `../tv/core`, so a fix there reaches both apps.

## Build

```bash
cd mobile && ./gradlew compileDebugKotlin
```

```bash
cd mobile && ./gradlew installRelease
```

Put a free [subdl.com](https://subdl.com) key in `mobile/.env`
(`SUBDL_KEY=…`; the Expo name `EXPO_PUBLIC_SUBDL_KEY` works too) for online
subtitle search, and a free [TMDB](https://www.themoviedb.org) key (`TMDB_KEY=…`)
for suggestions, age ratings, cast pages and film collections; they go into
`BuildConfig` and never into git. `PARTY_URL=…` is the watch party relay (see
[docs/watch-party.md](../docs/watch-party.md#running-your-own-relay)). Without them those features are left out, and
everything else needs no key.

- **Release** is `com.torrentviewer.app`, signed with the Expo build's debug
  keystore, so it installs over the Expo app in place. On first launch the old
  AsyncStorage database is imported once: history and resume points, My List
  and likes, searches, intro marks, settings, and a download in flight.
- **Debug** is `com.torrentviewer.app.next`, **Watchly Next**: it installs
  beside the release with a library of its own.
- One APK per ABI (libtorrent and libVLC are large): arm64-v8a, armeabi-v7a, x86.
- Incoming peers on **6882**, as before — the TV takes 6881 and Windows 51413,
  since a router forwards a port to one device.

## Layout

`mobile/app/src/main/java/com/torrentviewer/mobile/`:

| File | What |
| --- | --- |
| `MainActivity.kt` | Engine and session (`Services`), picture-in-picture hooks (`Pip`). |
| `FilmSplash.kt` | The opening titles: a film reel unrolling a red strip with the name along it, in Anton. |
| `App.kt` | Shell: frosted tabs along the bottom upright, the TV's rail when turned; pages stacked over them; profiles; "Opening…"; the file chooser; the theme change spreading from the touch. |
| `Ui.kt` | Touch primitives in the TV's look: press-to-dip, buttons, chips, frosted bars and bottom sheets, poster and landscape cards. |
| `Home.kt` | Swiped billboard, Continue Watching, New Episodes, My List, Picked for you, the charts, genre shelves, See all. |
| `ForYou.kt` | Picked for you's cards, the ranked chart rows, and the Top on IMDb page. |
| `WatchOrder.kt` | Watch order banners, the franchise rail on a film's page, and the order pages. |
| `TmdbUi.kt` | The kids block by rating, cast with photos, More like this, and actor pages. |
| `Pages.kt` | Shelf grid with sorts, search (titles or releases), library, settings, profiles. |
| `Detail.kt` | Title page: logo over the backdrop, Play, My List, like, trailer, reviews, download; seasons and episodes; sources. |
| `Player.kt` | The touch player. |
| `MediaCard.kt` | The playback card in the shade and on the lock screen, and a headset's buttons. |
| `Downloads.kt`, `DownloadsPage.kt` | The download engine, its foreground service, and the Downloads tab. |
| `Cast.kt` | Google Cast, and handing a stream to another app. |
| `Remote.kt` | The phone as the remote for Watchly on a TV. |

## Features

**Browsing.** Popularity shelves from Cinemeta; a swiped hero that takes turns
between your suggestions and each genre you chose; anime from Kitsu; See all with
Popular, Top rated, Newest and A–Z; title search with recent queries and film,
genre, year and IMDb rating filters, or a search of your addons' streams; My List
and likes; a New Episodes shelf for followed series; trailers open in YouTube;
reviews link to IMDb, Rotten Tomatoes, Metacritic and Letterboxd.
Profiles, with PINs — asked for only when the phone cannot tell who is watching.

**Suggestions.** Picked for you and Because you watched come from TMDB's
recommendations for your last four played or saved titles (`planForYou`): what
several of them suggest leads, nothing you've played or saved appears, and nothing
under 6 on IMDb. With no key, or nothing played, shelves by genre take their place.

**Top on IMDb.** Cinemeta has no list by rating, so `Meta.topRated` reads the 300
most popular of a genre and ranks those by IMDb score; being popular is what rules
out a 9.8 from forty votes. The Home charts mix every genre you chose, each with
its share of the places (`mixTop`), and See all opens the full page.

**Watch orders.** 67 franchises kept by hand in `watch-orders.json`, shared with
the TV and Windows, in release or story order, and any other film's TMDB collection
in release order, on the page of every film in one. Title pages add the franchise, the age rating, TMDB's cast with
actor pages, and More like this. A kids profile stops at titles rated above PG.
Without a key, cast photos come from Wikipedia (freely licensed images, performers
only).

**The player.** The TV's loading screen (backdrop, logo, a ring that fills) and
its "You're watching" card when paused; Up Next over the last 30 seconds, with
the next file in the pack or the show's next episode found online. Double-tap
the sides to skip (taps add up), swipe sideways to seek (a short swipe moves
seconds, a long one minutes), hold for 2×, brightness from the slider on the
left of the controls or a swipe down the left edge (volume stays with the
phone's own keys), lock the screen. Audio and subtitle tracks
side by side, subtitles from your subtitle addons and SubDL, subtitle delay; speed and picture fit, remembered
between videos; skip intro (timings from IntroDB and TheIntroDB); **Change stream** in the
top bar, the title's other releases with quality chips, each picked one playing from the
same spot; under More, picture fit, the sleep timer (15/30/60 minutes or the end of the
episode), download ahead, stats for nerds and "Open in another player", which offers
every app on the phone that plays video, at the same position; picture-in-picture from
the Mini player button only, Home pausing the film; a playback card in the notification
shade and on the lock screen (play/pause, the scrubber, next episode) that headset buttons
reach too. Media3 first, with libVLC taking over by itself for a file Media3 cannot play.

**Instant resume.** A film stopped part-way keeps its start on the phone: the header,
the index at the end and about a minute either side of where it was left, the rest of the
file freed (`StartKits` in `tv/core`; see
[docs/rolling-cache-architecture.md](../docs/rolling-cache-architecture.md#kept-starts-startkits)).
Played again, from Continue Watching or anywhere, its first picture comes in about a second,
even after the app was closed. Kept starts go after 14 days unplayed or past 1 GB in all.

**Look.** Poppins throughout, a floating glass dock for the tabs after OpenTune's — its accent lens
stretching to the tab you pick, shrinking to its icons while a page scrolls down, out of the way on a
title's page — frosted glass for the top bars and the sheets (Haze), switching light and dark spreading out from where the screen was touched, and
opening titles with a film reel unrolling the name.

**Google Cast.** The Cast button in the player hands the stream to a Chromecast
or Cast TV: the engine serves it to the network as well as to itself, the
default media receiver plays it, and the phone becomes the remote. Ending the
session picks the film up on the phone where the TV left it.

**TV remote.** Settings → TV remote makes the phone a remote for Watchly on an Android, LG or Samsung TV:
arrows, OK and Back, Home and Search, the film's own play and seek, the volume, and the
phone's keyboard for whatever box the TV has open. It lists the TVs with Watchly open on the
network: pick one and type the four digits it shows, or scan the code in the TV's Settings →
Phone remote with the scanner on the same page. The two talk over the home network, sealed with the key pairing gave them
(`RemoteLink.kt` and `RemoteAsk.kt` in `tv/core`), and only while Watchly is on screen on the TV.

**Watch party.** The player's party button opens a room and shares its link; anyone with it
joins from a phone, TV or PC, on the leader's torrent or a release of their own. The leader's
play, pause, jumps and speed reach everyone; a guest's own pause is just theirs or asked of the
leader. Chat, reactions, who's there and who's loading are in the party panel, with Rejoin after
leaving. Links open in a join screen laid out like the title page (`PartyJoin.kt`). The shared
logic is `tv/core`'s `Party.kt` and `PartyDriver.kt`; see [docs/watch-party.md](../docs/watch-party.md).

**TorBox.** Paste a [torbox.app](https://torbox.app) API key in Settings and
streams TorBox already has cached say **Instant** in the sources list and play
from its servers over HTTPS — no peers to wait for, seek anywhere, and Cast and
"open in another app" get the same link. Anything not cached streams from the
swarm as before. The key is encrypted on the phone, like the SubDL key. Downloads
still use the swarm.

**Downloads.** A Download button on films, on episodes, on whole seasons and on
every stream. A libtorrent session of its own, a foreground service with a
progress notification, Wi-Fi only (a waiting download can be let through on
mobile data), and the SD card's app folder. Finished videos go to
Movies/Watchly and play from the Downloads tab, resuming like any stream.

**Settings.** Storage for one film, buffer, player, trackers, home genres,
preferred audio and subtitle languages, subtitle size, colour and box, downloads
and storage, backup and restore (one JSON file, the Expo build's format).
