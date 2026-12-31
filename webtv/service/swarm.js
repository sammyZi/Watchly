// How many hold a torrent right now, as the trackers count it (BEP 15's scrape; Search.kt's liveSwarm): an addon's own
// count is from whenever it found the release.
'use strict';
var dgram = require('dgram');
var crypto = require('crypto');

var MOST = 70; // to a packet, and one packet a tracker is all that is asked: a title's best sources
var WAIT = 4000;

function scrape(url, hashes, onCounts) {
  var m = /^udp:\/\/([^:/]+):(\d+)/.exec(url), port = Number(m[2]), s = dgram.createSocket('udp4'), tid = crypto.randomBytes(4);
  s.on('error', function () { /* it never answers, then */ });
  s.on('message', function (msg) {
    if (msg.length < 8 || !msg.slice(4, 8).equals(tid)) return;
    var action = msg.readUInt32BE(0);
    if (action === 0 && msg.length >= 16) {
      // connection id, scrape, transaction, the info hashes
      var ask = Buffer.concat([msg.slice(8, 16), Buffer.from([0, 0, 0, 2]), tid, Buffer.from(hashes.join(''), 'hex')]);
      return s.send(ask, 0, ask.length, port, m[1]);
    }
    if (action !== 2) return;
    // seeders, completed, leechers of each
    var seeds = {};
    for (var i = 0; i < hashes.length && 20 + 12 * i <= msg.length; i++) seeds[hashes[i]] = msg.readUInt32BE(8 + 12 * i);
    onCounts(seeds);
  });
  var hello = Buffer.concat([Buffer.from('0000041727101980', 'hex'), Buffer.alloc(4), tid]);
  s.send(hello, 0, hello.length, port, m[1]);
  return function () { try { s.close(); } catch (e) { /* closed */ } };
}

/** The most seeders any of `trackers` (udp://) says each of `hashes` (hex) has, as {hash: n}, in 4 seconds at most. */
module.exports = function (trackers, hashes, cb) {
  hashes = hashes.filter(function (h) { return /^[0-9a-f]{40}$/.test(h); }).slice(0, MOST);
  if (!hashes.length) return cb({});
  var best = {}, soon = null, done = function () {
    clearTimeout(late); clearTimeout(soon);
    stops.forEach(function (stop) { stop(); });
    cb(best);
  };
  var late = setTimeout(done, WAIT);
  var stops = trackers.map(function (t) {
    return scrape(t, hashes, function (seeds) {
      Object.keys(seeds).forEach(function (h) { if (seeds[h] > (best[h] || 0)) best[h] = seeds[h]; });
      if (!soon) soon = setTimeout(done, 800); // a dead tracker never answers: once one has, the rest get a moment more
    });
  });
};
