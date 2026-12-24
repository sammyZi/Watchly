// node service/wire.test.js — a peer let go of before its hello is done (its film was left) isn't joined after all.
// Only an old Node ended over it (an LG's is 8), so run it with one, too: hence ES5.
'use strict';
var net = require('net'), path = require('path'), stream = require('stream');
require('./server'); // peer-wire-swarm with its edits
var Swarm = require(require.resolve('peer-wire-swarm', { paths: [path.dirname(require.resolve('torrent-stream'))] }));
var calls = 0, secret = null, heard = 0, swarm = new Swarm('00112233445566778899aabbccddeeff00112233', '-XX0000-000000000000');
var peer = net.createServer(function (c) {
  c.on('error', function () {});
  if (++calls === 1) return c.on('data', function () { c.destroy(); }); // not a plain hello: called back with secure
  setTimeout(function () { c.write('hello'); }, 200);
  setTimeout(function () { c.write('more'); }, 400);
}).listen(0, '127.0.0.1', function () { swarm.add('127.0.0.1:' + peer.address().port); });
// As mse.js joins them once the hello is done, a decoder before the wire.
swarm.secure = function (connection, wire) {
  secret = connection;
  connection.once('connect', function () { swarm.destroy(); });
  connection.once('data', function () { heard++; connection.pipe(new stream.PassThrough()).pipe(wire); });
};
setTimeout(function () {
  var ok = secret && !heard;
  console.log(ok ? 'wire ok' : secret ? 'joined after it was let go of' : 'never called back');
  process.exit(ok ? 0 : 1);
}, 1500);
