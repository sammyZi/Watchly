// node service/swarm.test.js — the seeders a tracker counts: asked as BEP 15 says, the highest of two trackers', one that
// is dead not waited for. Loopback only.
'use strict';
var assert = require('assert'), dgram = require('dgram');
var A = 'a'.repeat(40), B = 'b'.repeat(40);
function tracker(counts, then) {
  var s = dgram.createSocket('udp4');
  s.on('message', function (q, from) {
    var action = q.readUInt32BE(8), out;
    if (action === 0) {
      assert.strictEqual(q.slice(0, 8).toString('hex'), '0000041727101980');
      out = Buffer.concat([Buffer.alloc(4), q.slice(12, 16), Buffer.from('0102030405060708', 'hex')]);
    } else {
      assert.strictEqual(q.slice(0, 8).toString('hex') + q.slice(16).toString('hex'), '0102030405060708' + A + B);
      out = Buffer.alloc(8 + 24);
      out.writeUInt32BE(2, 0); q.copy(out, 4, 12, 16);
      counts.forEach(function (n, i) { out.writeUInt32BE(n, 8 + 12 * i); });
    }
    s.send(out, 0, out.length, from.port, from.address);
  });
  s.bind(0, '127.0.0.1', function () { then('udp://127.0.0.1:' + s.address().port + '/announce'); });
}
tracker([3, 0], function (one) {
  tracker([1, 9], function (two) {
    var t0 = Date.now();
    require('./swarm')([one, 'udp://127.0.0.1:9/announce', two], [A, 'not a hash', B], function (seeds) {
      var want = {}; want[A] = 3; want[B] = 9;
      assert.deepStrictEqual(seeds, want);
      assert.ok(Date.now() - t0 < 2500);
      console.log('swarm ok');
      process.exit(0);
    });
  });
});
