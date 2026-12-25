// node service/dht6.test.js — a film left while its DHT lookup still runs: nothing more is sent on the closed socket,
// which would throw and end the service. Loopback only: one node on ::1 that names 40 more.
'use strict';
var dns = require('dns'), dgram = require('dgram'), crypto = require('crypto'), bencode = require('bencode');
var node = dgram.createSocket('udp6'), asked = 0;
node.on('error', function () { console.log('dht6 skipped: no IPv6 here'); process.exit(0); });
node.on('message', function (b, from) {
  asked++;
  var nodes = Buffer.alloc(38 * 40);
  for (var i = 0; i < 40; i++) { crypto.randomBytes(20).copy(nodes, i * 38); nodes[i * 38 + 35] = 1; nodes.writeUInt16BE(40000 + i, i * 38 + 36); }
  var o = bencode.encode({ t: bencode.decode(b).t, y: 'r', r: { nodes6: nodes } });
  node.send(o, 0, o.length, from.port, from.address);
});
node.bind(0, '::1', function () {
  var port = node.address().port, send = dgram.Socket.prototype.send;
  dgram.Socket.prototype.send = function (m, o, l, p, h, cb) { return send.call(this, m, o, l, this !== node && (p === 6881 || p === 25401) ? port : p, h, cb); };
  dns.lookup = function (h, o, cb) { setImmediate(function () { cb(null, [{ address: '::1', family: 6 }]); }); };
  var stop = require('./dht6')('a'.repeat(40), 6881, function () {});
  setTimeout(stop, 500);
  setTimeout(function () { console.log(asked ? 'dht6 ok' : 'never asked'); process.exit(asked ? 0 : 1); }, 3000); // past the queries' 2 s
});
