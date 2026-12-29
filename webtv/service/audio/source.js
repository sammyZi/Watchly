// From NuvioTVSmart's services/webos/src/audioTranscodeSource.js (GPL 3.0), with Watchly's changes: see README.md.
var media = require("./mkv");
var mkv = require("./matroska");
// AC3 bitrates (kb/s) at 48 kHz: a 32 ms frame takes 4 bytes per kb/s.
var AC3_RATES = [640, 576, 512, 448, 384, 320, 256, 224, 192];
// Each AC3 frame is written in place of one source block, so the frame must
// fit the smallest block of the track: DTS core blocks (about 1 kB at
// 768 kb/s, 2 kB at 1509 kb/s) are smaller than a 640 kb/s AC3 frame.
function ac3RateFor(blockBytes) {
  return AC3_RATES.find(function (rate) {
    var frame = rate * 4;
    return blockBytes - 2 >= frame + 5 + mkv.size(frame + 4).length;
  });
}
function smallestBlock(b, start, trackNumber) {
  var cluster = media.readElement(b, start, b.length, true),
    smallest = 0;
  if (!cluster || cluster.id !== 0x1f43b675) return 0;
  for (var p = cluster.dataStart; p < Math.min(cluster.dataEnd, b.length);) {
    var e = media.readElement(b, p, b.length, true);
    if (!e || e.truncated) break;
    if (e.id === 0xa3 && b[e.dataStart] === (0x80 | trackNumber)) {
      var bytes = e.declaredDataEnd - e.start;
      if (!smallest || bytes < smallest) smallest = bytes;
    }
    p = e.declaredDataEnd;
  }
  return smallest;
}
function unsigned(b, e) {
  if (!e) return null;
  var n = 0;
  for (var p = e.dataStart; p < e.dataEnd; p++) n = n * 256 + b[p];
  return n;
}
function discardElement(header, e) {
  mkv.voidPad(e.declaredDataEnd - e.start).copy(header, e.start);
}
// Every sound track but one replaced with a Void element of the same size:
// offsets stay valid, the Tracks element keeps only valid entries, and
// demuxers ignore blocks whose track number is no longer declared. A TV with
// one track to choose from plays that one.
function hideOthers(header, entries, keepNumber) {
  entries
    .filter(function (e) {
      return e.id === 0xae;
    })
    .forEach(function (entry) {
      var fields = mkv.children(header, entry.dataStart, entry.dataEnd);
      var value = function (id) {
        return unsigned(
          header,
          fields.find(function (e) {
            return e.id === id;
          })
        );
      };
      if (value(0x83) !== 2 || value(0xd7) === keepNumber) return;
      discardElement(header, entry);
    });
}
// The film's head up to the end of its track list, to be rewritten: what lies
// between it and the first picture (fonts, tens of MB in some anime) is sent as
// it is. A CRC-32 over the rewritten elements would no longer match.
function headerOf(b) {
  var head = media.headOf(b),
    list = head.parts.find(function (e) {
      return e.id === 0x1654ae6b;
    });
  if (!list) throw Error("tracks");
  var header = Buffer.from(b.slice(0, list.declaredDataEnd));
  var entries = mkv.children(header, list.dataStart, list.dataEnd);
  head.parts
    .filter(function (e) {
      return e.start < list.start;
    })
    .concat(entries)
    .forEach(function (e) {
      if (e.id === 0xbf) discardElement(header, e);
    });
  return { header: header, entries: entries, tracks: media.parseTracks(b, list) };
}
// The film's head: 64 KB holds nearly every track list, 2 MB any.
async function readHead(url, context) {
  if (!/^https?:\/\//i.test(String(url || ""))) throw Error("source-url");
  var small = await media.requestRange(url, 0, 65535, 65536, 0, context);
  if (!small.totalSize) throw Error("source-size");
  try {
    small.tracks = headerOf(small.buffer).tracks;
    return small;
  } catch (e) {
    if (e.code === "not-matroska") throw e;
  }
  var big = await media.requestRange(small.finalUrl, 0, 2 * 1024 * 1024 - 1, 2 * 1024 * 1024, 0, context);
  big.tracks = headerOf(big.buffer).tracks;
  return big;
}
/** Its sound tracks, as the app chooses among them, and its chapters where the bytes read for those hold them. */
async function soundTracks(url, context) {
  var head = await readHead(url, context);
  return {
    chapters: media.chaptersOf(head.buffer),
    tracks: head.tracks
      .filter(function (t) {
        return t.type === 2;
      })
      .map(function (t) {
        return { number: t.number, codec: t.codecId, language: t.language, name: t.name, channels: t.channels, rate: t.rate, def: t.def };
      })
  };
}
// The numbers of the film's sound tracks but [keep].
function othersOf(tracks, keep) {
  return tracks
    .filter(function (t) {
      return t.type === 2 && t.number !== keep;
    })
    .map(function (t) {
      return t.number;
    });
}
/** The film as it is, with track [trackNumber] its only sound. */
async function prepareOnly(url, trackNumber, context) {
  var it = await readFilm(url, trackNumber, context),
    film = headerOf(it.head.buffer);
  hideOthers(film.header, film.entries, trackNumber);
  return { header: film.header, meta: it.meta, cues: it.cues, url: it.url, others: othersOf(film.tracks, trackNumber) };
}
// Its head, its tracks and its index: { url (the one that answered), head, meta, cues, selected }.
async function readFilm(url, trackNumber, context) {
  if (!/^https?:\/\//i.test(String(url || ""))) throw Error("source-url");
  function range(s, e, max) {
    return media.requestRange(url, s, e, max, 0, context);
  }
  var head = await range(0, 2 * 1024 * 1024 - 1, 2 * 1024 * 1024);
  if (!head.totalSize) throw Error("source-size");
  url = head.finalUrl;
  var meta = media.parseHeader(head.buffer, head.totalSize);
  var selected = meta.tracks.find(function (t) {
    return t.type === 2 && t.number === trackNumber;
  });
  if (!selected) throw Error("track-format");
  var video = meta.tracks.find(function (t) {
    return t.type === 1;
  });
  if (!video) throw Error("video-track");
  var cueProbe = await range(
    meta.cuesOffset,
    Math.min(meta.totalSize - 1, meta.cuesOffset + 65535),
    65536
  );
  var cueHeader = media.readElement(cueProbe.buffer, 0, cueProbe.buffer.length, true);
  if (
    !cueHeader ||
    cueHeader.id !== 0x1c53bb6b ||
    !cueHeader.totalSize ||
    cueHeader.totalSize > 8 * 1024 * 1024
  )
    throw Error("cue-size");
  var cueBuffer =
    cueProbe.buffer.length >= cueHeader.totalSize
      ? cueProbe.buffer
      : (await range(meta.cuesOffset, meta.cuesOffset + cueHeader.totalSize - 1, 8 * 1024 * 1024))
          .buffer;
  var cues = media.parseCues(cueBuffer, meta.timecodeScaleNs).filter(function (c) {
    return c.track === video.number;
  });
  cues = cues
    .filter(function (c, i, a) {
      return i === 0 || c.clusterPosition !== a[i - 1].clusterPosition;
    })
    .map(function (c) {
      return { timeMs: c.timeMs, start: meta.segmentDataStart + c.clusterPosition };
    });
  if (!cues.length || cues[0].timeMs > 100) throw Error("first-cue");
  for (var i = 1; i < cues.length; i++)
    if (cues[i].start <= cues[i - 1].start) throw Error("cue-order");
  return { url: url, head: head, meta: meta, cues: cues, selected: selected };
}
async function prepare(url, trackNumber, context) {
  var it = await readFilm(url, trackNumber, context);
  var head = it.head,
    meta = it.meta,
    cues = it.cues,
    selected = it.selected;
  url = it.url;
  if (meta.timecodeScaleNs !== 1000000) throw Error("time-scale");
  if (
    ["A_DTS", "A_TRUEHD", "A_FLAC"].indexOf(selected.codecId) < 0 ||
    selected.number > 126 ||
    selected.number < 1 ||
    selected.compression.type !== "none"
  )
    throw Error("track-format");
  var film = headerOf(head.buffer),
    header = film.header,
    entries = film.entries;
  function discard(e) {
    discardElement(header, e);
  }
  var flac = selected.codecId === "A_FLAC";
  var found = false,
    downmix = false,
    channelCount = 0,
    sampleRate = 48000,
    codecPrivate = null;
  entries
    .filter(function (e) {
      return e.id === 0xae;
    })
    .forEach(function (entry) {
      var fields = mkv.children(header, entry.dataStart, entry.dataEnd);
      if (
        unsigned(
          header,
          fields.find(function (e) {
            return e.id === 0xd7;
          })
        ) !== selected.number
      )
        return;
      if (
        fields.some(function (e) {
          return e.id === 0x6d80;
        })
      )
        throw Error("encoded-track");
      var codec = fields.find(function (e) {
          return e.id === 0x86;
        }),
        audio = fields.find(function (e) {
          return e.id === 0xe1;
        });
      var codecLength = selected.codecId === "A_TRUEHD" ? 8 : flac ? 6 : 5;
      if (!codec || codec.dataEnd - codec.dataStart !== codecLength || !audio)
        throw Error("track-header");
      var audioFields = mkv.children(header, audio.dataStart, audio.dataEnd),
        sample = audioFields.find(function (e) {
          return e.id === 0xb5;
        }),
        channels = unsigned(
          header,
          audioFields.find(function (e) {
            return e.id === 0x9f;
          })
        );
      var rate =
        sample &&
        (sample.dataEnd - sample.dataStart === 4
          ? header.readFloatBE(sample.dataStart)
          : sample.dataEnd - sample.dataStart === 8
            ? header.readDoubleBE(sample.dataStart)
            : 0);
      // The AC3 encoder resamples FLAC; DTS and TrueHD are converted at their rate.
      if (
        (flac ? [44100, 48000, 88200, 96000].indexOf(rate) < 0 : rate !== 48000) ||
        !channels ||
        channels > (flac ? 6 : 8)
      )
        throw Error("audio-layout");
      channelCount = channels;
      sampleRate = rate;
      if (rate !== 48000) {
        if (sample.dataEnd - sample.dataStart === 4) header.writeFloatBE(48000, sample.dataStart);
        else header.writeDoubleBE(48000, sample.dataStart);
      }
      if (flac) {
        var setup = fields.find(function (e) {
          return e.id === 0x63a2;
        });
        // The raw FLAC stream the decoder reads starts with this "fLaC" header.
        if (!setup || header.toString("binary", setup.dataStart, setup.dataStart + 4) !== "fLaC")
          throw Error("flac-setup");
        codecPrivate = Buffer.from(header.subarray(setup.dataStart, setup.dataEnd));
      }
      downmix = channels > 6;
      if (downmix) {
        var channelField = audioFields.find(function (e) {
          return e.id === 0x9f;
        });
        header.fill(0, channelField.dataStart, channelField.dataEnd);
        header[channelField.dataEnd - 1] = 6;
      }
      if (codecLength === 6) {
        // One spare byte cannot hold a Void element: widen the size field instead.
        var width = codec.dataStart - codec.start - 1;
        mkv.size(5, width + 1).copy(header, codec.start + 1);
        header.write("A_AC3", codec.start + 2 + width);
      } else header.write("A_AC3", codec.dataStart);
      if (codecLength > 6) {
        mkv.size(5, codec.dataStart - codec.start - 1).copy(header, codec.start + 1);
        mkv.voidPad(codecLength - 5).copy(header, codec.dataStart + 5);
      }
      fields
        .filter(function (e) {
          return [0x63a2, 0xbf, 0x23e383].indexOf(e.id) >= 0;
        })
        .forEach(discard);
      audioFields
        .filter(function (e) {
          return e.id === 0x6264 || e.id === 0x78b5 || e.id === 0xbf;
        })
        .forEach(discard);
      found = true;
    });
  if (!found) throw Error("track-header");
  hideOthers(header, entries, selected.number);
  var bitrate = channelCount > 2 ? 640 : 256; // TrueHD's
  if (flac) bitrate = channelCount > 2 ? 448 : 256;
  else if (selected.codecId === "A_DTS") {
    // The first blocks may lie past the 2 MB read (fonts before them).
    var at = cues[0].start,
      seen = head.buffer;
    if (at + 524288 > seen.length) {
      seen = (await media.requestRange(url, at, Math.min(meta.totalSize, at + 1048576) - 1, 1048576, 0, context)).buffer;
      at = 0;
    }
    var block = smallestBlock(seen, at, selected.number);
    bitrate = block ? ac3RateFor(block) : 640;
    if (!bitrate) throw Error("slot-capacity");
  }
  return {
    header: header,
    cues: cues,
    meta: meta,
    url: url,
    trackNumber: selected.number,
    downmix: downmix,
    format: selected.codecId === "A_TRUEHD" ? "truehd" : flac ? "flac" : "dts",
    bitrate: bitrate,
    sampleRate: sampleRate,
    codecPrivate: codecPrivate,
    others: othersOf(film.tracks, selected.number)
  };
}
module.exports = { prepare: prepare, prepareOnly: prepareOnly, soundTracks: soundTracks, ac3RateFor: ac3RateFor };
