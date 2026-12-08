// Trackers over IPv6 (BEP 15), beside torrent-stream's IPv4 ones. A phone hotspot or a mobile line puts IPv4
// behind the carrier's NAT: 3 peers in 60 took a connection there, and none could dial the TV. IPv6 has no NAT:
// 1 in 5 answered, and the peers told of the TV over IPv6 can dial it. (Android's libtorrent speaks IPv6.)
'use strict';
var dgram = require('dgram');
var dns = require('dns');
var crypto = require('crypto');

var EVERY = 5 * 60 * 1000;

function once(url, hash, peerId, port, onPeer) {
  var m = /^udp:\/\/([^:/]+):(\d+)/.exec(url);
  if (!m) return;
  dns.lookup(m[1], { family: 6 }, function (err, addr) {
    if (err) return; // no IPv6 address, or no IPv6 here
    var s;
    try { s = dgram.createSocket('udp6'); } catch (e) { return; }
    var tid = crypto.randomBytes(4);
    var done = function () { clearTimeout(t); try { s.close(); } catch (e) { /* closed */ } };
    var t = setTimeout(done, 10000);
    s.on('error', done);
    s.on('message', function (msg) {
      if (msg.length < 8 || !msg.slice(4, 8).equals(tid)) return;
      var action = msg.readUInt32BE(0);
      if (action === 0 && msg.length >= 16) {
        // connection id, announce, transaction, info hash, peer id, downloaded, left (a leecher), uploaded,
        // event (started), ip, key, num_want, port
        var a = Buffer.alloc(98);
        msg.copy(a, 0, 8, 16); a.writeUInt32BE(1, 8); tid.copy(a, 12); hash.copy(a, 16); peerId.copy(a, 36);
        a.writeUInt32BE(1, 68); a.writeUInt32BE(2, 80); a.writeInt32BE(200, 92); a.writeUInt16BE(port, 96);
        return s.send(a, 0, a.length, Number(m[2]), addr);
      }
      if (action !== 1) return done();
      done();
      for (var i = 20; i + 18 <= msg.length; i += 18) {
        onPeer('[' + msg.slice(i, i + 16).toString('hex').match(/.{4}/g).join(':') + ']:' + msg.readUInt16BE(i + 16));
      }
    });
    var c = Buffer.concat([Buffer.from('0000041727101980', 'hex'), Buffer.alloc(4), tid]);
    s.send(c, 0, c.length, Number(m[2]), addr);
  });
}

/** Announces `hashHex` on every udp:// tracker that has an IPv6 address, now and every 5 minutes. Returns stop(). */
module.exports = function (trackers, hashHex, port, onPeer) {
  var hash = Buffer.from(hashHex, 'hex');
  var peerId = Buffer.concat([Buffer.from('-WL0250-'), crypto.randomBytes(12)]);
  var all = function () { trackers.forEach(function (u) { once(u, hash, peerId, port, onPeer); }); };
  all();
  var timer = setInterval(all, EVERY);
  return function () { clearInterval(timer); };
};
