# Streaming a torrent with a bounded cache — how the apps do it

Watchly plays a video while its torrent downloads, starts from any point, seeks
anywhere, and keeps the film's footprint on disk under a cap the viewer picks.
This describes what the code does today:

- **Phone and Android TV** share one engine in `tv/core`: `TorrentStream.kt` (libtorrent
  through libtorrent4j) and `LocalFileServer.kt`, played by Media3 (`ExoView.kt`)
  or libVLC (`VlcView.kt`).
- **Windows, Mac and Linux** share another on MonoTorrent (`windows/Watchly/Engine/`),
  covered in section 9.
- **LG and Samsung** share a third on torrent-stream (`webtv/service/`), covered in
  section 10.

[architecture.md](architecture.md) shows how the apps around it fit together.

The numbers below are the constants in the code; each was measured on a real
swarm, and the comments beside them say what went wrong before.

---

## 0. Which streams reach the engine

Watchly ships no sources: every stream comes from an addon the viewer added
(`Addons.kt`, the Stremio addon protocol), or from a link pasted into Search.
`Watch.kt` routes each one by what it is:

| stream | goes to |
|---|---|
| `infoHash` (a magnet), or a `.torrent` link | **TorBox** first if the viewer has a key and TorBox has it cached; otherwise this engine |
| `url` — a debrid service's link, or the viewer's own media server | straight to the player (`Watch.playLink`): no torrent, no local server, nothing on disk |
| `ytId` / `externalUrl` | handed to another app; Watchly does not play it |

A **TorBox** link plays over HTTPS from TorBox's servers. If the picture has not
moved after `TORBOX_STALL_MS` (45 s) — a video the device cannot decode leaves
VLC silent rather than failing — or TorBox drops mid-film, `leaveTorBox` hands the
same file to this engine at the same spot. TorBox numbers a pack's files its own
way, so the swarm's index is found by size and name first (`swarmIndex`).

A **direct link** may carry the headers its server wants (an addon's
`behaviorHints.proxyHeaders`); see section 7. Everything below is about the
torrent case only.

---

## 1. The shape

```
 Player (Media3, or libVLC)                        ExoView.kt / VlcView.kt
    │  HTTP range requests to 127.0.0.1:<port>/<token>
    ▼
 LocalFileServer                                   LocalFileServer.kt
    │  blocks a read until its bytes are on disk; reports each reader's byte offset
    ▼
 TorrentStream — one libtorrent session            TorrentStream.kt
    │  a poll loop (every 200 ms before the first frame, 500 ms after):
    │  readers → piece zones + deadlines, watchdogs, the rolling cache
    ▼
 Piece data on disk                                <app files>/torrents/
```

The player never gets a file path. A partly downloaded file read directly hands
back zeros where pieces are missing, and the demuxer sees corruption. Over HTTP a
read for a missing piece simply waits, and every range request tells the engine
where the player is reading.

**Blocks as they land** (`SERVE_BLOCKS`). A piece is 2–16 MB, and a release with
8–16 MB pieces used to hand the player nothing until its first piece was whole and
hashed: most of a slow start. The engine now listens for libtorrent's
`block_finished` alerts (one per 16 KB block written, `noteBlock`) and keeps which
blocks of each unfinished piece are on disk. `LocalFileServer` asks `readableRun`
how many bytes from an offset can be read in one run — whole pieces, then the
finished blocks of the piece still arriving, up to the first block missing — and
serves exactly that, so the player gets a header while its piece is still coming
in. The price: a block is only checked as part of its piece, so a corrupt one can
reach the player before the hash fails and it is fetched again. A glitch in the
picture where there would have been a wait. `SERVE_BLOCKS = false` is the old
whole-piece behaviour throughout.

### The session

`ensureSession` tunes libtorrent for watching rather than for finishing a download:

| setting | value | why |
|---|---|---|
| connections | 200, or 80 under 3 GB of RAM | peers cost native memory; a 2 GB TV with 200 of them and a 4K decoder gets killed |
| `peer_connect_timeout` | 3 s | a dial in flight counts against the limit, and most tracker peers are dead |
| `enable_outgoing_utp` | off | uTP backs off whenever the line is busy, and costs a phone more CPU |
| `whole_pieces_threshold` | 0 | no peer books a whole piece, so every piece is shared among those that have it |
| `request_timeout` | 4 s | an unanswered block is asked for again; at 20 s a start sat on 255 of 256 blocks |
| `strict_end_game_mode` | off | an idle peer may also ask for the last blocks another is sitting on |
| `request_queue_time` | 1 s | an urgent block joins the back of each peer's queue, so a short queue reaches it sooner |
| `max_out_request_queue` | 1500 | the default of 500 is too shallow for distant fast seeds |
| `close_redundant_connections` | off | a full read-ahead looks "finished", and libtorrent would drop its seeds |

---

## 2. Starting a stream

`play(uri, fileIndex, PlayOptions)`:

1. **Metadata.** A `.torrent` seen before is read from `torrent-cache/meta/`;
   a magnet is resolved through the swarm, with the trackers the addon listed in
   its `sources` added to it. A torrent `inspect()` already added to list its
   files is adopted rather than re-added, so its peers carry over.
2. **Which file.** In a pack, the episode asked for is picked by its name
   (`pickFile`); when the names cannot say, the addon's own `fileIdx` decides,
   and failing that the viewer is asked.
3. **Files.** Only the chosen video and its sidecar subtitles (same folder, same
   stem) are wanted; every other file and piece is `IGNORE`. Sequential mode is
   switched off — piece deadlines do the ordering, and sequential mode hands
   piece 0 to the slowest peer.
4. **Buffers, sized by bitrate** when the file's size and running time are known
   (from history, or the title's runtime):

   | | rule |
   |---|---|
   | prepare (pre-roll) | the Buffer setting, at most 2 pieces |
   | readahead | bitrate × 60 s, between 128 MB and 768 MB, and at most half the cap |
   | rush window | max(32 MB, bitrate × 15 s), in pieces |

5. **Pre-roll.** Only what the first frame needs, each its own one-piece zone, in
   the order the player will ask (`prerollTargets`): the file's first piece (the
   container header); the file's last piece, since the player reads the index at
   the very end before its first picture and a seek can't happen until it has
   (left until the player asked, that one piece cost 10–12 s); on a resume, then the
   prepare window at the resume point. The index gets a deadline of 1.5 s, just
   behind the head's (`PREROLL_TAIL_MS`). Waiting for a torrent's metadata or
   handle is polled every 50 ms (`AWAIT_STEP_MS`).

   **Where the index is.** Until something says otherwise it is the file's last
   2 MB (`INDEX_BYTES`): a Matroska file's cues. It used to be the last piece
   alone, and with pieces of 1 MB or less the index began a piece or two before
   it: 11 of 60 starts in one phone's log waited 2–15 s on a piece nobody had
   asked for. An MP4 says where its index is. As soon as the file's first blocks
   are on disk, `sniff` reads its box headers (`mp4Index`):
   - `moov` up front, as small web encodes have it: 2–4 MB the player reads whole before
     anything else, most of it past the header the pre-roll fetched. Each piece of
     it was then a wait of its own after the player opened (one film with 512 KB
     pieces: nine, 24 s). All of it is now pre-roll (`headWant`, at most
     `MOOV_MAX`), the player opens when it is in, and the tail is never rushed.
   - `moov` after the media: the pre-roll fetches from exactly where it starts.
6. **Ready** (`readyToOpen`). The player has work of its own before the first
   picture, so it opens as soon as it can start on that. Served as blocks land, the
   header is `HEAD_BYTES` (2 MB) of finished blocks, or the first piece if that is
   smaller: not a whole piece. A new start also waits for the prepare window; a
   resume waits for the head alone, and a seek aim at the resume point keeps that
   spot coming while the player reads the header and index. If the player gets
   there first, the server blocks it.

---

## 3. Following the player

Every HTTP connection is a **reader** with a byte offset, updated on each pass of
its copy loop. Each tick turns readers into **targets**:

- A reader in the **tail** is the player reading the container index, not
  playback. While that piece is missing it comes first: the player can't seek, or
  show anything, without it. Once the piece is here it no longer counts. With
  nothing else open, the player comes back to the spot it just left, which at a
  start is the head, still part-fetched when it opened on its first blocks: that
  spot is kept while the index is awaited, not dropped like any other after 2 s,
  or the head and the index would be two waits in a row.
- Otherwise the **newest** connection leads: after a seek it is where the picture
  waits.
- A reader that closed **lingers 10 s** — players hop between two spots in one file.
  Those spots lose their share as soon as the player has waited 2 s on its piece.
- `setPosition(ratio)` plants a **seek aim** before the player reconnects, so a
  resume an hour in does not fetch the head first. It is dropped once a new
  connection reads past the header (16 MB), or after 30 s.
- The aim planted when the player opens on a resume is only a **guess** — the
  saved byte position, or a time over a running time — and the player may well seek
  elsewhere (a resume guessed piece 369 and went to 426). Until a reader is on that
  piece it keeps to its pre-roll pieces: no read-ahead, nothing behind it, and no
  focus on its last blocks (`seedPiece`), so the header the player is actually
  waiting on is not shut out. On a phone it had a whole zone and first rank: 22 s on
  four header pieces while 75 came in around the guess.

### Piece priorities (`applyZone`)

| range | priority |
|---|---|
| each target … + readahead | DEFAULT |
| 32 MB behind each target (a short rewind lands on data already paid for) | LOW |
| half a zone of spare past each target (a "finished" torrent drops its seeds) | LOW |
| the tail (the index during pre-roll, all of it after; none for an MP4 with its index up front) | DEFAULT |
| everything else in the file | IGNORE — or LOW in whole-file mode |

Zones are re-aimed with hysteresis (a rewind inside the band already covered is
not a new zone). If libtorrent rewrites the priorities under us — a fresh add's
file-priority update can — the next tick notices an IGNORE piece wanted again and
puts the zone back.

### Deadlines

From each target, `reach` pieces are rushed: as many as the swarm finishes in
16 s at the current rate, between 2 and the rush window. Each gets `TOP_PRIORITY`
and a deadline of `rank × 3000 + distance × 300` ms (pre-roll pieces 300 ms apart),
set once — deadlines are absolute. Tail pieces start at 10 s. Deadlines no longer
wanted are reset.

### When the player waits on a piece

A piece nearly always hangs on its last blocks, each out with one slow peer. A peer
only doubles up on a block another holds once it has nothing else to ask for, so
the responses go from gentle to blunt:

| after | condition | response |
|---|---|---|
| 1.5 s, then every 1.5 s | every block is done or out with a peer (5 s if blocks are still unasked) | **re-ask**: that piece alone gets `TOP_PRIORITY` and its deadline moved ahead of every other (`KICK_AHEAD_MS` before the start). libtorrent hands out requests in deadline order, and "now", as it used to be, came after every other overdue piece: one start sat on a piece with 167 blocks free and none asked for, at 3.8 MB/s. Moved, not reset and set again: libtorrent asks its fastest peers for a stalled deadline piece's blocks once it has waited as long as a piece usually takes (`request_time_critical_pieces`), by the entry's own clock, and a reset every 1.5 s started that clock over |
| 1.5 s | 8 blocks or fewer to go | **focus**: that piece is the only one wanted, so idle peers double up on its blocks. 2 MB took 25 s after a seek with read-ahead on offer, and 1–2 s as the only piece wanted. The read-ahead comes back on the next tick |
| 2 s | blocks still unasked | **narrow**: fetch only the rushed pieces (at least 2) for the next 10 s, as a thin swarm spread over the read-ahead starves the one the player needs. Not while every block is out: narrowing can't speed those up, and an 86 GB remux fell from 14 MB/s to 2 MB/s each time |
| 5 s, then at most every 5 s | 8 blocks or fewer to go | **drop stalled peers** (`stalledPeers`): up to 4, slowest first, of those holding requests and sending under a quarter of the swarm's typical peer (and under 32 KB/s), never below 40 connected. Disconnecting is the only way to get a block back; an IP filter does it, for 2 minutes |

Each of these was tuned on a real swarm:

- Pausing the torrent instead of re-asking dropped the swarm (71 peers → 18).
- Dropping peers sooner than 5 s made seeks slower (91 peers → 38), and a small
  swarm is never thinned, as the holder of a rare piece may be all there is.
- "Slow" is measured against the swarm, because holding requests means a peer has
  unchoked us. With a fixed 32 KB/s, every peer of a 470 kB/s swarm counted, and
  dropping 20 of the ones sending the film left 13 peers at 155 kB/s.
- Focus stops at 8 blocks, and narrowing holds for 10 s, because a film the swarm
  could barely keep up with otherwise switched the read-ahead off and on for every
  piece. The narrow width keeps until the rate moves it by over a quarter
  (`steadyWidth`), as each new width clears every deadline.

### Other watchdogs

| problem | response |
|---|---|
| no data at all before the first frame | re-announce every 10 s; give up after 90 s |
| a file error on the torrent | clear it and carry on |
| free space under 512 MB | one last roll (see section 4), then stop and clear |

---

## 4. The rolling cache

**Settings → Storage for one film**: Auto (the default), 2, 4, 8 or 16 GB. Auto is
the free space less 1.5 GB; a fixed size is clamped to that too. The readahead
never exceeds half the cap.

When the bytes on disk reach the cap — or free space drops under 1.5 GB — and the
viewer is not in whole-file mode, `rollCache` frees what has been watched, in place,
at most every 30 s. Peers take a good 15 s to come back, so a roll for the cap waits
until half the read-ahead is on disk to play from; a roll for free space goes
regardless.

```
1. note the earliest reader's offset (or the last one, if all are closed)
2. copy the metadata, save the peers, clear the deadlines, note the pieces held
3. remove the torrent; wait for libtorrent to let go of it
4. punch out everything but what is kept (rollCuts)
5. add it again: same metadata, saved peers, the pieces still held (addKeeping)
6. reopen the server's readers
```

`rollCuts` keeps four stretches and frees the rest: the first 8 MB (a player that
reopens reads the header there), 32 MB behind the earliest reader, the read-ahead
past the furthest one, and the tail. What lies ahead goes too: after a seek back,
a stretch left behind further on would keep the cap full and the roll coming round.

Holes are punched by `libholes` (`tv/core/src/main/cpp/holes.c`), which leaves the
file's size unchanged. The torrent comes back owning the kept pieces through
`have_pieces`, without hashing the file again, which on a 50 GB film would take
minutes. While the torrent is away, `rollHave` answers the server's "is this piece
here?", and pieces leave it before their holes appear, so a reader never gets
zeros. Playback carries on from the read-ahead while the peers reconnect.

Where a hole can't be punched, the roll falls back to deleting the file and starting
over at the playhead: one rebuffer per cap's worth of film.

**Whole-file mode** (the player's "Download ahead: whole file") wants every piece
of the file at LOW outside the zones and stops the rolling, unless the disk runs
low. Not during pre-roll, nor while the player waits on a piece: with LOW pieces
queued no peer was idle to take over a slow peer's last blocks.

### Why remove and re-add

libtorrent has no API to forget a piece. Its picker only clears a have-bit on a
re-add, a forced recheck or a failed hash. Left alone, the torrent would believe it
still had the punched pieces, serve zeros to peers, and hand zeros to a backward
seek. Re-adding with a trimmed `have_pieces` is also what tells peers those pieces
are gone.

The piece data lives in app-internal storage for this reason: external storage on a
phone is FUSE, which refuses to punch holes (`EOPNOTSUPP`).

---

## 5. The HTTP server

`LocalFileServer` serves the one file being watched:

- **Loopback** `127.0.0.1` (not `::1`, which libVLC does not dial) on a random
  port. The phone also listens on the network so a Cast receiver can fetch the
  stream. Either way the path carries a random token.
- **Ranges**: `200`, `206 Partial Content` and `416`, so the player can read the
  tail for its index and seek by reopening at an offset.
- **Blocking reads**: a read for bytes not yet on disk waits in 40 ms steps. A read
  is never allowed to run past the last available byte (`readable`, section 1) — an
  unaligned read across a piece boundary would hand back zeros from the sparse file.
- **Superseded readers**: a connection waiting on a piece when a newer one has
  opened is going nowhere (the player seeked away) and lets go; a hung-up client
  is noticed every 500 ms.
- **`starved()`**: true while any reader is blocked on a missing piece. libVLC is
  stuck inside that read and ignores a seek until it returns, so the player
  reloads at the target instead of seeking (see section 6).

---

## 6. Seeking and resuming

- A **seek** makes the player open a new connection at the new offset; it becomes
  the newest reader and the zone moves with it. A jump over 30 s also calls
  `setPosition`, so the swarm is aimed there before the player reconnects.
- If the player is **starved** when the viewer seeks, it reopens the stream at the
  target rather than seeking, and a seek that has gone nowhere after 2.5 s is
  retried the same way.
- **Resume points** are saved as a time and as the reader's byte position, every
  5 s and on close. The byte position is what pre-roll aims at: a variable-bitrate
  file is not as far through its bytes as through its running time (a resume at
  39% of the time was at 32% of the bytes). It is saved less what the player has
  buffered and a keyframe's worth (`playheadRatio`), since the player reads well
  ahead of the picture.
- With no byte position, as for a spot carried over from Stremio, `resumeRatio`
  works it out from the time and the running time, falling back on the title's own
  runtime: at 0 an 86 GB resume aimed at the start for its first 35 s.
- Once the film has loaded and its real running time is known, the players aim the
  engine at the resume point again (`aimStart`; the phone only for a spot not
  measured in bytes) — unless a reader is already past the header. Media3 loads with the picture
  up at its spot, so nothing followed that aim: it led for 30 s, 75 pieces from the
  picture on one film, with the stuck-piece watchdog on a piece nobody read (13 of
  52 starts in one phone's log).
- A resume's **pre-roll starts a little before its spot** (`START_LEAD_SECONDS`, 20 s
  of the film, 4–16 MB): the player opens at the keyframe before the spot, and with
  8 MB pieces that was the piece before the one aimed at, fetched only once the player
  asked for it — 18 s of a 50 s start on the phone.
- **Change stream** in the player plays another release of the same title from the
  same spot: the position is saved first, and the new release picks it up
  (`Watch.carried`, one spot per title).

### Kept starts (`StartKits`)

Without them a second play waited on the swarm for the header, the index and the
pieces at the spot all over again: 10–50 s on the phone, 16–20 s from Continue
Watching on the TV. With `keepStarts` on, a film stopped part-way keeps just those:

- **What is kept** (`planStart`): the head (`ROLL_HEAD_BYTES`), the tail with the
  index, and the pieces about the playhead — 60 s of the film behind it
  (`START_BEHIND_SECONDS`, 16–64 MB, as the player opens at the index's keyframe well
  before the spot) and 24 MB ahead. Whole pieces, and on a stop the blocks of pieces
  not yet whole too, so a header read block by block is not fetched again. The rest
  of the file is punched out as a roll does (section 4). About 70 MB for a 1080p film
  with 8 MB pieces, 150–200 MB for a 4K one.
- **Coming back**: `play` adds the torrent with those pieces as `have_pieces` and the
  part-done ones as `unfinished_pieces`, so nothing is hashed, and the server can read
  those blocks at once. The first picture comes in about a second.
- **Kept current**: the list stays while the film plays and is rewritten every ~2 s
  (`START_CHECK_TICKS`) with the whole pieces about the playhead, so an app closed or
  killed mid-film still has a start. Blocks are only kept on a stop, which flushes
  them first: mid-film a block counts before it is surely on disk. At launch each kept
  film is cut back to its list (`StartKits.trim`), as one closed mid-film still holds
  all it fetched.
- **Expiry**: 14 days unplayed (`START_KIT_DAYS`), past the cap counting from the
  newest (`keepStartsCap`: 1 GB on the phone, 400 MB on the TV), or every one when
  space runs short. A film watched past 95% keeps nothing.

---

## 7. The players

- **Media3** by default, with the Jellyfin FFmpeg extension for the audio formats
  phones and TVs do not decode themselves (AC3, E-AC3, DTS). It buffers 15–30 s
  ahead. The first picture, and the one after a seek, shows on 1 s of buffer
  (`START_BUFFER_MS`) rather than the viewer's 3–6 s: at 10 MB/s that was 30–60 MB
  between the stream being ready and anything showing. The viewer's buffer still
  applies after a stall. A file Media3 cannot play reports `onUnsupported`, and the
  screen falls back to libVLC at the same position.
- **libVLC** on request, or as that fallback: the widest format support and full
  ASS styling. Its network cache is 3 s, or 6 s above 4 MB/s.

The same two players take the other streams of section 0 unchanged: a TorBox,
debrid or own-server link is opened as a URL rather than through
`LocalFileServer`. A link's headers (`Ready.headers`, set before `open`) go with
every request Media3 makes; libVLC can send only the `User-Agent` and `Referer`
of them. Headers are not kept in History, so a link that needs them may not
resume from Continue Watching, and it is not offered to a Cast receiver, which
would not send them.

---

## 8. What is on disk

| where | what | lifetime |
|---|---|---|
| `files/torrents/` | piece data of the stream | wiped at launch and on stop but for kept starts (section 6); a roll frees what was watched |
| `files/torrent-cache/starts.json` | the kept starts: each film's kept pieces and when it was last played | until they expire (section 6) |
| `files/torrent-cache/meta/` | `.torrent` files seen before | kept |
| `files/torrent-cache/peers/` | peers per torrent, so a restart finds them at once | kept |
| `files/torrent-cache/session.dat` | DHT routing table | kept |
| `files/torrent-cache/subs/` | downloaded subtitles | until their history entry goes |

Piece data is not in the cache directory: Android sweeps those when space runs low,
which would truncate the film mid-playback. Nor in external storage, where holes
can't be punched (section 4). It is the same partition, so the same free space.

---

## 9. Windows, Mac and Linux

The desktop apps stream with MonoTorrent and libVLC, from one engine (`windows/Watchly/Engine/`) that
Linux and the Mac compile from the same files. It follows Android's rules, put in place of the parts of
MonoTorrent that think in whole pieces:

- **`FilmServer`** serves the file over loopback HTTP with ranges, each 16 KB block as it lands, as
  Android does (section 1). MonoTorrent's own server hands over whole, checked pieces only: with a
  remux's 16 MB pieces the player got nothing for 37 s. `BlockCache` notes each block in `BlockMap` once
  it can be read back. A new request, a seek, ends the one before it and takes the download with it.
- **`BlockRequester`** decides which block to ask of which peer, for films and downloads alike:
  - In order of need: where the player reads, the file's head (2 MB), its end (1 MB, the index) and the
    resume spot (2 MB before it, 6 MB after), then on from the reader, then the rest of the window.
  - While the player waits, a needed block that is 0.5 s late is asked of a faster peer too, up to three
    copies. While the film plays that is 3 s, for the blocks near the playhead only.
  - Each peer has about as much asked of it as it sends in a second, up to 500 blocks. One that has sent
    nothing for 8 s has its blocks given to others.
- **`MetadataRequester`** asks for a magnet's file list. A part that hasn't come in 1.5 s is asked of
  whoever else is there; MonoTorrent's own waited on three peers, and a well-seeded film once took 71 s.
- **The window** (`StreamSession.KeepBuffer`) runs from 5 s behind the playhead to 5 minutes ahead,
  moved on the player's tick, and nothing else of the film is fetched. "Whole file" lifts it, and so
  does a download of the same torrent.
- **Warming.** While a title's page is open, what Play would open is connected to, with none of the film
  fetched. The next episode's header and index can come in while this one plays.
- **A network switch** drops every peer at once. Once the new network answers, the peers of the last two
  minutes are handed back, the router's port is mapped again, and trackers and DHT are asked for more.
- There is no cap to roll: the stream's files are deleted when the player closes, but for **kept starts**
  (`Engine/StartKits.cs`), as on Android (section 6). A film closed part-way keeps its head, index and
  the stretch about its spot. The rest of the file is freed in place, and MonoTorrent's fast-resume file
  is rewritten to own only what is left, so the next play hashes nothing. They go after 14 days or past
  1 GB. A film watched past 80% keeps nothing, and a download's folder is never touched.
- Streams come from the viewer's addons here too (`Core/Addons.cs`). A `url` stream plays straight in
  libVLC, never through the engine, with the `User-Agent` and `Referer` of any `proxyHeaders`. `ytId` and
  `externalUrl` ones open in the browser.

---

## 10. LG and Samsung

A TV's web app can't open peer connections, so the streaming runs beside it, in a Node.js service on the
TV (`webtv/service/server.js`) that both makes share. The app reads the film from it at
`http://127.0.0.1:6987`, with HTML5 video on LG and AVPlay on Samsung.

- **The engine** is torrent-stream, with Watchly's edits put in as it is bundled (`patch.js`): blocks are
  served as they land, a peer is asked for more the faster it sends, and the pieces a film already has
  are taken as had, not read back.
- **More peers.** `mse.js` adds encrypted connections, which many peers insist on. `dht6.js` and
  `announce6.js` add DHT and trackers over IPv6, where a mobile hotspot's IPv4 is hard to reach. The
  limit is 200 peers, or 80 on a TV with under 2 GB of memory.
- **The start.** The header, the index and the resume spot are all asked for as the film opens
  (`prefetch`), and the newest read leads after a jump (`lead`).
- **Storage.** Each piece is a file of its own (`store.js`), so one can be let go by deleting it. On LG
  that makes a rolling cache of 600 MB (`WATCHLY_BUDGET_MB`): pieces already played go first, and nothing
  is fetched more than half the budget ahead. Samsung has no such limit yet. A film's pieces stay when
  the app closes, so it resumes from them, and go when another film opens.
- **Old systems.** The service is ES5, as Samsung's 2020 TVs run Node 4, and the app is built for
  Chrome 56.

---

## 11. Constants

| constant | value | in |
|---|---|---|
| `READAHEAD_BYTES` / `READAHEAD_SECONDS` / `READAHEAD_MAX` | 128 MB / 60 s / 768 MB | `TorrentStream.kt` |
| `WINDOW_BYTES` / `WINDOW_SECONDS` | 32 MB / 15 s | |
| `REWIND_BYTES` | 32 MB | |
| `REACH_SECONDS` | 16 s | |
| `LAST_BLOCKS` / `LAST_BLOCKS_MS` | 8 blocks / 1.5 s | |
| `STUCK_PIECE_MS` / `STARVE_MS` / `NARROW_HOLD_MS` | 5 s / 2 s / 10 s | |
| `STALLED_AFTER_MS` / `DROP_MS` | 5 s / 2 min | |
| `STALL_NO_DATA_MS` / `SHAKE_INTERVAL_MS` | 90 s / 10 s | |
| `STALLED_BYTES_PER_SECOND` / `STALLED_SHARE` | 32 KB/s / a quarter of the typical peer | `Store.kt` |
| `MAX_DROPPED_AT_ONCE` / `MIN_PEERS_KEPT` | 4 / 40 | |
| `ROLL_HEAD_BYTES` | 8 MB | `Holes.kt` |
| `READER_LINGER_MS` / `SEEK_AIM_MS` / `REOPEN_HEAD_BYTES` | 10 s / 30 s / 16 MB | |
| `HEAD_BYTES` | 2 MB of header before the player opens (blocks served as they land) | |
| `PREROLL_TAIL_MS` | 1.5 s: the index's deadline before the player opens | |
| `INDEX_BYTES` / `MOOV_MAX` | 2 MB of the file's end taken for the index when nothing says where it is / 8 MB at most of an MP4's index up front | |
| `AWAIT_STEP_MS` | 50 ms: how often a wait for metadata or a handle looks | |
| `START_BUFFER_MS` | 1 s of film before the first picture | `ExoView.kt` |
| `FREE_SPACE_MIN` | 512 MB (rolls under 3×) | |
| tail fetched | file size / 200, between 2 and 16 MB | `tailBytesFor` |
| `CACHE_CAPS` | Auto (free space less 1.5 GB), 2, 4, 8, 16 GB; Auto by default | `Store.kt` |
| `TORBOX_STALL_MS` | 45 s without the picture moving: TorBox gives way to the swarm | `Watch.kt` |
| `AIM_SECONDS` / `SEEK_CHECK_MS` | 30 s / 2.5 s | the players' `Player.kt` |
| `WindowSeconds` / `BehindSeconds` | 5 min / 5 s | `windows/…/TorrentEngine.cs` |
| `HeadBytes` / `TailBytes` / `SpotBefore` and `SpotAfter` | 2 MB / 1 MB / 2 MB and 6 MB | `windows/…/BlockRequester.cs` |
| `LateMs` / `LatePlayingMs` / `SilentMs` | 0.5 s / 3 s / 8 s | |
| `MaxDepth` / `Copies` | 500 blocks asked of one peer / 3 copies of one block | |
| `WATCHLY_BUDGET_MB` | 600 on LG; no limit on Samsung | `webtv/lg/service.js` |
