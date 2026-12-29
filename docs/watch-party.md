# Watch party

Watch together on phones, TVs and computers anywhere: the same film, in step, with chat and
reactions. All seven apps speak the same messages, so any of them can share a party. There are no accounts and no Watchly server holding anything. Each device streams the
film itself; only small, encrypted messages go between them.

## Using it

1. Start a film and press the player's **party** button. It opens a room and shows an 8-character
   code, like `K7Q2-M9XD`, to send in any chat app. Only a torrent can be watched together, not a
   local file or a plain link.
2. Whoever types the code in sees the film's page with **Join the party** where Play would be.
   Nothing plays until they choose. An invite link from an older version still works.
   - **Join the party** streams the leader's own torrent.
   - **Pick my own source** opens the film's page so the guest can choose any release, for example
     a smaller one or one that's faster where they are. That copy stays in step too.
3. The leader's play, pause, jumps and speed reach everyone. A guest who pauses or jumps chooses
   **Just me** (they drift off, and **Catch up** brings them back) or **Everyone** (asked of the
   leader, or done at once if the leader allows it). The party panel has the chat, reactions and
   who's there, with each person's status.
4. Back out of the film, or **Leave**, and a **Rejoin** bar brings you back. A leader's **Reopen**
   reopens the same room, so everyone's code still works.

On the TV, **Settings → Watch party** also joins by scanning a QR code with the phone.

**Settings → Watch party**: on or off, the name the others see (the profile's name by default,
numbered 1, 2… if two people share one), what to do with guests' requests (ask, allow, or off),
how long to wait for someone still loading (default: don't wait), whether chat and reactions
show on the picture, and smooth catching up.

## How it works

```
 phone ──┐                         ┌── TV
         ├── wss://…/room/<id> ────┤
 PC ─────┘   (Cloudflare Worker,   └── phone
              one Durable Object
              per room)
```

- **Relay** (`party/worker.js`). One Durable Object per room passes each message to everyone else
  in it and answers clock pings. It never reads the messages, stores nothing, and holds at most 20
  people and 16 KB per message. It also serves `/j/<id>`, the invite page that hands the link to
  the app (`watchly://party/<id>`).
- **The code.** It is all a guest needs: 8 characters of Crockford's alphabet (no I, L, O or U). Every
  app hashes `watchly-party:<code>` with SHA-256, then 100,000 times more, and takes two things from
  the result: the room's id, which the relay sees, and a 16-byte key, which it doesn't. The rounds
  make it slow to guess codes until one matches a room's id.
- **Encryption.** Every message is sealed with AES-GCM under that key. Wire format: hex of
  `iv (12) + ciphertext + tag (16)`, the same in Kotlin, C# and JavaScript. In an older invite link the
  key sits in the `#fragment`, which browsers never send to a server.
- **One clock.** Each device pings the relay for its time and keeps the reply with the shortest
  round trip of the last eight (NTP-style, on a monotonic clock). That way a guest knows how old
  the leader's position is, however slow its own connection.
- **The leader** says where it is on every play, pause, jump and speed change, every 10 seconds,
  and whenever someone says hello. The message includes what is playing: the magnet (with its own
  trackers, cut to fit 4,000 characters), the file name, the title and the IMDb id.
- **A guest follows** (as Jellyfin's SyncPlay and Syncplay do it):
  - same play/pause;
  - within 0.15 s counts as together;
  - a little off, it plays up to 8% faster or slower until it's back (you don't hear it);
  - more than 2 s off, it jumps, then waits 10 s for the jump to load before trying another;
  - never jumps while it is still loading.
- **Different speeds of connection.** A device loading for 2 s says so. The leader can hold the film
  for anyone stuck (Settings: don't wait, 30 s, 1 min or 2 min), and **Go on** stops waiting.
- **People.** Each device says it's here with its status (opening, watching, paused, loading,
  behind) every 30 s, and is dropped after 75 s of silence.
- **Own source.** A guest on a release of their own is followed by the film's IMDb id instead of
  the file name, and the leader's torrent never opens for them. For a series, the id is the show's,
  so the guest picks the same episode themselves.

## Code

| Where | What |
|---|---|
| `party/` | The relay: `worker.js`, `wrangler.toml` |
| `tv/core/…/Party.kt` | Rooms, invites, encryption, the clock, members, chat, Rejoin (phone and TV) |
| `tv/core/…/PartyDriver.kt` | The sync rules above, behind a small `PartyPlayer` interface each player implements |
| `mobile/…/PartyJoin.kt`, `mobile/…/Player.kt` | The phone's join screen, Rejoin bar and party panel |
| `tv/app/…/Player.kt`, `tv/app/…/Pages.kt` | The TV's party panel and Settings page |
| `windows/Watchly/Core/Party.cs`, `PartyDriver.cs` | The same, in C# |
| `windows/Watchly/Views/JoinPartyView.cs`, `PlayerView.Party.cs` | The Windows join screen and party panel |
| `linux/Watchly/Views/JoinCodeView.cs`, `JoinPartyView.cs`, `PlayerView.Party.cs` | The Mac and Linux ones, over the same `Core/Party.cs` |
| `webtv/app/party.js` | All of it for LG and Samsung, in JavaScript |

## Running your own relay

The Workers free plan is enough.

```bash
cd party && npx wrangler deploy
```

Put the URL it prints in `mobile/.env` as `PARTY_URL=https://…workers.dev`. The phone, TV and
other builds all read it at build time. Without it, the apps say they were built without the
watch party.

## The daily count

The same Worker counts how many devices use Watchly, apart from the parties (`party/count.js`). The
first time an app is opened on a day, it posts its name, its version, and whether this is the device's first day this month or ever.
The Worker adds one to a total for that day and hour, app, version and country. No ID, IP address or anything
about what is watched is stored, and Settings → Privacy policy turns it off. A debug build never counts.

`wrangler deploy` makes the database. Then, once:

```bash
cd party
npx wrangler d1 migrations apply watchly-counts --remote
npx wrangler secret put STATS_KEY
```

The totals are at `/stats` on the Worker's address: any user name, and `STATS_KEY` as the password.
`party/statspage.js` draws them as graphs by hour, day and month, with countries, apps and versions, and gives a CSV.
After a change to `party/migrations`, apply it before `wrangler deploy`: the Worker writes to every table at once.
`node --test party/count.test.mjs` checks it.

## Titles' details and artwork

The apps show the copy they keep themselves, then ask the services. Only where a network blocks or limits
a service do they ask the same Worker, at `/cache/…` (`party/cache.js`, `Spare.kt`).

- **Kept there:** answered at once. Past half a day old it is still answered at once, and renewed behind it.
- **Not kept:** the Worker fetches it for the app.
- **Next time:** that service goes through the Worker for ten minutes, and for a day once it is found cut off a
  second time on the same network. The first answer from the service itself ends it.
- **Artwork** goes the same way. Cloudflare's own cache keeps it.

Details are kept in a second database and deleted once nobody has asked for them in 30 days. Searches
are never stored, and nothing says who asked. The free plan allows 100,000 requests a day. The cache takes
at most 60,000 (`SHARE` in `cache.js`) and then rests until midnight UTC, so the watch parties always have
the others. Twice an hour the home screens' rows are fetched
anew, with the details of the titles new in them. When the Worker is down, slow or out of
requests, the apps send it nothing for a while (a minute at first, up to an hour, or until midnight UTC
once the day is used up) and ask the services themselves, as before. The first deploy makes the
database; then, once:

```bash
cd party
npx wrangler d1 migrations apply watchly-titles --remote
```

`/stats/cache`, behind the same password as `/stats`, shows what is stored and since when, the storage
and requests used, data in and out by day, and which services failed. A change to its tables is a new
file in `migrations-titles/`, applied with the same command before the deploy.

`node --test party/cache.test.mjs` checks it.
