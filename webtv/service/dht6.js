// The DHT over IPv6 (BEP 32), beside torrent-stream's IPv4 one, as Android's libtorrent runs both. On a phone
// hotspot IPv4 sits behind the carrier's NAT and few of its peers answer; IPv6 has no NAT, but the trackers
// (announce6.js) know only a handful of IPv6 peers. The DHT knows the rest, and is told of the TV so they can dial it.
'use strict';
var dgram = require('dgram');
var dns = require('dns');
var crypto = require('crypto');
var bencode = require('bencode');

var ROUTERS = [['dht.libtorrent.org', 25401], ['router.bittorrent.com', 6881], ['router.utorrent.com', 6881],
  ['dht.transmissionbt.com', 6881]];
var EVERY = 5 * 60 * 1000;
var QUERIES = 400; // per lookup: about 40 kB each way
var IN_FLIGHT = 16;
var WAIT = 2000;

function host(b, o) { return b.slice(o, o + 16).toString('hex').match(/.{4}/g).join(':'); }

function lookup(s, rpc, id, hash, port, onPeer) {
  var nodes = [], seen = {}, flying = 0, asked = 0, ended = false;

  function add(nid, h, p) {
    if (!p || seen[h + ',' + p]) return;
    seen[h + ',' + p] = true;
    var d = Buffer.alloc(20, 0xff);
    if (nid) for (var i = 0; i < 20; i++) d[i] = nid[i] ^ hash[i];
    nodes.push({ d: d, host: h, port: p });
  }

  function ask(n) {
    var t = crypto.randomBytes(2), key = t.toString('hex');
    var msg = bencode.encode({ t: t, y: 'q', q: 'get_peers', a: { id: id, info_hash: hash, want: ['n6'] } });
    var done = function (r) {
      clearTimeout(timer); delete rpc[key]; flying--;
      if (r) {
        if (r.token) n.token = r.token;
        (r.values || []).forEach(function (v) {
          if (v.length === 18) onPeer('[' + host(v, 0) + ']:' + v.readUInt16BE(16));
        });
        for (var o = 0; r.nodes6 && o + 38 <= r.nodes6.length; o += 38) {
          add(r.nodes6.slice(o, o + 20), host(r.nodes6, o + 20), r.nodes6.readUInt16BE(o + 36));
        }
      }
      next();
    };
    var timer = setTimeout(done, WAIT);
    rpc[key] = done;
    s.send(msg, 0, msg.length, n.port, n.host, function (err) { if (err && rpc[key] === done) done(); });
  }

  // Closest to the film first, as Kademlia walks; a cap on queries stands in for its stop rule.
  function next() {
    if (ended || s.over) return; // over: the film was left, and sending on a closed socket throws
    nodes.sort(function (a, b) { return Buffer.compare(a.d, b.d); });
    for (var i = 0; i < nodes.length && flying < IN_FLIGHT && asked < QUERIES; i++) {
      if (nodes[i].asked) continue;
      nodes[i].asked = true; asked++; flying++;
      ask(nodes[i]);
    }
    if (flying) return;
    ended = true;
    // Told of the TV, the closest nodes hand its address to peers looking for the film.
    nodes.filter(function (n) { return n.token; }).slice(0, 8).forEach(function (n) {
      var msg = bencode.encode({ t: 'aa', y: 'q', q: 'announce_peer',
        a: { id: id, info_hash: hash, port: port, token: n.token, implied_port: 0 } });
      s.send(msg, 0, msg.length, n.port, n.host, function () { /* best effort */ });
    });
  }

  ROUTERS.forEach(function (r) {
    dns.lookup(r[0], { family: 6, all: true }, function (err, list) {
      if (err || ended) return; // no IPv6 address, or no IPv6 here
      list.forEach(function (a) { add(null, a.address, r[1]); });
      next();
    });
  });
}

/** Looks `hashHex` up on the IPv6 DHT and announces `port` there, now and every 5 minutes. Returns stop(). */
module.exports = function (hashHex, port, onPeer) {
  var s;
  try { s = dgram.createSocket('udp6'); } catch (e) { return function () {}; }
  var rpc = {};
  var hash = Buffer.from(hashHex, 'hex');
  var id = crypto.randomBytes(20);
  s.on('error', function () { /* no IPv6: nothing found */ });
  s.on('message', function (buf) {
    var m;
    try { m = bencode.decode(buf); } catch (e) { return; }
    var done = m && m.t && rpc[Buffer.from(m.t).toString('hex')];
    if (done) done(String(m.y) === 'r' ? m.r || {} : null);
  });
  var run = function () { lookup(s, rpc, id, hash, port, onPeer); };
  s.bind(0, run);
  var timer = setInterval(run, EVERY);
  return function () { s.over = true; clearInterval(timer); try { s.close(); } catch (e) { /* closed */ } };
};
