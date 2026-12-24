// torrent-stream as Watchly needs it, its source edited as it loads (server.js) or is bundled (build.mjs):
// - How many blocks it asks one peer for at a time: 50 while one peer is sending, falling to 5 by 30, and never fewer
//   than a second and a half of what that peer sends, as libtorrent. A fixed 5 left far peers idle between answers —
//   ~200 KB/s each, however fast they were.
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

var REQUESTS_MOST = 64; // 1 MB on the way from one peer. Calibration knob.
var ENGINE = [
  ['var wires = swarm.wires\n',
    'var wires = swarm.wires\n  var maxRequests = function () { var u = 0; for (var k = 0; k < wires.length; k++) if (!wires[k].peerChoking) u++; ' +
    'return (' + requestsFor + ')(u) }\n'],
  // Counted once per pick of a peer's next blocks; the loop that fills it reads the local below.
  ['if (wire.requests.length >= MAX_REQUESTS) return true', 'var MAX_REQUESTS = Math.max(maxRequests(), Math.min(' + REQUESTS_MOST + ', Math.ceil(wire.downloadSpeed() * 1.5 / piece.BLOCK_LENGTH)))\n      if (wire.requests.length >= MAX_REQUESTS) return true'],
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
    '          return onupdatetick()\n        }'],
  // The DHT asked again every 5 minutes, not 15: a film past its first peers found no more for a quarter hour.
  // (Trackers keep the interval each one sets.)
  ['    port: DEFAULT_PORT,\n    announce: opts.trackers\n',
    '    port: DEFAULT_PORT,\n    intervalMs: 5 * 60 * 1000,\n    announce: opts.trackers\n'],
  // A piece part-way in is held in memory whole until it is in: 80 peers each on their own 4 MB piece ran a
  // 1.3 GB LG out of memory, over and over. At most 64 MB of pieces are open at once (4 at the least); the
  // rest wait until those finish. Pieces already in don't count, so the film still downloads far ahead.
  ['    var pieceRemainder = (torrent.length % pieceLength) || pieceLength\n',
    '    var pieceRemainder = (torrent.length % pieceLength) || pieceLength\n' +
    '    var OPEN_MAX = Math.max(4, Math.floor((opts.openBytes || 64 * 1024 * 1024) / pieceLength))\n' +
    // A piece played and let go of (store.js's rolling cache): it is fetched again if the film goes back to it.
    '    engine.forget = function (i) {\n' +
    '      if (!engine.bitfield.get(i)) return\n' +
    '      engine.bitfield.set(i, false)\n' +
    '      pieces[i] = piece(i === torrent.pieces.length - 1 ? pieceRemainder : pieceLength)\n' +
    '    }\n'],
  // engine.stopAt (server.js, with a rolling cache): nothing past it is fetched, but what a read is waiting on.
  ['        for (var j = next.from + next.offset; j <= next.to; j++) {\n          if (!wire.peerPieces[j] || !rank(j)) continue\n',
    '        var open = 0\n' +
    '        for (var j = next.from + next.offset; j <= next.to; j++) {\n' +
    '          if (!engine.bitfield.get(j) && ++open > OPEN_MAX) break\n' +
    '          if (engine.stopAt != null && j > engine.stopAt && !critical[j]) break\n' +
    '          if (!wire.peerPieces[j] || !rank(j)) continue\n'],
  // Its trackers and DHT, to be asked for peers again after a network switch (server.js).
  ['  var blocked = blocklist(opts.blocklist)\n', '  engine.discovery = discovery\n  var blocked = blocklist(opts.blocklist)\n']
];

// PEX (ut_pex), as libtorrent on Android: peers name the peers they know. Trackers and the DHT alone found
// fewer peers than the Android TV app; this takes the names in (none are sent back).
var PEX = [
  ['  return function (wire) {\n    var metadata = engine.metadata\n',
    '  return function (wire) {\n    var metadata = engine.metadata\n' +
    '    wire.on(\'extended\', function (id, ext) {\n' +
    '      if (id !== 2) return\n' +
    '      var msg\n' +
    '      try { msg = bncode.decode(ext) } catch (err) { return }\n' +
    '      var added = msg.added, added6 = msg.added6, i, port\n' +
    '      for (i = 0; added && i + 6 <= added.length; i += 6) {\n' +
    '        port = added.readUInt16BE(i + 4)\n' +
    '        if (port) engine.connect(added[i] + \'.\' + added[i + 1] + \'.\' + added[i + 2] + \'.\' + added[i + 3] + \':\' + port)\n' +
    '      }\n' +
    '      for (i = 0; added6 && i + 18 <= added6.length; i += 18) {\n' +
    '        port = added6.readUInt16BE(i + 16)\n' +
    '        if (port) engine.connect(\'[\' + added6.slice(i, i + 16).toString(\'hex\').match(/.{4}/g).join(\':\') + \']:\' + port)\n' +
    '      }\n' +
    '    })\n'],
  ['{m: {ut_metadata: 1}, metadata_size: metadata.length} : {m: {ut_metadata: 1}})',
    '{m: {ut_metadata: 1, ut_pex: 2}, metadata_size: metadata.length} : {m: {ut_metadata: 1, ut_pex: 2}})']
];

var FILE_STREAM = [
  ['  if (!this._engine.bitfield.get(this._piece)) return this._engine.critical(this._piece, this._critical)\n',
    '  if (!this._engine.bitfield.get(this._piece)) {\n' +
    '    this._engine.critical(this._piece, this._critical)\n' +
    '    if (this._engine.want) this._engine.want(this._piece, this._offset)\n' +
    // The piece before is still being read from disk (its _piece++ came first): its bytes go out first. A part
    // of this one pushed now made that read drop its whole piece, and a read to the end of a file never ended.
    '    if (this._notifying) return\n' +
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

// peer-wire-swarm read an address as host:port split at its colon, so an IPv6 peer ([2401:…]:6881) was dialled
// at a host of "[2401". The port is after the last colon, and the host's brackets go.
// A peer that takes our call and hangs up at the plain hello wants it encrypted: called straight back with swarm.secure
// (mse.js, set by server.js). And calls still ringing don't fill the peers' places: most addresses never answer, and
// each kept a place for 3 s, so a film's first peers came in turns of 80.
var RINGING = 60;
var SWARM = [
  ['	connection.on(\'connect\', function() {\n',
    '	connection.on(\'connect\', function() {\n		connection.answered = true;\n'],
  ['var onwire = function(swarm, connection, onhandshake, isServer) {', 'var onwire = function(swarm, connection, onhandshake, isServer, secret) {'],
  ['	connection.pipe(wire).pipe(connection);\n	return wire;\n',
    // A film left while a peer was still at its hello: the wire had ended, its connection went on and was joined to it, and
    // the first bytes ("write after end") ended the whole service on an LG's Node 8. The one goes with the other.
    '	wire.on(\'close\', function() { connection.destroy(); });\n	wire.on(\'error\', function() { connection.destroy(); });\n' +
    '	if (secret) swarm.secure(connection, wire, swarm.infoHash);\n	else connection.pipe(wire).pipe(connection);\n	return wire;\n'],
  ['		self._onwire(connection, wire);\n	});\n\n	wire.on(\'end\', function() {\n		peer.wire = null;\n',
    '		self._onwire(connection, wire);\n	}, false, peer.secret);\n\n	wire.on(\'end\', function() {\n		peer.wire = null;\n' +
    '		if (connection.answered && !peer.reconnect && !peer.secret && self.secure && !self._destroyed && self._peers[addr] === peer) {\n' +
    '			peer.secret = true;\n			peer.priority = 1;\n			if (!self._queues[1]) self._queues[1] = fifo();\n			return repush();\n		}\n'],
  ['	if (this.connections.length >= this.size || this.paused) return;\n',
    '	if (this.wires.length >= this.size || this.connections.length >= this.size + ' + RINGING + ' || this.paused) return;\n'],
  ['	var port = Number(addr.split(\':\')[1]);\n',
    '	var port = Number(addr.slice(addr.lastIndexOf(\':\') + 1));\n'],
  ['	var parts = addr.split(\':\');\n',
    '	var parts = [addr.slice(0, addr.lastIndexOf(\':\')).replace(/^\\[|\\]$/g, \'\'), addr.slice(addr.lastIndexOf(\':\') + 1)];\n'],
  // A peer that called us was put down under the TV's own address, and saved as one to dial.
  ['	wire.peerAddress = connection.address().address + \':\' + connection.address().port;\n',
    '	wire.peerAddress = String(connection.remoteAddress).replace(/^::ffff:/, \'\') + \':\' + connection.remotePort;\n	wire.calledIn = true;\n'],
  // A tracker hands the TV its own IPv6 address: both ends of that wire are the TV, holding two peer slots.
  ['		clearTimeout(handshakeTimeout);\n		onhandshake(infoHash, peerId);\n',
    '		clearTimeout(handshakeTimeout);\n		if (peerId.toString(\'hex\') === swarm.peerId.toString(\'hex\')) return connection.destroy();\n' +
    '		onhandshake(infoHash, peerId);\n']
];

/** The files edited, by the end of their path. */
var FILES = /(torrent-stream[\\/](index|lib[\\/](file-stream|exchange-metadata))|peer-wire-swarm[\\/]index)\.js$/;

/** A file of torrent-stream (or its swarm) with Watchly's edits. Throws if a new version moved the code it edits. */
function patch(src, file) {
  file = file || '';
  var edits = /peer-wire-swarm[\\/]index\.js$/.test(file) ? SWARM : /file-stream\.js$/.test(file) ? FILE_STREAM
    : /exchange-metadata\.js$/.test(file) ? PEX : ENGINE;
  src = src.replace(/\r\n/g, '\n');
  edits.forEach(function (e) {
    if (src.split(e[0]).length !== 2) throw new Error('torrent-stream changed: "' + e[0].trim().split('\n')[0] + '" not found once');
    src = src.replace(e[0], function () { return e[1]; });
  });
  return src;
}

module.exports = { patch: patch, requestsFor: requestsFor, FILES: FILES };
