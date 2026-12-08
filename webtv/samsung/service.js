// Samsung: a Tizen web service the app launches by id; it runs server.js on Node (4.4 on Tizen 5.5).
'use strict';
// Node 4.4 has no Buffer.alloc, and its Buffer.from is Uint8Array's, which returns the wrong thing.
if (!Buffer.alloc) {
  Buffer.alloc = function (n, fill) { var b = new Buffer(n); b.fill(fill || 0); return b; };
  Buffer.allocUnsafe = function (n) { return new Buffer(n); };
}
if (!Buffer.from || Buffer.from === Uint8Array.from) Buffer.from = function (a, b, c) { return new Buffer(a, b, c); };

var server = require('../service/server'); // the torrent service both TVs share

function start() {
  server.start(function (err) { if (err) console.error('[watchly] torrent service did not start', err); });
}

module.exports.onStart = start;
module.exports.onRequest = start;
module.exports.onExit = function () { server.stop(null, true); }; // its film's pieces stay for next time
