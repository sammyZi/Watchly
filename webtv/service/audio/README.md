# The sound converter

LG and Samsung TVs don't play DTS or Dolby TrueHD in an `.mkv` (some LG ones play DTS; webOS 6 also refuses FLAC). This
gives them the same film with that track as Dolby Digital (AC3), made as it plays. The picture is never touched.

- `transcode.js` serves the film: the same length and the same offsets, each sound block's bytes replaced by AC3 frames
  that fit in its place, so the film's index and every jump still hold.
- `dts/` is FFmpeg as WebAssembly. It runs in a Web Worker inside the app (`app/sound.js`), not here: old TV services
  have no WebAssembly. The worker fetches sound from this service and sends AC3 back.
- `mkv.js`, `matroska.js`, `source.js`, `units.js`, `clock.js`, `patches.js` read and rewrite the Matroska file.
- `sound.test.js` plays films with a beep each second through it, and checks each is there and on time: from the start,
  after a jump, and with Samsung's prepare → seek → release. `FFMPEG=<ffmpeg> node service/audio/sound.test.js`.

What it can't do: files other than Matroska, films with no index, sound over 48 kHz in DTS and TrueHD. Atmos and the
two extra channels of 7.1 are lost: Dolby Digital has 5.1.

## Where it comes from

[NuvioTVSmart](https://github.com/NuvioMedia/NuvioTVSmart) 1.8.1 (commit `b7055e80`), GPL 3.0, as Watchly is. FFmpeg and
ffmpeg.wasm have their own licences, in `dts/`; `dts/build.sh` builds them again.

Watchly's changes:

- One module for LG and Samsung, reading over its own small range reader (`mkv.js`), for films from the torrent as well
  as from links. `build.mjs` turns it into ES5 for Samsung's Node 4.
- A film's sound tracks are listed (`soundTracks`), and one can be played with no converting (`prepareOnly`).
- The other sound tracks are taken out of the film: out of its list, and their blocks made empty (`Void`), as some
  players drop pictures after a block of a track that isn't listed.
- TrueHD frames with no room left (digital silence packs very small) are left out; before, the film stopped.
- A read that starts a little before the index, or before a jump made ready, is answered with the film's own bytes; and
  one that waits for a unit a jump is making ready gets it in that form. Both stopped a film or its sound at times.
