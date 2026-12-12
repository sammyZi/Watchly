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
  const req = n => /(file-stream|exchange-metadata)$/.test(n) ? load(path.join(path.dirname(file), 'lib', path.basename(n) + '.js')) : n === 'peer-wire-swarm' ? load(need.resolve(n)) : need(n);
  new Function('module', 'exports', 'require', '__dirname', '__filename', patch(fs.readFileSync(f, 'utf8'), f))(m, m.exports, req, path.dirname(f), f);
  return m.exports;
}
const engineSrc = patch(fs.readFileSync(file, 'utf8'), file);
assert.strictEqual(engineSrc.split('maxRequests()').length - 1, 2);
assert.ok(engineSrc.includes('engine.discovery = discovery'), 'a network switch can ask its trackers and DHT again');
assert.ok(!/BLOCK_SIZE/.test(engineSrc) && require('torrent-piece').BLOCK_LENGTH === 16384, 'hotswap cancels the block it took');
const torrentStream = load(file);

// PEX: the handshake offers ut_pex, and the peers a peer names are dialled.
{
  const exchange = load(path.join(path.dirname(file), 'lib', 'exchange-metadata.js'));
  const bncode = need('bncode'), dialled = [], sent = [];
  const wire = new (require('events'))();
  wire.peerExtensions = { extended: true };
  wire.extended = (id, msg) => sent.push([id, msg]);
  exchange({ metadata: null, connect: a => dialled.push(a) }, () => {})(wire);
  assert.strictEqual(sent[0][1].m.ut_pex, 2);
  const v6 = Buffer.concat([Buffer.from('24014900c799e978000000000000abcd', 'hex'), Buffer.from([0x1a, 0xe1])]);
  wire.emit('extended', 2, bncode.encode({ added: Buffer.from([10, 0, 0, 7, 0x1a, 0xe1, 1, 2, 3, 4, 0, 0]), added6: v6 }));
  assert.deepStrictEqual(dialled, ['10.0.0.7:6881', '[2401:4900:c799:e978:0000:0000:0000:abcd]:6881']);
}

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
// At most 4 pieces open at once (openBytes 1): a 12-piece film still reads end to end, the window sliding on.
// Its pieces are files (store.js): one forgotten (the rolling cache) comes again from the peer when read.
function windowed() {
  const LEN = 1 << 16, N = 12, film = crypto.randomBytes(LEN * N);
  const hashes = [];
  for (let i = 0; i < N; i++) hashes.push(sha(film.slice(i * LEN, (i + 1) * LEN)));
  const t = need('bncode').encode({ info: { name: 'film.mkv', length: film.length, 'piece length': LEN, pieces: Buffer.concat(hashes) } });
  const from = fs.mkdtempSync(path.join(os.tmpdir(), 'watchly-seed-')), to = fs.mkdtempSync(path.join(os.tmpdir(), 'watchly-leech-'));
  fs.writeFileSync(path.join(from, 'film.mkv'), film);
  const seed = torrentStream(t, { path: from, dht: false, tracker: false });
  seed.on('ready', () => seed.listen(0, () => {
    seed.connect('127.0.0.1:' + seed.port); // the TV told of itself: no wire to itself
    const leech = torrentStream(t, { path: to, dht: false, tracker: false, openBytes: 1, storage: require('./store')(path.join(to, 'pieces')) });
    leech.on('ready', () => {
      leech.connect('[::1]:' + seed.port); // an IPv6 peer: the swarm dials [host]:port
      const got = [];
      leech.files[0].createReadStream().on('data', c => got.push(c)).on('end', () => {
        assert.ok(Buffer.concat(got).equals(film));
        const st = leech.store.store;
        const written = f => st.used() === film.length ? f() : setTimeout(written, 20, f); // the reader outruns the writes
        written(() => {
        st.forget(0); leech.forget(0);
        assert.ok(!leech.bitfield.get(0) && st.used() === film.length - LEN && st.have().indexOf(0) < 0);
        const again = [];
        leech.files[0].createReadStream({ start: 100, end: LEN + 99 }).on('data', c => again.push(c)).on('end', () => {
          assert.ok(Buffer.concat(again).equals(film.slice(100, LEN + 100)), 'a forgotten piece comes again');
          assert.ok(leech.bitfield.get(0));
          assert.strictEqual(seed.swarm.wires.length, 1, 'only the leech: no wire to itself');
          leech.destroy(() => seed.destroy(() => {
            [from, to].forEach(d => fs.rmSync(d, { recursive: true, force: true }));
            console.log('patch ok');
          }));
        });
        });
      });
    });
  }));
}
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
          windowed();
        }));
      });
    });
  }));
}
// The seeder lets a peer in at its first rechoke, 10 s on.
setTimeout(() => { console.error('timed out'); process.exit(1); }, 90000).unref();
