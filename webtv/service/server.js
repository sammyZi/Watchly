// Watchly's torrent streamer for LG and Samsung TVs: a loopback HTTP server the player reads like any file.
// ES5 only — Samsung's Tizen 5.5 runs services on Node 4.
// Run it on a PC with `node service/server.js` to test the TV app in a desktop browser.
'use strict';
var fs = require('fs');
var http = require('http');
var os = require('os');
var path = require('path');
var torrentStream = require('torrent-stream');
var SubtitleStream = null;
try { SubtitleStream = require('matroska-subtitles').SubtitleStream; } catch (e) { /* no MKV subtitles on this TV; films still play */ }

var PORT = Number(process.env.WATCHLY_PORT) || 6987;
var CACHE = process.env.WATCHLY_CACHE || path.join(os.tmpdir(), 'watchly-torrents');
var VIDEO = /\.(mkv|mp4|m4v|avi|mov|webm|ts|m2ts|wmv|flv|mpg|mpeg)$/i;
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
var PEERS_DIR = path.join(CACHE, 'peers');

// The peers a torrent last had, dialled first next time it opens: as Android's peer cache, a reopened film starts in seconds.
function loadPeers(hash) {
  try { return fs.readFileSync(path.join(PEERS_DIR, hash + '.peers'), 'utf8').split('\n').filter(Boolean); } catch (e) { return []; }
}
function savePeers(c) {
  var got = c.engine.swarm.wires.map(function (w) { return w.peerAddress; }).filter(Boolean);
  if (!got.length) return;
  var all = got.concat(loadPeers(c.hash).filter(function (a) { return got.indexOf(a) < 0; })).slice(0, 200);
  try {
    if (!fs.existsSync(PEERS_DIR)) { if (!fs.existsSync(CACHE)) fs.mkdirSync(CACHE); fs.mkdirSync(PEERS_DIR); }
    fs.writeFileSync(path.join(PEERS_DIR, c.hash + '.peers'), all.join('\n'));
  } catch (e) { /* no room: the trackers and the DHT find them again */ }
}

// ponytail: one torrent at a time, its files deleted when the next one opens or on /stop;
// a rolling cache like the Android TV app's when TVs run out of room on long films.
var current = null; // { hash, engine, ready: [callbacks] | null }

function stop(done) {
  var c = current;
  current = null;
  embedded = {};
  if (!c) return done && done();
  clearInterval(c.keep);
  savePeers(c);
  c.engine.remove(false, function () { c.engine.destroy(function () { if (done) done(); }); });
}

function open(hash, trackers, cb) {
  if (current && current.hash === hash) {
    if (current.ready) current.ready.push(cb); else cb(null, current.engine);
    return;
  }
  stop();
  var engine = torrentStream('magnet:?xt=urn:btih:' + hash, {
    path: path.join(CACHE, hash),
    trackers: trackers,
    connections: PEERS,
    // A peer that leaves a request unanswered this long is dropped and its piece asked of others. torrent-stream
    // waits 30 s: one dead peer holding the piece the player is on froze the film for that long, over and over.
    timeout: 12000,
    verify: false
  });
  var c = current = { hash: hash, engine: engine, ready: [cb] };
  loadPeers(hash).forEach(function (a) { engine.connect(a); });
  c.keep = setInterval(function () { savePeers(c); }, 30000);
  var fail = setTimeout(function () { finish(new Error('No peers sent the file list in 60 s')); }, 60000);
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

/** The file to play: the addon's own index, else the episode's, else the biggest video. */
function pick(files, idx, season, episode) {
  if (idx >= 0 && idx < files.length) return idx;
  var videos = files.map(function (f, i) { return { f: f, i: i }; }).filter(function (x) { return VIDEO.test(x.f.name); });
  if (!videos.length) return -1;
  if (season > 0 && episode > 0) {
    var re = new RegExp('(?:s0*' + season + '[ ._-]*e0*' + episode + '(?!\\d))|(?:\\b0*' + season + 'x0*' + episode + '(?!\\d))', 'i');
    var hit = videos.filter(function (x) { return re.test(x.f.name); });
    if (hit.length) videos = hit;
  }
  videos.sort(function (a, b) { return b.f.length - a.f.length; });
  return videos[0].i;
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
function tapSubtitles(key, stream) {
  var s = subsOf(key), t;
  if (!SubtitleStream) return;
  try { t = s.last ? new SubtitleStream(s.last) : new SubtitleStream(); } catch (e) { return; }
  s.last = t;
  var dead = false;
  // Matroska: a track with no Language element is English.
  t.on('tracks', function (tracks) {
    s.tracks = tracks.map(function (x) { return { number: x.number, language: x.language || 'eng', name: x.name || '', type: x.type }; });
  });
  // The audio tracks too, from the same header: the browser's <video> doesn't list them.
  if (t.decoder) t.decoder.on('data', function (chunk) {
    if (chunk.id !== 0x1654AE6B || !chunk.Children) return; // Tracks
    var val = function (e, id) { for (var i = 0; i < e.Children.length; i++) if (e.Children[i].id === id) return e.Children[i].data; };
    s.audio = chunk.Children.filter(function (e) { return e.id === 0xAE && e.Children && val(e, 0x83) === 2; }) // TrackEntry, TrackType audio
      .map(function (e) { return { number: val(e, 0xD7), language: val(e, 0x22B59C) || 'eng', name: val(e, 0x536E) || '' }; });
  });
  t.on('subtitle', function (c, n) { (s.cues[n] = s.cues[n] || {})[c.time] = [c.time, c.duration, c.text]; });
  t.on('error', function () { dead = true; }); // a parse that goes wrong stops reading subtitles, never the film
  t.resume(); // its passed-through bytes are not wanted: the film goes to the player straight from the torrent
  stream.on('data', function (chunk) { if (!dead) { try { t.write(chunk); } catch (e) { dead = true; } } });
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
  for (i = 0; i < engine.selection.length; i++) if (engine.selection[i] !== mine) engine.selection[i].priority = 0;
  engine.selection.splice(engine.selection.indexOf(mine), 1);
  engine.selection.unshift(mine);
  // torrent-stream lets go of a read's range only at the first priority, so a read put back is let go of here.
  var gone = function () { var at = engine.selection.indexOf(mine); if (at >= 0 && !mine.priority) engine.selection.splice(at, 1); };
  stream.on('close', gone);
  stream.on('end', gone);
  stream.on('error', gone);
}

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
  if (current) current.at = { file: file, pos: start }; // where the player reads: what the loading ring measures
  var engine = current && current.engine;
  var before = engine ? engine.selection.slice() : [];
  var stream = file.createReadStream({ start: start, end: end });
  if (engine) lead(engine, before, stream);
  stream.pipe(res);
  if (ext === 'mkv') tapSubtitles(key, stream);
  res.on('close', function () { stream.destroy(); });
}

function stats() {
  if (!current) return { open: false };
  var e = current.engine, swarm = e.swarm;
  var have = 0;
  if (e.torrent && e.bitfield) for (var i = 0; i < e.torrent.pieces.length; i++) if (e.bitfield.get(i)) have++;
  // As Android's ring: the bytes in hand straight on from where the player reads, not everything downloaded —
  // that counted pieces the player wasn't on and sat at 99% while the one it needed never came.
  var at = current.at, ahead = null, left = null;
  if (at && e.torrent && e.bitfield) {
    var len = e.torrent.pieceLength, from = at.file.offset + at.pos, stop = at.file.offset + at.file.length;
    var p = Math.floor(from / len);
    while (p * len < stop && e.bitfield.get(p)) p++;
    ahead = Math.max(0, Math.min(p * len, stop) - from);
    left = stop - from;
  }
  return {
    ahead: ahead,
    left: left,
    open: true,
    hash: current.hash,
    ready: !current.ready,
    peers: swarm.wires.length,
    down: Math.round(swarm.downloadSpeed()),
    downloaded: swarm.downloaded,
    pieces: e.torrent ? e.torrent.pieces.length : 0,
    have: have
  };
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
  if (u.pathname === '/stop') return stop(function () { json(res, 200, { ok: true }); });

  var hash = (parts[0] || '').toLowerCase();
  if (!/^[0-9a-f]{40}$/.test(hash)) return json(res, 404, { error: 'not found' });
  var trackers = [].concat(u.query.tr || []).filter(function (t) { return /^(udp|https?):\/\//.test(t); });
  if (u.query.x !== '0') trackers = TRACKERS.concat(trackers); // x=0: Settings → Extra trackers is off

  // /{hash}/create?idx=&s=&e=&tr=  →  { files, idx }: waits for the file list from peers.
  if (parts[1] === 'create') {
    return open(hash, trackers, function (err, engine) {
      if (err) return json(res, 504, { error: err.message });
      var idx = pick(engine.files, Number(u.query.idx === undefined ? -1 : u.query.idx), Number(u.query.s) || 0, Number(u.query.e) || 0);
      json(res, 200, {
        idx: idx,
        files: engine.files.map(function (f) { return { name: f.name, length: f.length }; })
      });
    });
  }
  // /{hash}/{idx}/subs[?track=n]  →  { tracks, cues: [[ms, ms, text]] }: the file's own subtitles, as read so far.
  var idx = Number(parts[1]);
  if (parts[2] === 'subs') {
    var s = embedded[hash + '/' + idx] || { tracks: null, cues: {} };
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

module.exports = { start: start, stop: stop, port: PORT, tapSubtitles: tapSubtitles, subsOf: subsOf, lead: lead };

if (require.main === module) {
  start(function (err) {
    if (err) throw err;
    console.log('Watchly torrent service on http://127.0.0.1:' + PORT + '  (cache ' + CACHE + ')');
  });
}
