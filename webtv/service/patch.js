// torrent-stream as Watchly needs it, its source edited as it loads (server.js) or is bundled (build.mjs):
// - How many blocks it asks one peer for at a time, as Nuvio's TV engine (Stremio's fork) does: 50 while one peer
//   is sending, falling to 5 by 30. A fixed 5 left a few far peers idle between answers — ~200 KB/s each.
// - opts.have: the pieces this film had when it was last open, taken as had without reading them back, so a film
//   resumed the next day starts from the disk (reading back every piece of a 50 GB pack took minutes).
// - A read gets the blocks of its piece as they land, not once the whole piece is in, and a piece is fetched from
//   where the player reads in it. Series packs have 16 MB pieces: before its first frame the player reads the
//   header, an MKV's index at the end and the resume spot — three whole pieces one after another, ~48 MB at 2 MB/s,
//   while each needs a few hundred KB. (A piece that then fails its hash was played unchecked: a rare glitch.)
// - A slow peer's block of a piece being read is handed to a fast one (torrent-stream's hotswap, which was broken).
// ES5: the Tizen 5.5 service runs Node 4.
'use strict';

function requestsFor(unchoked) {
  var r = 1 - Math.max(0, Math.min(1, (unchoked - 1) / 29));
  return Math.round(45 * Math.pow(r, 4) + 5);
}

var ENGINE = [
  ['var wires = swarm.wires\n',
    'var wires = swarm.wires\n  var maxRequests = function () { var u = 0; for (var k = 0; k < wires.length; k++) if (!wires[k].peerChoking) u++; ' +
    'return (' + requestsFor + ')(u) }\n'],
  // Counted once per pick of a peer's next blocks; the loop that fills it reads the local below.
  ['if (wire.requests.length >= MAX_REQUESTS) return true', 'var MAX_REQUESTS = maxRequests()\n      if (wire.requests.length >= MAX_REQUESTS) return true'],
  ['var secs = MAX_REQUESTS *', 'var secs = maxRequests() *'],
  ['if (opts.verify === false) return onready()',
    'if (opts.verify === false) {\n      (opts.have || []).forEach(function (i) { if (pieces[i]) { pieces[i] = null; engine.bitfield.set(i, true) } })\n' +
    '      return onready()\n    }'],
  ['    var reservations = torrent.pieces.map(function () {\n      return []\n    })\n',
    '    var reservations = torrent.pieces.map(function () {\n      return []\n    })\n' +
    '    var wanted = []\n' +
    // The latest read's place: it counts only while no block of the piece has been asked for.
    '    engine.want = function (index, from) { wanted[index] = Math.floor(from / piece.BLOCK_LENGTH) }\n' +
    '    engine.partial = function (index, from) {\n' +
    '      var p = pieces[index], b = Math.floor(from / piece.BLOCK_LENGTH), got = []\n' +
    '      if (!p || !p._buffer) return null\n' +
    '      while (b < p._chunks && p._buffer[b]) got.push(p._buffer[b++])\n' +
    '      return got.length ? Buffer.concat(got).slice(from % piece.BLOCK_LENGTH) : null\n' +
    '    }\n' +
    // An untouched piece starts at the wanted block; the blocks before it are handed out once the rest are.
    '    var reserveAt = function (p, index) {\n' +
    '      var from = wanted[index] | 0\n' +
    '      if (from > 0 && p.init() && !p._reservations && !p._cancellations.length) { p._reservations = Math.min(from, p._chunks); p._later = from }\n' +
    '      var r = p.reserve()\n' +
    '      if (r === -1 && p._later) { for (var b = p._later - 1; b >= 0; b--) p._cancellations.push(b); p._later = 0; r = p.reserve() }\n' +
    '      return r\n' +
    '    }\n'],
  ['var reservation = p.reserve()\n\n      if (reservation === -1 && hotswap && onhotswap(wire, index)) reservation = p.reserve()',
    'var reservation = reserveAt(p, index)\n\n      if (reservation === -1 && hotswap && onhotswap(wire, index)) reservation = reserveAt(p, index)'],
  // A fast peer takes a slow one's block of a piece being read — but torrent-piece has no BLOCK_SIZE, so it handed
  // back block 0 and the stuck block waited out the 30 s request timeout: the film sat still with 2 MB/s coming in.
  ['pieces[index].cancel((req.offset / piece.BLOCK_SIZE) | 0)', 'pieces[index].cancel((req.offset / piece.BLOCK_LENGTH) | 0)'],
  ['if (!p.set(reservation, block, wire)) return onupdatetick()',
    'if (!p.set(reservation, block, wire)) {\n' +
    '          if (critical[index]) engine.selection.forEach(function (s) { if (index >= s.from && index <= s.to) s.notify() })\n' +
    '          return onupdatetick()\n        }']
];

var FILE_STREAM = [
  ['  if (!this._engine.bitfield.get(this._piece)) return this._engine.critical(this._piece, this._critical)\n',
    '  if (!this._engine.bitfield.get(this._piece)) {\n' +
    '    this._engine.critical(this._piece, this._critical)\n' +
    '    if (this._engine.want) this._engine.want(this._piece, this._offset)\n' +
    '    var part = this._engine.partial && this._engine.partial(this._piece, this._offset)\n' +
    '    if (!part || !part.length) return\n' +
    '    if (this._missing < part.length) part = part.slice(0, this._missing)\n' +
    '    this._offset += part.length\n' +
    '    this._missing -= part.length\n' +
    // Read to its end while its first blocks are still out: the next read starts on the next piece.
    '    if (this._offset >= this._engine.torrent.pieceLength) { this._piece++; this._offset = 0 }\n' +
    '    this._reading = false\n' +
    '    this.push(part)\n' +
    '    if (!this._missing) this.push(null)\n' +
    '    return\n' +
    '  }\n']
];

/** The files edited, by the end of their path. */
var FILES = /torrent-stream[\\/](index|lib[\\/]file-stream)\.js$/;

/** A file of torrent-stream with Watchly's edits. Throws if a new version moved the code it edits. */
function patch(src, file) {
  var edits = /file-stream\.js$/.test(file || '') ? FILE_STREAM : ENGINE;
  src = src.replace(/\r\n/g, '\n');
  edits.forEach(function (e) {
    if (src.split(e[0]).length !== 2) throw new Error('torrent-stream changed: "' + e[0].trim().split('\n')[0] + '" not found once');
    src = src.replace(e[0], function () { return e[1]; });
  });
  return src;
}

module.exports = { patch: patch, requestsFor: requestsFor, FILES: FILES };
