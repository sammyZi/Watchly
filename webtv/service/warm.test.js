// node service/warm.test.js — a film made ready on its page (/warm, /cool), Play going on with it, and the next episode
// of a pack fetched behind the one playing (/next), through the real server and a peer on this PC.
'use strict';
var assert = require('assert');
var crypto = require('crypto');
var fs = require('fs');
var http = require('http');
var os = require('os');
var path = require('path');
var PORT = 6992;
var root = fs.mkdtempSync(path.join(os.tmpdir(), 'watchly-warm-'));
process.env.WATCHLY_PORT = String(PORT);
process.env.WATCHLY_NO_UPNP = '1';
process.env.WATCHLY_CACHE = path.join(root, 'cache');
var server = require('./server');
var torrentStream = require('torrent-stream');
var bncode = require('module').createRequire(require.resolve('torrent-stream'))('bncode');

// Two minutes behind the picture at most, a quarter of a small cache, never under 32 MB.
var MB = 1048576;
assert.deepStrictEqual([600, 240, 40].map(function (m) { return server.rewindBytes(m * MB) / MB; }), [128, 60, 32]);

// "Storage for one film", with Auto at 600 MB: as asked where there is room, else what leaves 512 MB, never less than Auto.
var budget = function (want, used, free) { return server.budgetFor(600 * MB, want * MB, used * MB, free == null ? null : free * MB) / MB; };
assert.deepStrictEqual([budget(2048, 0, 9000), budget(2048, 400, 1500), budget(2048, 0, 700), budget(2048, 0, null), budget(0, 0, 9000)], [2048, 1388, 600, 600, 600]);

var PIECE = 1 << 18;
function seed(name, files, cb) {
  var data = Buffer.concat(files.map(function (f) { return f.data; })), hashes = [];
  for (var i = 0; i < data.length; i += PIECE) hashes.push(crypto.createHash('sha1').update(data.slice(i, i + PIECE)).digest());
  var info = { name: name, 'piece length': PIECE, pieces: Buffer.concat(hashes), files: files.map(function (f) { return { length: f.data.length, path: [f.name] }; }) };
  var dir = path.join(root, 'seed-' + name);
  fs.mkdirSync(path.join(dir, name), { recursive: true });
  files.forEach(function (f) { fs.writeFileSync(path.join(dir, name, f.name), f.data); });
  var e = torrentStream(bncode.encode({ info: info }), { path: dir, dht: false, tracker: false });
  e.on('ready', function () {
    e.listen(0, function () {
      var peers = path.join(process.env.WATCHLY_CACHE, 'peers');
      fs.mkdirSync(peers, { recursive: true });
      fs.writeFileSync(path.join(peers, e.infoHash + '.peers'), '127.0.0.1:' + e.port); // the server dials who it knew last time
      cb(e.infoHash, e);
    });
  });
}
function get(p) {
  return new Promise(function (ok, no) {
    http.get({ host: '127.0.0.1', port: PORT, path: '/' + p }, function (r) {
      var parts = [];
      r.on('data', function (d) { parts.push(d); });
      r.on('end', function () { ok({ code: r.statusCode, body: Buffer.concat(parts) }); });
    }).on('error', no);
  });
}
function wait(what, test) {
  var until = Date.now() + 40000;
  return new Promise(function (ok, no) {
    (function look() { if (test()) return ok(); if (Date.now() > until) return no(new Error('never: ' + what)); setTimeout(look, 100); })();
  });
}
function kept(hash) { try { return fs.readdirSync(path.join(process.env.WATCHLY_CACHE, hash, 'pieces')).map(Number); } catch (e) { return []; } }

var film = [{ name: 'film.mp4', data: crypto.randomBytes(3 * MB) }];
var pack = [{ name: 'Show.S01E01.mp4', data: crypto.randomBytes(30 * MB) }, { name: 'Show.S01E02.mp4', data: crypto.randomBytes(8 * MB) }]; // 120 pieces, and 32
seed('film', film, function (A, seedA) {
  seed('pack', pack, function (B, seedB) {
    server.start(function (err) {
      if (err) throw err;
      var nobody = 'c'.repeat(40);
      get(A + '/create?x=0').then(function (r) {
        assert.strictEqual(JSON.parse(r.body).idx, 0);
        return get(A + '/0');
      }).then(function (r) {
        assert.ok(r.body.equals(film[0].data));
        return wait('the film on the disk', function () { return kept(A).length === 12; });
      }).then(function () { return get(B + '/warm?x=0&s=1&e=1'); }).then(function () {
        return wait('the pack made ready', function () { return kept(B).length >= 32; }); // the first 8 MB, and no more
      }).then(function () {
        assert.strictEqual(kept(A).length, 12, 'the last film stays while another is only looked at');
        return get(B + '/cool');
      }).then(function () { return wait('let go of', function () { return !kept(B).length; }); }).then(function () {
        return get(B + '/warm?x=0&s=1&e=1');
      }).then(function () { return wait('made ready again', function () { return kept(B).length >= 32; }); }).then(function () {
        return new Promise(function (ok) { setTimeout(ok, 1000); });
      }).then(function () {
        assert.ok(kept(B).length < 36, 'only its start');
        return get(B + '/warm?x=0&s=1&e=1&stayed=1');
      }).then(function () { return wait('more, its page stayed on', function () { return kept(B).length >= 96; }); }).then(function () {
        return new Promise(function (ok) { setTimeout(ok, 1000); });
      }).then(function () {
        assert.ok(kept(B).length < 100, 'and no more than that: ' + kept(B).length);
        var t = Date.now();
        return get(B + '/create?x=0&s=1&e=1').then(function () { assert.ok(Date.now() - t < 1000, 'Play goes on with it at once'); });
      }).then(function () {
        return wait('the last film gone, now that one plays', function () { return !kept(A).length; });
      }).then(function () { return get(B + '/cool'); }).then(function () { // its page has gone: it plays, so it stays
        // A held player stops reading and hangs up: the film goes on coming in while the app is watching.
        return new Promise(function (ok, no) {
          var q = http.get({ host: '127.0.0.1', port: PORT, path: '/' + B + '/0' }, function (r) { r.once('data', function () { q.destroy(); ok(); }); r.on('error', function () {}); });
          q.on('error', no);
        });
      }).then(function () {
        var ask = setInterval(function () { get('stats').catch(function () {}); }, 200);
        return wait('all of the episode, unread', function () { return kept(B).filter(function (i) { return i < 120; }).length === 120; }).then(function () { clearInterval(ask); });
      }).then(function () { return get('storage'); }).then(function (r) {
        var s = JSON.parse(r.body);
        assert.ok(s.auto === 0 && s.most >= 0, r.body);
      }).then(function () { return get('stats'); }).then(function (r) { // the stats' minutes ahead, and who has all of it
        var s = JSON.parse(r.body);
        assert.deepStrictEqual([s.edge, s.seeds], [30 * MB, 1]);
        assert.ok(s.peers >= 1, r.body); // the one seed may be on two connections for a moment, each side having dialled the other
      }).then(function () {
        return get(B + '/next?x=0&s=1&e=2');
      }).then(function (r) {
        assert.strictEqual(JSON.parse(r.body).ok, true);
        return wait('the next episode’s start', function () { var k = kept(B); return [120, 121, 122, 123, 124, 125, 126, 127].every(function (i) { return k.indexOf(i) >= 0; }); });
      }).then(function () { return get(B + '/0'); }).then(function (r) {
        assert.ok(r.body.equals(pack[0].data));
        // One nobody has, given up for another: who waits on it hears at once, not after its minute.
        var t = Date.now(), gone = get(nobody + '/create?x=0').then(function (g) { assert.strictEqual(g.code, 504); assert.ok(Date.now() - t < 5000); });
        return new Promise(function (ok) { setTimeout(ok, 300); }).then(function () { return get(A + '/warm?x=0'); }).then(function () { return gone; });
      }).then(function () {
        server.stop(function () {
          seedA.destroy(function () { seedB.destroy(function () {
            fs.rmSync(root, { recursive: true, force: true });
            console.log('warm ok');
            process.exit(0);
          }); });
        });
      }).catch(function (e) { console.error(e); process.exit(1); });
    });
  });
});
