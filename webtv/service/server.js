// Watchly's torrent streamer for LG and Samsung TVs: a loopback HTTP server the player reads like any file.
// ES5 only — Samsung's Tizen 5.5 runs services on Node 4.
// Run it on a PC with `node service/server.js` to test the TV app in a desktop browser.
'use strict';
var fs = require('fs');
var http = require('http');
var os = require('os');
var path = require('path');
var zlib = require('zlib');
var pieceStore = require('./store');
var announce6 = require('./announce6');
var dht6 = require('./dht6');
var upnp = require('./upnp');
var mse = require('./mse');
var phone = require('./remote');
var choose = require('../app/pick').pick;
var torrentStream = (function () {
  // Loaded from disk (a PC): its source is edited on the way in. In the TV bundle build.mjs has done it already.
  var Module = require('module'), load = Module._extensions['.js'], p = require('./patch');
  Module._extensions['.js'] = function (m, file) {
    if (!p.FILES.test(file)) return load(m, file);
    m._compile(p.patch(fs.readFileSync(file, 'utf8'), file), file);
  };
  try { return require('torrent-stream'); } finally { Module._extensions['.js'] = load; }
})();
var SubtitleStream = null;
try { SubtitleStream = require('matroska-subtitles').SubtitleStream; } catch (e) { /* no MKV subtitles on this TV; films still play */ }
var sound = null;
try { sound = require('./audio/transcode'); } catch (e) { console.warn('no sound converter: ' + e.message); }

var PORT = Number(process.env.WATCHLY_PORT) || 6987;
var CACHE = process.env.WATCHLY_CACHE || path.join(os.tmpdir(), 'watchly-torrents');
var MIME = { mp4: 'video/mp4', m4v: 'video/mp4', mkv: 'video/x-matroska', webm: 'video/webm', avi: 'video/x-msvideo', mov: 'video/quicktime', ts: 'video/mp2t', m2ts: 'video/mp2t' };
// The Android TV engine's own list, attached to every torrent: many carry dead trackers or none.
var TRACKERS = [
  'udp://tracker.opentrackr.org:1337/announce',
  'udp://open.stealth.si:80/announce',
  'udp://tracker.torrent.eu.org:451/announce',
  'udp://exodus.desync.com:6969/announce',
  'udp://open.demonii.com:1337/announce',
  'udp://explodie.org:6969/announce'
];
// As on Android: 200 peers, 80 on a TV short of memory. Dials in flight count too, and most tracker peers are dead.
var PEERS = os.totalmem() < 2 * 1024 * 1024 * 1024 ? 80 : 200;
// Each tracker asked for 200 peers, as libtorrent asks: the tracker client's own 50 left the TV short of Android.
try { require('bittorrent-tracker/lib/common').DEFAULT_ANNOUNCE_PEERS = 200; } catch (e) { /* asks for 50 */ }
var PEERS_DIR = path.join(CACHE, 'peers');

// The peers a torrent last had, dialled first next time it opens: as Android's peer cache, a reopened film starts in seconds.
function loadPeers(hash) {
  try { return fs.readFileSync(path.join(PEERS_DIR, hash + '.peers'), 'utf8').split('\n').filter(Boolean); } catch (e) { return []; }
}
function savePeers(c) {
  var got = c.engine.swarm.wires.filter(function (w) { return !w.calledIn; }).map(function (w) { return w.peerAddress; }).filter(Boolean);
  if (!got.length) return;
  var all = got.concat(loadPeers(c.hash).filter(function (a) { return got.indexOf(a) < 0; })).slice(0, 200);
  try {
    if (!fs.existsSync(PEERS_DIR)) { if (!fs.existsSync(CACHE)) fs.mkdirSync(CACHE); fs.mkdirSync(PEERS_DIR); }
    fs.writeFileSync(path.join(PEERS_DIR, c.hash + '.peers'), all.join('\n'));
  } catch (e) { /* no room: the trackers and the DHT find them again */ }
}

// The peer port's server has no error handler of its own (peer-wire-swarm): a port taken between the check and
// the bind would end the service. Such a film carries on with outgoing peers only; any other error still ends it.
process.on('uncaughtException', function (e) {
  if (e && e.syscall === 'listen') return console.warn('peer port: ' + e.message + ' — outgoing peers only');
  console.error(e && e.stack || e);
  process.exit(1);
});

// One film's pieces are kept, as Android's "Storage for one film": closing the app keeps them, so a film resumed
// later starts from the disk; opening another film deletes them. Each piece is a file (store.js). With a budget
// (WATCHLY_BUDGET_MB, a TV's), they are a rolling cache as on Android TV: pieces played go once the film holds
// more, and nothing is fetched more than half the budget past where the player reads.
var current = null; // { hash, engine, ready: [callbacks] | null, reader }
var BUDGET = (Number(process.env.WATCHLY_BUDGET_MB) || 0) * 1048576; // 0: the whole film may stay (a PC)
var piecesDir = function (hash) { return path.join(CACHE, hash, 'pieces'); };
// The viewer's own "Storage for one film" comes with /create?cap=MB; without it, Auto: the budget above. It never leaves
// less than SPARE on the disk: looked at as a film opens and every half minute, as the rest of the TV writes there too.
// Where the pieces are in memory (WATCHLY_FIXED, the TVs' own service.js) or the room can't be told, Auto it stays.
var AUTO = BUDGET, SPARE = 512 * 1048576, wanted = 0;
function budgetFor(auto, want, used, free) { return free == null || want <= auto ? auto : Math.max(auto || SPARE, Math.min(want, used + free - SPARE)); }
/** Bytes free where the films are, or null. Node says since 18; before, a TV's `df` does. */
function freeSpace(cb) {
  if (process.env.WATCHLY_FIXED) return cb(null);
  if (fs.statfs) return fs.statfs(CACHE, function (e, s) { cb(e ? null : s.bavail * s.bsize); });
  try {
    require('child_process').execFile('df', ['-k', CACHE], { timeout: 5000 }, function (e, out) {
      var m = /(\d+)\s+(\d+)\s+(\d+)\s+\d+%/.exec(out || ''); // all, used, free, how full
      cb(m ? Number(m[3]) * 1024 : null);
    });
  } catch (e) { cb(null); }
}
function fit(c) {
  if (wanted <= AUTO) { BUDGET = AUTO; return; }
  freeSpace(function (free) {
    var st = c.engine.store && c.engine.store.store;
    if (current === c) BUDGET = budgetFor(AUTO, wanted, st && st.used ? st.used() : 0, free);
  });
}
/** What the films on the disk take: room too, as they go when another opens. */
function kept() {
  var n = 0;
  try {
    fs.readdirSync(CACHE).forEach(function (hash) {
      pieceStore.pieces(piecesDir(hash)).forEach(function (i) { try { n += fs.statSync(path.join(piecesDir(hash), String(i))).size; } catch (e) { /* gone meanwhile */ } });
    });
  } catch (e) { /* no cache yet */ }
  return n;
}
/** Kept behind the picture, so that going back to hear a line again downloads nothing: Store.kt's rewindBytes. */
// ponytail: 128 MB, as Android with a film's rate unknown (two minutes at 8 Mb/s); its rate would come from the app.
function rewindBytes(cap) { return Math.max(32 * 1048576, Math.min(128 * 1048576, cap / 4)); }

/** The piece the player is on; null once it has gone. */
function reading(c) { return c.reader && !c.reader._destroyed ? c.reader._piece : c.on ? c.on.from : null; }
/** Whether a peer has all of the film. Once found so it isn't counted again: this is asked every second. */
function seeds(wire, pieces) {
  for (var i = 0; !wire.seeds && i < pieces; i++) if (!wire.peerPieces[i]) return false;
  return wire.seeds = true;
}
function trim(c) {
  var e = c.engine, st = e.store && e.store.store;
  if (!BUDGET || !e.torrent || !st || !st.used || !e.forget) return;
  var at = reading(c);
  e.stopAt = at == null ? null : at + Math.max(4, Math.floor(BUDGET / 2 / e.torrent.pieceLength));
  if (at == null || st.used() <= BUDGET) return;
  var behind = Math.ceil(rewindBytes(BUDGET) / e.torrent.pieceLength);
  st.have().filter(function (i) { return i < at - behind; }).sort(function (a, b) { return a - b; })
    .some(function (i) { st.forget(i); e.forget(i); return st.used() <= BUDGET * 0.9; });
}
// A player that is held or paused stops reading, and only what is read is fetched: the start waited 45 s for film nobody
// was asking for. What comes after its last read goes on coming in, as on Android, where the engine fetches by itself —
// up to [trim]'s half of the budget, and for as long as the app is watching (it asks /stats every second).
function goOn(c, from) {
  stay(c);
  var file = c.at.file, len = c.engine.torrent.pieceLength, to = Math.floor((file.offset + file.length - 1) / len);
  if (BUDGET) to = Math.min(to, from + Math.max(4, Math.floor(BUDGET / 2 / len)));
  if (from > to) return;
  c.on = { from: from, to: to };
  c.asked = Date.now(); // its ten seconds start now
  c.engine.select(from, to, false);
}
function stay(c) {
  if (c.on) c.engine.deselect(c.on.from, c.on.to, false);
  c.on = null;
}
/** Every film's files but this one's (and the peer lists): what a crash or a power cut left behind goes too. */
function dropOthers(hash) {
  var rimraf = require('rimraf');
  try {
    fs.readdirSync(CACHE).forEach(function (n) { if (/^[0-9a-f]{40}$/.test(n) && n !== hash) rimraf(path.join(CACHE, n), function () {}); });
  } catch (e) { /* no cache yet */ }
}

/** keep: the app is closing — this film's pieces stay for next time. Otherwise they go with it. */
function stop(done, keep) {
  var c = current;
  current = null;
  embedded = {};
  if (!c) return done && done();
  if (c.warm) keep = c.had; // only looked at: it leaves what it had before, and nothing more
  if (c.ready) c.finish(new Error('Another film was opened')); // whoever waits on its file list hears now
  clearInterval(c.keep);
  clearInterval(c.trim);
  if (c.v6) c.v6();
  if (c.shut) c.shut();
  savePeers(c);
  if (keep) return c.engine.destroy(function () { if (done) done(); });
  c.engine.remove(false, function () { c.engine.destroy(function () { if (done) done(); }); });
}

/**
 * warm: only its page is on show (TorrentStream.kt's warm) — its peers and file list are got ready, and the film
 * watched last stays on the disk until one is really played.
 */
function open(hash, trackers, cb, warm) {
  if (current && current.hash === hash) {
    if (current.warm && !warm) { // Play, on the film made ready: it goes on as it is
      current.warm = false;
      dropOthers(hash);
      if (current.ready) current.wait();
    }
    if (current.ready) current.ready.push(cb); else cb(null, current.engine);
    return;
  }
  stop(null, warm);
  if (!warm) dropOthers(hash);
  var had = pieceStore.pieces(piecesDir(hash)); // patch.js: what this film had last time, on disk already
  var engine = torrentStream('magnet:?xt=urn:btih:' + hash, {
    path: path.join(CACHE, hash),
    storage: pieceStore(piecesDir(hash)),
    trackers: trackers,
    connections: PEERS,
    // A peer that leaves a request unanswered this long is dropped and its piece asked of others. torrent-stream
    // waits 30 s: one dead peer holding the piece the player is on froze the film for that long, over and over.
    timeout: 12000,
    verify: false,
    have: had
  });
  // Open the port the trackers and the DHT are told of (6881, as Android, or a free one if it's taken), on this
  // tick so discovery announces it: without it, peers that dial in found nothing listening — outgoing peers only.
  try {
    engine.listen(function () {
      console.log('peers can connect on port ' + engine.port);
      if (current !== c) return;
      startV6(c);
      if (!process.env.WATCHLY_NO_UPNP) c.shut = upnp(engine.port); // and on the router, for peers beyond it
    });
  } catch (e) { /* outgoing peers only */ }
  var c = current = { hash: hash, engine: engine, trackers: trackers, ready: [cb], warm: !!warm, had: had.length > 0, finish: finish, wait: wait };
  engine.swarm.secure = mse.secure; // patch.js: peers that hang up on a plain hello
  loadPeers(hash).forEach(function (a) { engine.connect(a); });
  c.keep = setInterval(function () { savePeers(c); fit(c); }, 30000);
  c.trim = setInterval(function () {
    if (c.ready) return;
    if (c.on && Date.now() - c.asked > 10000) stay(c); // the player has gone
    trim(c);
  }, 2000);
  var fail;
  function wait() {
    clearTimeout(fail);
    fail = setTimeout(function () { finish(new Error('No peers sent the file list in 60 s')); }, 60000);
  }
  wait();
  function finish(err) {
    clearTimeout(fail);
    var waiting = c.ready || [];
    c.ready = null;
    if (err && current === c) stop();
    waiting.forEach(function (w) { w(err, engine); });
  }
  engine.on('ready', function () {
    engine.files.forEach(function (f) { f.deselect(); }); // nothing downloads until the player reads
    finish(null);
  });
  engine.on('error', finish);
}

/** The IPv6 trackers and DHT, beside torrent-stream's IPv4 ones; started again after a network switch. */
function startV6(c) {
  if (c.v6) c.v6();
  var e = c.engine, dial = function (a) { e.connect(a); };
  var stops = [announce6(c.trackers, c.hash, e.port, dial), dht6(c.hash, e.port, dial)];
  c.v6 = function () { stops.forEach(function (s) { s(); }); c.v6 = null; };
}

// A network switch (Wi-Fi to Ethernet, a new router or hotspot): every peer was talking to the old address and
// drops at once. peer-wire-swarm redials each after 1, 5 and 15 s and then forgets it, and on no network every dial
// fails: the film was left on what the trackers gave at their next announce, many minutes on. As on Android: once
// the new network answers, the peers it last had are dialled again and the trackers and the DHT asked for more.
var networkSeen = network();
/** This TV's addresses: a new one is a switch. */
function network() {
  var all = os.networkInterfaces(), out = [];
  Object.keys(all).forEach(function (n) {
    all[n].forEach(function (a) { if (!a.internal && !/^fe80/i.test(a.address)) out.push(a.address); });
  });
  return out.sort().join(',');
}
// ponytail: polled, as Node has no event for it; 3 s is nothing beside the minutes it saves.
setInterval(function () {
  var now = network();
  if (now === networkSeen) return;
  networkSeen = now;
  var c = current;
  if (!now || !c) return; // offline: nothing to ask until a network comes
  console.log('network changed — waiting for it to answer');
  // Asked before its DNS is up, every tracker fails and backs off (the phone sat on one peer for 25 s).
  // Calibration knob: 6 tries a second apart, then asked anyway.
  var tries = 0;
  (function wait() {
    require('dns').lookup('tracker.opentrackr.org', function (err) {
      if (current !== c || network() !== now) return; // another film, or switched again: that one asks
      if (err && ++tries < 6) return setTimeout(wait, 1000);
      console.log(err ? 'no word the network works — asking anyway' : 'new network works — redialling peers, asking for more');
      askForPeers(c, true);
      // Again shortly, for a tracker whose name still didn't resolve the first time.
      setTimeout(function () { if (current === c && network() === now) askForPeers(c, false); }, 8000);
    });
  })();
}, 3000).unref(); // the HTTP server keeps the service up; a test that loads this file still ends

function askForPeers(c, redial) {
  var e = c.engine, d = e.discovery;
  if (redial) loadPeers(c.hash).forEach(function (a) { e.connect(a); });
  try { if (d && d.tracker && d.tracker.update) d.tracker.update(); } catch (err) { /* asked at its next interval */ }
  try { if (d && d._dhtAnnounce) d._dhtAnnounce(); } catch (err) { /* asked at its next interval */ }
  if (c.v6) startV6(c);
  if (redial && c.shut) { c.shut(); c.shut = upnp(e.port); } // a new network's router
}

/** The file asked for: idx, the addon's own; s and e, the episode, and a, its number through the show (app/pick.js). */
function pick(files, q) {
  return choose(files, Number(q.idx === undefined ? -1 : q.idx), Number(q.s) || 0, Number(q.e) || 0, Number(q.a) || 0);
}

function json(res, code, body) {
  res.writeHead(code, { 'Content-Type': 'application/json', 'Access-Control-Allow-Origin': '*', 'Cache-Control': 'no-store' });
  res.end(JSON.stringify(body));
}

// The subtitles inside an .mkv, read out of the bytes as the player streams them — neither the browser's <video>
// nor the TVs' players show an MKV's own text tracks. Per file: its tracks, and every cue seen so far by track.
// ponytail: only what has streamed has cues (a jump ahead fills in as it plays); reading the whole file first would mean downloading it.
var embedded = {};
function subsOf(key) { return embedded[key] || (embedded[key] = { tracks: null, cues: {}, last: null }); }
var CLUSTER = Buffer.from('1f43b675', 'hex');
function clusterIn(b) {
  for (var i = b.indexOf(CLUSTER); i >= 0 && i + 20 <= b.length; i = b.indexOf(CLUSTER, i + 1)) {
    var first = i + 4 + Math.clz32(b[i + 4]) - 23; // past its size, 1–8 bytes long
    if (b[first] === 0xbf && b[first + 1] === 0x84) first += 6; // CRC-32
    if (b[i + 4] && b[first] === 0xe7) return i;
  }
  return -1;
}
// The film's first bytes as the player reads them, kept for its chapters: asked for again, they would set the torrent
// back to its start. ponytail: chapters behind more than this much of fonts and covers aren't found, as on Android.
var HEAD_BYTES = 2 * 1048576;
function keepHead(key, stream) {
  var s = subsOf(key), parts = [], n = 0;
  Object.keys(embedded).forEach(function (k) { if (k !== key) embedded[k].head = null; });
  stream.on('data', function (d) {
    if (n >= HEAD_BYTES) return;
    parts.push(d);
    n += d.length;
    if (!s.head || n > s.headSize) { s.head = parts; s.headSize = n; }
  });
}
function chaptersIn(key) { var s = embedded[key]; return s && s.head ? require('./audio/mkv').chaptersOf(Buffer.concat(s.head)) : []; }
/** from: where in the file [stream] begins. */
function tapSubtitles(key, stream, from) {
  var s = subsOf(key), t;
  if (from === 0) keepHead(key, stream);
  if (!SubtitleStream) return;
  try { t = s.last ? new SubtitleStream(s.last) : new SubtitleStream(); } catch (e) { return; }
  s.last = t;
  var dead = false;
  // Matroska: a track with no Language element is English.
  t.on('tracks', function (tracks) {
    s.tracks = tracks.map(function (x) { return { number: x.number, language: x.language || 'eng', name: x.name || '', type: x.type }; });
    marks();
  });
  // The track the film itself has on (no mark in the file means yes, as Media3 reads it on Android).
  function marks() { if (s.off && s.tracks) s.tracks.forEach(function (x) { x.def = !s.off[x.number]; }); }
  // The audio tracks too, from the same header: the browser's <video> doesn't list them.
  if (t.decoder) t.decoder.on('data', function (chunk) {
    if (chunk.id !== 0x1654AE6B || !chunk.Children) return; // Tracks
    var val = function (e, id) { for (var i = 0; i < e.Children.length; i++) if (e.Children[i].id === id) return e.Children[i].data; };
    s.audio = chunk.Children.filter(function (e) { return e.id === 0xAE && e.Children && val(e, 0x83) === 2; }) // TrackEntry, TrackType audio
      .map(function (e) { return { number: val(e, 0xD7), language: val(e, 0x22B59C) || 'eng', name: val(e, 0x536E) || '' }; });
    s.off = {};
    chunk.Children.forEach(function (e) { if (e.id === 0xAE && e.Children && val(e, 0x88) === 0) s.off[val(e, 0xD7)] = true; });
    // Blu-ray subtitles (PGS) are pictures: the reader above takes text only. The app draws them (app/pgs.js).
    var pgs = chunk.Children.filter(function (e) { return e.id === 0xAE && e.Children && String(val(e, 0x86)) === 'S_HDMV/PGS'; });
    s.pgs = s.pgs || {};
    pgs.forEach(function (e) {
      var n = val(e, 0xD7), enc = find(e, [0x6D80, 0x6240, 0x5034]); // ContentEncodings › ContentEncoding › ContentCompression
      s.pgs[n] = s.pgs[n] || { sets: [], seen: {}, want: false, zip: !!enc && !val(enc, 0x4254), strip: enc && val(enc, 0x4254) === 3 ? val(enc, 0x4255) : null };
    });
    s.tracks = (s.tracks || []).filter(function (x) { return x.type !== 'pgs'; }).concat(pgs.map(function (e) {
      return { number: val(e, 0xD7), language: val(e, 0x22B59C) || 'eng', name: val(e, 0x536E) || '', type: 'pgs' };
    }));
    marks();
  });
  var find = function (e, path) {
    for (var i = 0; e && i < path.length; i++) e = e.Children && e.Children.filter(function (c) { return c.id === path[i]; })[0];
    return e;
  };
  // A picked PGS track's display sets as they stream past, each once (a read back over them sends them again).
  // ponytail: kept in memory for the film, a few MB a track; only tracks the app asked for are kept.
  if (t.decoder) t.decoder.on('data', function (chunk) {
    var b = chunk.id === 0xA3 ? chunk : chunk.id === 0xA0 && chunk.Children ? chunk.Children.filter(function (c) { return c.id === 0xA1; })[0] : null;
    var tr = b && s.pgs && s.pgs[b.track];
    if (!tr || !tr.want || t._currentClusterTimecode == null) return;
    var ms = Math.round((b.value + t._currentClusterTimecode) * t.timecodeScale);
    if (tr.seen[ms]) return;
    var data = Buffer.from(b.payload);
    try { if (tr.zip) data = zlib.inflateSync(data); } catch (e) { return; }
    if (tr.strip) data = Buffer.concat([Buffer.from(tr.strip), data]);
    tr.seen[ms] = true;
    tr.sets.push([ms, data.toString('base64')]);
  });
  t.on('subtitle', function (c, n) { (s.cues[n] = s.cues[n] || {})[c.time] = [c.time, c.duration, c.text]; });
  t.on('error', function () { dead = true; }); // a parse that goes wrong stops reading subtitles, never the film
  t.resume(); // its passed-through bytes are not wanted: the film goes to the player straight from the torrent
  // After a jump the reader waits for a Cluster, but knows only those that start with their time: FFmpeg's start with a
  // checksum. So the Cluster is found here, also where two chunks meet, and it reads on from there.
  var seen = Buffer.alloc(0);
  stream.on('data', function (chunk) {
    if (dead) return;
    if (t.unstable) {
      seen = Buffer.concat([seen, chunk]);
      var at = clusterIn(seen);
      if (at < 0) { seen = seen.slice(-20); return; }
      t.unstable = false;
      chunk = seen.slice(at);
      seen = null;
    }
    try { t.write(chunk); } catch (e) { dead = true; }
  });
  stream.on('end', function () { if (!dead) t.end(); });
}

// torrent-stream puts every open read's whole range first in line and takes turns among them. The player opens
// the file at its start, then reads again where the film resumes or is jumped to, without closing the first read:
// half the swarm went on fetching the start, and the ring sat at 99% while the piece the film was on waited.
// The newest read leads, as Android's piece deadlines do; older ones fetch only what's left over.
function lead(engine, before, stream) {
  var mine = null, i;
  for (i = 0; i < engine.selection.length; i++) if (before.indexOf(engine.selection[i]) < 0) mine = engine.selection[i];
  if (!mine) return;
  // The pieces fetched ahead (prefetch) keep their turn: the player is about to ask for them too.
  for (i = 0; i < engine.selection.length; i++) if (engine.selection[i] !== mine && !engine.selection[i].ahead) engine.selection[i].priority = 0;
  engine.selection.splice(engine.selection.indexOf(mine), 1);
  engine.selection.unshift(mine);
  // torrent-stream lets go of a read's range only at the first priority, so a read put back is let go of here.
  var gone = function () { var at = engine.selection.indexOf(mine); if (at >= 0 && !mine.priority) engine.selection.splice(at, 1); };
  stream.on('close', gone);
  stream.on('end', gone);
  stream.on('error', gone);
}

// What the player reads before its first frame, one piece after another as it asks: the start (the header), an
// MKV's end (its index — Chromium and AVPlay both read it first) and the resume spot. Big packs have 16 MB pieces,
// so that chain took half a minute. As Android's piece deadlines, they are all asked for at once, as the film opens.
// later: it is the next episode's (TorrentStream.kt's prefetch), fetched with what the one playing leaves over.
var RUN = 2 * 1024 * 1024; // what the player reads at each spot before it moves on
function prefetch(engine, file, at, later) {
  var spots = [0];
  if (/\.mkv$/i.test(file.name)) spots.push(Math.max(0, file.length - RUN));
  if (at > 0 && at < 1) spots.push(Math.floor(file.length * at));
  spots.forEach(function (pos) { ahead(engine, file, pos, pos + RUN, later); });
}
function ahead(engine, file, from, to, later) {
  to = Math.min(to, file.length);
  if (from >= to) return;
  var before = engine.selection.slice();
  var s = file.createReadStream({ start: from, end: to - 1 });
  engine.selection.forEach(function (x) { if (before.indexOf(x) < 0) { x.ahead = true; if (later) x.priority = 0; } });
  s.on('error', function () {});
  s.resume();
}
// How much is made ready of a film whose page is on show, from where it would begin: at once, and once the page was
// stayed on, as on the phone. The film watched last is still on the disk beside it: an eighth of a small budget at most.
// Calibration knobs.
var WARM = 8 * 1048576, WARM_STAYED = Math.min(24 * 1048576, BUDGET / 8 || Infinity);

function serveFile(req, res, file, key) {
  var size = file.length;
  var ext = (file.name.split('.').pop() || '').toLowerCase();
  var headers = { 'Content-Type': MIME[ext] || 'application/octet-stream', 'Accept-Ranges': 'bytes', 'Access-Control-Allow-Origin': '*' };
  var m = /bytes=(\d*)-(\d*)/.exec(req.headers.range || '');
  var start = 0, end = size - 1;
  if (m) {
    if (m[1]) start = Number(m[1]);
    if (m[2]) end = Math.min(Number(m[2]), size - 1);
    if (!m[1] && m[2]) { start = size - Number(m[2]); end = size - 1; }
    if (start >= size || start > end) {
      res.writeHead(416, { 'Content-Range': 'bytes */' + size });
      return res.end();
    }
    headers['Content-Range'] = 'bytes ' + start + '-' + end + '/' + size;
  }
  headers['Content-Length'] = end - start + 1;
  res.writeHead(m ? 206 : 200, headers);
  if (req.method === 'HEAD') return res.end();
  // Where the player reads: what the loading ring measures, and what it waits for before it plays. Not its look at an
  // MKV's index at the end, with the film itself still to come: that said the film was all in.
  var c = current, film = c && !(c.at && c.at.file === file && start > size * 0.98);
  if (film) { c.at = { file: file, pos: start }; stay(c); }
  var at = film && c.at;
  var engine = current && current.engine;
  var before = engine ? engine.selection.slice() : [];
  var stream = file.createReadStream({ start: start, end: end });
  if (current) { current.reader = stream; trim(current); } // the rolling cache counts from the newest read
  if (engine) lead(engine, before, stream);
  var asked = Date.now();
  stream.once('data', function () { console.log('read ' + (start / 1048576).toFixed(1) + ' MB of ' + (size / 1048576).toFixed(0) + ': first bytes in ' + (Date.now() - asked) + ' ms'); });
  stream.pipe(res);
  if (ext === 'mkv' && end - start >= 65535) tapSubtitles(key, stream, start); // less is the sound converter finding its way
  // A read that got all it asked for has only 'finish' on older Nodes; the converter reads the film in such pieces.
  var over = false;
  var done = function () {
    if (over) return;
    over = true;
    stream.destroy();
    if (at && c === current && c.at === at) goOn(c, stream._piece); // nothing newer reads the film
  };
  res.on('close', done);
  res.on('finish', done);
}

function stats() {
  if (!current) return { open: false };
  current.asked = Date.now();
  var e = current.engine, swarm = e.swarm;
  var have = 0;
  if (e.torrent && e.bitfield) for (var i = 0; i < e.torrent.pieces.length; i++) if (e.bitfield.get(i)) have++;
  // As Android's ring: the bytes in hand straight on from where the player reads, not everything downloaded —
  // that counted pieces the player wasn't on and sat at 99% while the one it needed never came.
  var at = current.at, ahead = null, left = null, edge = null, on = reading(current);
  // How far into the film all is in from where the player is now. [ahead] counts from where its read began, whose pieces
  // a rolling cache has let go of by then.
  if (at && on != null && e.torrent && e.bitfield) {
    while (e.bitfield.get(on)) on++;
    edge = Math.max(0, Math.min(on * e.torrent.pieceLength - at.file.offset, at.file.length));
  }
  if (at && e.torrent && e.bitfield) {
    var len = e.torrent.pieceLength, from = at.file.offset + at.pos, stop = at.file.offset + at.file.length;
    var p = Math.floor(from / len);
    while (p * len < stop && e.bitfield.get(p)) p++;
    // and the blocks in from the piece still coming (patch.js), as the player is handed them
    var off = Math.max(0, from - p * len), part = p * len < stop && e.partial && e.partial(p, off);
    ahead = Math.max(0, Math.min(p * len + (part ? off + part.length : 0), stop) - from);
    left = stop - from;
  }
  return {
    ahead: ahead,
    left: left,
    edge: edge,
    open: true,
    hash: current.hash,
    ready: !current.ready,
    peers: swarm.wires.length,
    seeds: e.torrent ? swarm.wires.filter(function (w) { return seeds(w, e.torrent.pieces.length); }).length : 0,
    down: Math.round(swarm.downloadSpeed()),
    downloaded: swarm.downloaded,
    pieces: e.torrent ? e.torrent.pieces.length : 0,
    have: have,
    mem: Math.round(process.memoryUsage().rss / 1048576) // MB: what the service holds, for a TV short of memory
  };
}

/* ---------- Subtitle files found online: fetched here, unzipped (SubDL sends ZIPs) ---------- */
// Through mkv.js's open: redirects followed, and Samsung's old Node given today's certificate authorities.
function fetchBuf(url, cb) {
  require('./audio/mkv').open(url, null, null, function (e, r, at, req) {
    if (e) return cb(e);
    if (r.statusCode !== 200) { r.resume(); return cb(new Error('HTTP ' + r.statusCode)); }
    var parts = [], n = 0;
    r.on('data', function (d) { n += d.length; if (n > 10 * 1024 * 1024) { req.abort(); return cb(new Error('too big')); } parts.push(d); });
    r.on('end', function () { cb(null, Buffer.concat(parts)); });
    r.on('aborted', function () { cb(new Error('cut off')); });
  });
}
var SUB_FILE = /\.(srt|vtt|ass|ssa|sub)$/i;
// The first subtitle file in a ZIP, by its central directory; null when there is none.
function unzipFirst(buf) {
  var end = -1, i;
  for (i = buf.length - 22; i >= Math.max(0, buf.length - 65557); i--) if (buf.readUInt32LE(i) === 0x06054b50) { end = i; break; }
  if (end < 0) return null;
  var count = buf.readUInt16LE(end + 10), at = buf.readUInt32LE(end + 16);
  for (i = 0; i < count && at + 46 <= buf.length; i++) {
    if (buf.readUInt32LE(at) !== 0x02014b50) return null;
    var method = buf.readUInt16LE(at + 10), size = buf.readUInt32LE(at + 20);
    var nameLen = buf.readUInt16LE(at + 28), skip = nameLen + buf.readUInt16LE(at + 30) + buf.readUInt16LE(at + 32);
    var name = buf.toString('utf8', at + 46, at + 46 + nameLen), local = buf.readUInt32LE(at + 42);
    at += 46 + skip;
    if (!SUB_FILE.test(name)) continue;
    var from = local + 30 + buf.readUInt16LE(local + 26) + buf.readUInt16LE(local + 28);
    var data = buf.slice(from, from + size);
    if (method === 0) return data;
    if (method === 8) return zlib.inflateRawSync(data);
    return null;
  }
  return null;
}

/* ---------- KeyDrop.kt: a key, a link or the phone's whole library sent from a phone ---------- */
// While open, a second server on the home network serves one small page at an address holding a one-time code
// (the QR on the TV), and the page posts the text back. The phone's request waits while the app checks it, so the
// phone hears how it went. Nothing goes through the internet; a wrong code gets nothing.
// ponytail: plain HTTP on the home network, as any TV's own pairing page is; TLS would need a certificate the phone trusts.
var drop = null; // { server, token, address, what, app, all, asks, queue: [{id, key, res}], waiting: [res], seq }
function lanAddress() {
  var nets = os.networkInterfaces(), out = null;
  Object.keys(nets).forEach(function (k) {
    nets[k].forEach(function (a) {
      var v4 = a.family === 'IPv4' || a.family === 4; // Node 18 said 4 for a while
      if (!out && v4 && !a.internal && /^(10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.)/.test(a.address)) out = a.address;
    });
  });
  return out;
}
function esc(s) { return String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;'); }
function dropPage(title, body) {
  return '<!doctype html><html><head><meta charset=utf-8>\n<meta name=viewport content="width=device-width,initial-scale=1"><title>Watchly TV · ' + esc(title) + '</title><style>\n' +
    'body{margin:0;padding:28px 20px;background:#0b0b0d;color:#f2f2f2;font:16px/1.45 system-ui,sans-serif}\n' +
    'h1{font-size:22px;margin:0 0 6px}small{color:#8a8a90}label{display:block;margin:18px 0 10px;color:#c9c9cf}\n' +
    'input{box-sizing:border-box;width:100%;padding:14px;border-radius:10px;border:1px solid #333;background:#16161a;color:#fff;font:15px ui-monospace,monospace}\n' +
    'button{margin-top:14px;width:100%;padding:14px;border:0;border-radius:10px;background:#e50914;color:#fff;font-size:16px;font-weight:600}\n' +
    '.note{padding:12px 14px;border-radius:10px;background:#1c1c22;color:#f2f2f2}\n' +
    '.app{display:block;margin-top:18px;padding:14px;border-radius:10px;background:#e50914;color:#fff;font-weight:600;text-align:center;text-decoration:none}</style></head><body><small>Watchly TV</small><h1>' +
    esc(title) + '</h1>' + body + '</body></html>';
}
function dropForm(d, note) {
  var what = d.what.charAt(0).toUpperCase() + d.what.slice(1);
  // A sign-in to the viewer's media server, or one by email, typed on the phone, whose password manager can fill it. The
  // password is never written back into the page.
  if (d.login) return dropPage(what, (note ? '<p class=note>' + esc(note) + '</p>' : '') +
    '<form method=post action="/' + d.token + '"><label for=e>Sign in here and the TV signs in. It goes from this phone to the TV, and from the TV only to the service.</label>' +
    '<p><small>This page talks to the TV over your home Wi-Fi without encryption. Use it on your own network, not on public or shared Wi-Fi.</small></p>' +
    (d.email ? '' : '<input name=address autocomplete=off autocapitalize=off spellcheck=false placeholder="Server address" value="' + esc(d.login.address) + '" style="margin-bottom:10px">') +
    '<input id=e name=user autocomplete=username autocapitalize=off spellcheck=false ' + (d.email ? 'type=email placeholder=Email' : 'placeholder=Username') + ' value="' + esc(d.login.user) + '" autofocus>' +
    '<input name=password type=password autocomplete=current-password placeholder=Password style="margin-top:10px"><button>Sign in</button></form>');
  return dropPage(what, (note ? '<p class=note>' + esc(note) + '</p>' : '') +
    (d.app ? '<a class=app href="watchly://tv-addons?to=' + encodeURIComponent(d.address) + (d.all ? '&all=1' : '') + (d.asks ? '&what=' + encodeURIComponent(d.asks) : '') + '">' + esc(d.app) + '</a>' +
      '<p><small>Opens Watchly on this phone, which asks before it sends anything.</small></p>' : '') +
    '<form method=post action="/' + d.token + '"><label for=k>' + (d.app ? 'Or paste' : 'Paste') + ' your ' + esc(d.what) + ', then Save. It goes straight to the TV.</label>' +
    '<input id=k name=key autocomplete=off autocapitalize=off spellcheck=false autofocus><button>Save</button></form>' +
    // The whole library, both ways: the TV's as a file for this phone to keep, and one kept before put back on the TV.
    (d.backup ? '<a class=app download href="/' + d.token + '/backup">Save a backup to this phone</a>' : '') +
    (d.all ? '<form method=post action="/' + d.token + '" onsubmit="return !!b.value"><label for=f>Or choose a backup file. It replaces what is on the TV.</label>' +
      '<input type=hidden name=key id=b><input type=file id=f onchange="var r=new FileReader();r.onload=function(){b.value=r.result};r.readAsText(this.files[0])"><button>Restore</button></form>' : ''));
}
function dropAnswer(res, html, code) {
  res.writeHead(code || 200, { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store', Connection: 'close' });
  res.end(html);
}
function dropHand(d) { // the next thing the phone sent, to an app that is asking
  while (d.waiting.length && d.queue.some(function (q) { return !q.handed; })) {
    var q = d.queue.filter(function (x) { return !x.handed; })[0];
    q.handed = true;
    json(d.waiting.shift(), 200, { id: q.id, key: q.key });
  }
}
function dropClose() {
  var d = drop;
  drop = null;
  if (!d) return;
  d.waiting.forEach(function (r) { json(r, 200, { closed: true }); });
  d.queue.forEach(function (q) { if (q.res) dropAnswer(q.res, dropForm(d, 'The TV closed this. Scan the code on the TV again.')); });
  try { d.server.close(); } catch (e) { /* already shut */ }
}
function dropOpen(q, cb) {
  dropClose();
  var ip = lanAddress();
  if (!ip) return cb(new Error('The TV isn’t on a home network'));
  var d = { token: require('crypto').randomBytes(12).toString('hex'), what: String(q.what || 'key'), app: q.app || null, all: q.all === '1', asks: q.asks || null, login: q.login ? { address: '', user: '' } : null, email: q.login === 'email', queue: [], waiting: [], seq: 0 };
  d.server = http.createServer(function (req, res) {
    if (d.backup && req.method === 'GET' && req.url === '/' + d.token + '/backup') {
      res.writeHead(200, { 'Content-Type': 'application/json', 'Content-Disposition': 'attachment; filename="watchly-backup-' + new Date().toISOString().slice(0, 10) + '.json"', 'Cache-Control': 'no-store', Connection: 'close' });
      return res.end(d.backup);
    }
    if (req.url.split('?')[0] !== '/' + d.token) return dropAnswer(res, dropPage('Nothing here', '<p>This link isn’t open on the TV any more. Scan the code on the TV again.</p>'), 404);
    if (req.method === 'GET') return dropAnswer(res, dropForm(d));
    if (req.method !== 'POST') return dropAnswer(res, dropPage('Not that', '<p>Open the page from the QR code on the TV.</p>'), 405);
    // Room for an addon link with its whole config (kilobytes), or the phone's whole library.
    var cap = d.all ? 8 << 20 : 65536, parts = [], n = 0, over = false;
    req.on('data', function (c) { n += c.length; if (n > cap) over = true; else parts.push(c); });
    req.on('end', function () {
      if (drop !== d) return dropAnswer(res, dropForm(d, 'The TV closed this. Scan the code on the TV again.'));
      if (over) return dropAnswer(res, dropForm(d, 'That’s too much to send.'));
      var sent = require('querystring').parse(Buffer.concat(parts).toString('utf8')), of = function (k) { return typeof sent[k] === 'string' ? sent[k] : ''; };
      if (d.login) d.login = { address: of('address').trim(), user: of('user').trim() };
      var key = d.login ? JSON.stringify({ address: d.login.address, user: d.login.user, password: of('password') }) : of('key').trim();
      if (!key) return dropAnswer(res, dropForm(d, 'Paste it first.'));
      var item = { id: ++d.seq, key: key, res: res };
      d.queue.push(item);
      // The app answers with what to tell the phone; if it never does, the phone hears so.
      item.timer = setTimeout(function () { if (item.res) { dropAnswer(item.res, dropForm(d, 'The TV didn’t answer. Is Watchly open on it?')); item.res = null; } }, 60000);
      dropHand(d);
    });
  });
  d.server.on('error', function (e) { if (drop === d) drop = null; cb(e); cb = function () {}; });
  d.server.listen(0, ip, function () {
    d.address = 'http://' + ip + ':' + d.server.address().port + '/' + d.token;
    drop = d;
    cb(null, d.address);
  });
}

/** YouTube's own player, the one way a trailer may be shown: it refuses a page with no address, as the app's is. title.js frames
 *  this one; it asks 'toggle' or a number of seconds, and is told 'ready', 'playing', 'ended' or 'refused'. */
function trailerPage(id) {
  return '<!DOCTYPE html><html><head><style>body{margin:0;background:#000;overflow:hidden}iframe,#p{display:block;border:0;width:100vw;height:100vh}</style></head><body><div id="p"></div><script>' +
    'var p;function say(w){parent.postMessage(w,"*")}' +
    'function onYouTubeIframeAPIReady(){p=new YT.Player("p",{videoId:"' + id + '",playerVars:{autoplay:1,playsinline:1,rel:0,fs:0,disablekb:1,origin:location.origin},events:{' +
    'onReady:function(){say("ready");p.playVideo()},onStateChange:function(e){if(e.data===1)say("playing");if(e.data===0)say("ended")},onError:function(){say("refused")}}})}' +
    'addEventListener("message",function(e){if(e.source!==parent||!p||!p.seekTo)return;' +
    'if(e.data==="toggle"){if(p.getPlayerState()===1)p.pauseVideo();else p.playVideo()}else if(typeof e.data==="number")p.seekTo(Math.max(0,p.getCurrentTime()+e.data),true)});' +
    'document.addEventListener("visibilitychange",function(){if(document.hidden&&p&&p.pauseVideo)p.pauseVideo()});' + // off the screen, it is silent
    '</script><script src="https://www.youtube.com/iframe_api" onerror="say(\'refused\')"></script></body></html>';
}

var server = http.createServer(function (req, res) {
  var remote = (req.socket.remoteAddress || '').replace(/^::ffff:/, '');
  // Only this TV's own app may ask: anything on the home network gets nothing.
  if (remote !== '127.0.0.1' && remote !== '::1' && !process.env.WATCHLY_ANY_HOST) return json(res, 403, { error: 'loopback only' });
  var u = require('url').parse(req.url, true);
  var parts = u.pathname.split('/').filter(Boolean);
  if (req.method === 'OPTIONS') {
    res.writeHead(204, { 'Access-Control-Allow-Origin': '*', 'Access-Control-Allow-Headers': 'Range' });
    return res.end();
  }
  if (u.pathname === '/status') return json(res, 200, { ok: true, version: 1 });
  if (u.pathname === '/stats') return json(res, 200, stats());
  if (parts[0] === 'remote') return phone.serve(req, res, parts[1], lanAddress()); // a phone as the TV's remote: remote.js
  if (u.pathname === '/stop') phone.close();
  // /storage  →  { auto, most }, in MB: what one film takes here unless told otherwise, and the most it may; 0: no telling.
  if (u.pathname === '/storage') return freeSpace(function (free) { json(res, 200, { auto: AUTO / 1048576, most: free == null ? 0 : Math.max(0, Math.floor((kept() + free - SPARE) / 1048576)) }); });
  if (u.pathname === '/stop' && sound) sound.stop();
  if (u.pathname === '/stop') return stop(function () { json(res, 200, { ok: true }); }, true); // the app is closing
  // Sound a TV can't play (DTS, TrueHD, FLAC), as Dolby Digital: service/audio/, whose encoder runs in the app (sound.js).
  // /audio/tracks?url=  →  { tracks, chapters }: an .mkv's sound tracks, whatever server it is on.
  // /audio/open?url=&track=[&convert=1][&ahead=s]  →  { id, path }: the film at {path}/media.mkv, with that track its
  // only sound — as it is, or converted. One at a time. /audio/stop?id=
  if (parts[0] === 'audio' || parts[0] === 'audio-transcode') {
    if (!sound) return json(res, 501, { error: 'no sound converter on this TV' });
    if (sound.handle(req, res)) return;
    var no = function (e) { json(res, 422, { error: String(e && e.message || e) }); };
    if (parts[1] === 'stop') return json(res, 200, { ok: sound.stop(u.query.id) });
    if (parts[1] === 'tracks') return sound.soundTracks(u.query.url).then(function (t) { json(res, 200, t); }, no);
    if (parts[1] === 'open') return sound.createSession({ url: u.query.url, track: Number(u.query.track), convert: u.query.convert === '1', ahead: u.query.ahead }).then(function (s) { json(res, 200, s); }, no);
  }
  if (u.pathname === '/link') return require('./link').serve(req, res, u.query);
  if (u.pathname === '/trailer') {
    if (!/^[A-Za-z0-9_-]{11}$/.test(u.query.v)) return json(res, 400, { error: 'no video' });
    res.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8', 'Referrer-Policy': 'origin' });
    return res.end(trailerPage(u.query.v));
  }
  // /swarm?hashes=a,b  →  { hash: seeders }, as the trackers count them now.
  if (u.pathname === '/swarm') return require('./swarm')(TRACKERS, String(u.query.hashes || '').split(','), function (seeds) { json(res, 200, seeds); });
  if (u.pathname === '/plugin/fetch') return require('./relay').serve(req, res);
  // /subfile?url=  →  { data }: a subtitle file found online, unzipped, its bytes in base64 (data.js's subText reads them).
  if (u.pathname === '/subfile') {
    if (!/^https?:\/\//.test(u.query.url || '')) return json(res, 400, { error: 'no url' });
    return fetchBuf(u.query.url, function (err, buf) {
      if (err) return json(res, 502, { error: err.message });
      var zip = buf.length > 4 && buf.readUInt32LE(0) === 0x04034b50;
      var file = zip ? unzipFirst(buf) : buf;
      if (!file) return json(res, 422, { error: 'no subtitles in it' });
      json(res, 200, { data: file.toString('base64') });
    });
  }
  // The phone page: /drop/open?what=&app=&all=1&asks=&login=1 (or email)  →  { url } for the QR; /drop/next  →  { id, key }, or {}
  // after 25 s (ask again); /drop/answer?id=&said=  tells the phone; /drop/close.
  if (u.pathname === '/drop/open') return dropOpen(u.query, function (err, url) { json(res, err ? 503 : 200, err ? { error: err.message } : { url: url }); });
  // POST /drop/backup: this TV's library as a file, for the page to hand to the phone.
  if (u.pathname === '/drop/backup' && req.method === 'POST') {
    var bits = [], much = 0;
    req.on('data', function (c) { much += c.length; if (much <= 8 << 20) bits.push(c); });
    req.on('end', function () { if (drop && much <= 8 << 20) drop.backup = Buffer.concat(bits); json(res, 200, { ok: true }); });
    return;
  }
  if (u.pathname === '/drop/close') { dropClose(); return json(res, 200, { ok: true }); }
  if (u.pathname === '/drop/next') {
    var d = drop;
    if (!d) return json(res, 200, { closed: true });
    d.waiting.push(res);
    var t = setTimeout(function () { var at = d.waiting.indexOf(res); if (at >= 0) { d.waiting.splice(at, 1); json(res, 200, {}); } }, 25000);
    res.on('close', function () { clearTimeout(t); var at = d.waiting.indexOf(res); if (at >= 0) d.waiting.splice(at, 1); });
    return dropHand(d);
  }
  if (u.pathname === '/drop/answer') {
    var item = drop && drop.queue.filter(function (q) { return q.id === Number(u.query.id); })[0];
    if (item && item.res) { clearTimeout(item.timer); dropAnswer(item.res, dropForm(drop, u.query.said || 'Saved.')); item.res = null; }
    if (drop) drop.queue = drop.queue.filter(function (q) { return q.res; });
    return json(res, 200, { ok: true });
  }

  var hash = (parts[0] || '').toLowerCase();
  if (!/^[0-9a-f]{40}$/.test(hash)) return json(res, 404, { error: 'not found' });
  var trackers = [].concat(u.query.tr || []).filter(function (t) { return /^(udp|https?):\/\//.test(t); });
  if (u.query.x !== '0') trackers = TRACKERS.concat(trackers); // x=0: Settings → Extra trackers is off

  // /{hash}/create?idx=&s=&e=&a=&tr=&cap=  →  { files, idx }: waits for the file list from peers. idx under 0: no video, or (-2)
  // the viewer is asked which.
  if (parts[1] === 'create') {
    return open(hash, trackers, function (err, engine) {
      if (err) return json(res, 504, { error: err.message });
      wanted = (Number(u.query.cap) || 0) * 1048576;
      if (current) { current.at = null; fit(current); } // opened again: not where it was left
      var idx = pick(engine.files, u.query);
      if (idx >= 0) prefetch(engine, engine.files[idx], Number(u.query.at) || 0); // at: where it resumes, 0–1
      json(res, 200, {
        idx: idx,
        files: engine.files.map(function (f) { return { name: f.name, length: f.length }; })
      });
    });
  }
  // /{hash}/warm?idx=&s=&e=&at=&tr=  →  at once: the film Play would open, made ready while its page is on show — peers,
  // file list, what a player reads first, and more of its start behind that; &stayed=1, a while later: more again.
  // The app asks only while nothing plays. /{hash}/cool: the page has gone.
  if (parts[1] === 'warm') {
    json(res, 200, { ok: true });
    return open(hash, trackers, function (err, engine) {
      if (err || !current || current.engine !== engine || !current.warm) return; // played meanwhile: the player says what it wants
      var i = pick(engine.files, u.query);
      if (i < 0) return;
      var file = engine.files[i], at = Number(u.query.at) || 0, from = at > 0 && at < 1 ? Math.floor(file.length * at) : 0;
      if (u.query.stayed) return ahead(engine, file, from + WARM, from + WARM_STAYED, true);
      prefetch(engine, file, at);
      ahead(engine, file, from + RUN, from + WARM, true);
    }, true);
  }
  if (parts[1] === 'cool') {
    if (current && current.warm && current.hash === hash) stop();
    return json(res, 200, { ok: true });
  }
  // /{hash}/next?idx=&s=&e=  →  the next episode of the pack that is playing: its start, fetched behind this one.
  if (parts[1] === 'next') {
    var pack = current && current.hash === hash && !current.ready ? current.engine : null;
    var n = pack ? pick(pack.files, u.query) : -1;
    if (n >= 0) prefetch(pack, pack.files[n], 0, true);
    return json(res, 200, { ok: n >= 0 });
  }
  // /{hash}/{idx}/subs  →  { tracks, chapters }; ?track=n  →  { tracks, cues: [[ms, ms, text]] }: the file's own, as read so far.
  var idx = Number(parts[1]);
  if (parts[2] === 'subs') {
    var s = embedded[hash + '/' + idx] || { tracks: null, cues: {} };
    // A PGS track: kept from the first ask on, and sent from the `since`-th set, as the sets run to megabytes.
    var pg = s.pgs && s.pgs[u.query.track];
    if (pg) {
      pg.want = true;
      return json(res, 200, { tracks: s.tracks, audio: s.audio || null, count: pg.sets.length, sets: pg.sets.slice(Number(u.query.since) || 0) });
    }
    if (!u.query.track) return json(res, 200, { tracks: s.tracks, audio: s.audio || null, chapters: chaptersIn(hash + '/' + idx) });
    var got = s.cues[u.query.track] || {};
    return json(res, 200, { tracks: s.tracks, audio: s.audio || null, cues: Object.keys(got).map(function (k) { return got[k]; }) });
  }
  // /{hash}/{idx}  →  the file, with byte ranges, waiting on pieces as they land.
  open(hash, trackers, function (err, engine) {
    if (err) return json(res, 504, { error: err.message });
    var file = engine.files[idx];
    if (!file) return json(res, 404, { error: 'no such file' });
    serveFile(req, res, file, hash + '/' + idx);
  });
});

function start(cb) {
  if (server.listening) return cb && cb(null, PORT);
  server.once('error', function (e) { if (cb) cb(e); });
  // All interfaces only when asked (to try the TV app from another device); loopback otherwise.
  server.listen(PORT, process.env.WATCHLY_ANY_HOST ? '0.0.0.0' : '127.0.0.1', function () { if (cb) cb(null, PORT); });
}

// stop: the app has closed, and a phone is no remote for it any more.
module.exports = { start: start, stop: function (done, keep) { phone.close(); stop(done, keep); }, rewindBytes: rewindBytes, budgetFor: budgetFor, port: PORT, tapSubtitles: tapSubtitles, subsOf: subsOf, chaptersIn: chaptersIn, lead: lead, unzipFirst: unzipFirst };

if (require.main === module) {
  start(function (err) {
    if (err) throw err;
    console.log('Watchly torrent service on http://127.0.0.1:' + PORT + '  (cache ' + CACHE + ')');
  });
}
