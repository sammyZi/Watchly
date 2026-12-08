// node service/patch.test.js — torrent-stream with Watchly's edits (patch.js): requests per peer as Nuvio's engine
// counts them, and a kept film's pieces read from the disk when it opens again, without asking any peer.
'use strict';
const assert = require('assert');
const crypto = require('crypto');
const fs = require('fs');
const os = require('os');
const path = require('path');
const { patch, requestsFor } = require('./patch');

assert.deepStrictEqual([0, 1, 5, 10, 20, 30, 80].map(requestsFor), [50, 50, 30, 15, 6, 5, 5]);
assert.throws(() => patch('var MAX_REQUESTS = 5'), /torrent-stream changed/);

const file = require.resolve('torrent-stream');
const need = require('module').createRequire(file);
// A file of torrent-stream with the edits, its requires its own; the edited file reader stands in for the stock one.
function load(f) {
  const m = { exports: {} };
  const req = n => /file-stream$/.test(n) ? load(path.join(path.dirname(file), 'lib', 'file-stream.js')) : need(n);
  new Function('module', 'exports', 'require', '__dirname', '__filename', patch(fs.readFileSync(f, 'utf8'), f))(m, m.exports, req, path.dirname(f), f);
  return m.exports;
}
const engineSrc = patch(fs.readFileSync(file, 'utf8'), file);
assert.strictEqual(engineSrc.split('maxRequests()').length - 1, 2);
assert.ok(!/BLOCK_SIZE/.test(engineSrc) && require('torrent-piece').BLOCK_LENGTH === 16384, 'hotswap cancels the block it took');
const torrentStream = load(file);

let readerDone = false;
// The reader takes a piece's blocks as they land: from 20000, the blocks in so far, then the rest once it is whole.
{
  const FileStream = load(path.join(path.dirname(file), 'lib', 'file-stream.js'));
  const LEN = 65536, data = crypto.randomBytes(LEN);
  let landed = 32768, whole = false;
  const engine = {
    torrent: { pieceLength: LEN }, bitfield: { get: () => whole }, critical() {}, want() {},
    partial: (i, from) => from < landed ? data.slice(from, landed) : null,
    store: { get: (i, cb) => setImmediate(cb, null, data) }
  };
  const s = FileStream(engine, { offset: 0, length: LEN }, { start: 20000, end: 50000 }), got = [];
  s.on('data', c => got.push(c)).on('end', () => {
    assert.ok(Buffer.concat(got).equals(data.slice(20000, 50001)));
    assert.deepStrictEqual(got.map(c => c.length), [12768, 8192, 9041]);
    readerDone = true;
  });
  setTimeout(() => { landed = 40960; s.notify(); }, 20);
  setTimeout(() => { whole = true; s.notify(); }, 40);
}

// A two-piece film whose first piece is on disk from last time.
const PIECE = 16384;
const data = crypto.randomBytes(PIECE * 2);
const sha = b => crypto.createHash('sha1').update(b).digest();
const torrent = need('bncode').encode({ info: { name: 'film.mkv', length: data.length, 'piece length': PIECE, pieces: Buffer.concat([sha(data.slice(0, PIECE)), sha(data.slice(PIECE))]) } });
const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'watchly-kept-'));
fs.writeFileSync(path.join(dir, 'film.mkv'), Buffer.concat([data.slice(0, PIECE), Buffer.alloc(PIECE)]));

const engine = torrentStream(torrent, { path: dir, verify: false, have: [0], dht: false, tracker: false });
engine.on('ready', () => {
  assert.strictEqual(engine.bitfield.get(0), true);
  assert.strictEqual(engine.bitfield.get(1), false);
  const got = [];
  engine.files[0].createReadStream({ start: 100, end: 199 }).on('data', c => got.push(c)).on('end', () => {
    assert.ok(Buffer.concat(got).equals(data.slice(100, 200)));
    engine.destroy(() => { fs.rmSync(dir, { recursive: true, force: true }); swarm(); });
  });
});

// Through a real peer: a read from inside a 1 MB piece gets the right bytes, the piece fetched from there.
function swarm() {
  const LEN = 1 << 20, film = crypto.randomBytes(LEN * 2);
  const t = need('bncode').encode({ info: { name: 'film.mkv', length: film.length, 'piece length': LEN, pieces: Buffer.concat([sha(film.slice(0, LEN)), sha(film.slice(LEN))]) } });
  const from = fs.mkdtempSync(path.join(os.tmpdir(), 'watchly-seed-')), to = fs.mkdtempSync(path.join(os.tmpdir(), 'watchly-leech-'));
  fs.writeFileSync(path.join(from, 'film.mkv'), film);
  const seed = torrentStream(t, { path: from, dht: false, tracker: false });
  seed.on('ready', () => seed.listen(0, () => {
    const leech = torrentStream(t, { path: to, dht: false, tracker: false });
    leech.on('ready', () => {
      leech.connect('127.0.0.1:' + seed.port);
      const got = [];
      leech.files[0].createReadStream({ start: 700000, end: 1500000 }).on('data', c => got.push(c)).on('end', () => {
        assert.ok(Buffer.concat(got).equals(film.slice(700000, 1500001)));
        assert.ok(readerDone, 'the reader never ended');
        leech.destroy(() => seed.destroy(() => {
          [from, to].forEach(d => fs.rmSync(d, { recursive: true, force: true }));
          console.log('patch ok');
        }));
      });
    });
  }));
}
// The seeder lets a peer in at its first rechoke, 10 s on.
setTimeout(() => { console.error('timed out'); process.exit(1); }, 30000).unref();
