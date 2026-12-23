// node service/mse.test.js — a peer that hangs up on a plain hello is called back encrypted (mse.js, patch.js), and a film
// downloads from it, with either thing it may pick: plain after the hello, or RC4. The answering end is written here from
// the spec with its own sums (BigInt), so a slip in mse.js can't cancel itself out. Its hello comes in odd-sized bits.
'use strict';
const assert = require('assert'), crypto = require('crypto'), fs = require('fs'), net = require('net'), os = require('os'), path = require('path');
const root = fs.mkdtempSync(path.join(os.tmpdir(), 'watchly-mse-'));
process.env.WATCHLY_CACHE = path.join(root, 'cache');
require('./server'); // torrent-stream with its edits
const torrentStream = require('torrent-stream'), mse = require('./mse');
const bncode = require('module').createRequire(require.resolve('torrent-stream'))('bncode');
// RFC 6229's key 0102030405, from byte 1024 on.
assert.strictEqual(mse.rc4(Buffer.from('0102030405', 'hex'))(Buffer.alloc(16)).toString('hex'), '30abbcc7c20b01609f23ee2d5f6bb7df');

const P = BigInt('0x' + mse.PRIME.toString('hex')), big = b => BigInt('0x' + b.toString('hex'));
const pow = (b, e) => { let r = 1n; b %= P; while (e) { if (e & 1n) r = r * b % P; b = b * b % P; e >>= 1n; } return Buffer.from(r.toString(16).padStart(192, '0'), 'hex'); };
const PIECE = 1 << 16, film = crypto.randomBytes(PIECE * 9 + 77), hashes = [];
for (let i = 0; i < film.length; i += PIECE) hashes.push(crypto.createHash('sha1').update(film.slice(i, i + PIECE)).digest());
const torrent = bncode.encode({ info: { name: 'film.mp4', length: film.length, 'piece length': PIECE, pieces: Buffer.concat(hashes) } });
fs.mkdirSync(path.join(root, 'seed'));
fs.writeFileSync(path.join(root, 'seed', 'film.mp4'), film);
const seed = torrentStream(torrent, { path: path.join(root, 'seed'), dht: false, tracker: false });

function peer(pick, infoHash, seen) {
  return net.createServer(c => {
    let buf = Buffer.alloc(0), step = 0, S, dec, enc, up;
    const priv = big(crypto.randomBytes(20)), n0 = Buffer.alloc(8);
    c.on('error', () => {});
    const bits = b => { for (let i = 0; i < b.length; i += 37) c.write(b.slice(i, i + 37)); };
    const hear = d => {
      buf = Buffer.concat([buf, d]);
      if (!step && buf.length >= 20) {
        if (buf.slice(1, 20).toString() === 'BitTorrent protocol') { seen.plain++; return c.destroy(); }
        if (buf.length < 96) return;
        S = pow(big(buf.slice(0, 96)), priv);
        bits(Buffer.concat([pow(2n, priv), crypto.randomBytes(300)]));
        step = 1;
      }
      if (step === 1) {
        const at = buf.indexOf(mse.sha(['req1', S]));
        if (at < 0 || buf.length < at + 56) return;
        dec = mse.rc4(mse.sha(['keyA', S, infoHash])); enc = mse.rc4(mse.sha(['keyB', S, infoHash]));
        const x = mse.sha(['req2', infoHash]), y = mse.sha(['req3', S]);
        assert.ok(buf.slice(at + 20, at + 40).equals(Buffer.from(x.map((v, i) => v ^ y[i]))));
        const head = dec(buf.slice(at + 40, at + 56)), len = head.readUInt16BE(14);
        assert.ok(head.slice(0, 8).equals(n0) && head.readUInt32BE(8) === 3 && len === 68);
        assert.ok(buf.length >= at + 56 + len, 'the hello comes with it');
        const hello = dec(buf.slice(at + 56, at + 56 + len)), rest = buf.slice(at + 56 + len);
        step = 2; seen.secret++;
        c.removeListener('data', hear);
        const tail = Buffer.alloc(6 + 9); tail.writeUInt32BE(pick, 0); tail.writeUInt16BE(9, 4);
        bits(enc(Buffer.concat([n0, tail])));
        up = net.connect(seed.port, '127.0.0.1');
        up.on('error', () => {}).on('close', () => c.destroy()); c.on('close', () => up.destroy());
        up.write(hello);
        const inn = pick === 2 ? dec : b => b, out = pick === 2 ? enc : b => b;
        if (rest.length) up.write(inn(rest));
        c.on('data', d2 => up.write(inn(d2)));
        up.on('data', d2 => c.write(out(d2)));
      }
    };
    c.on('data', hear);
  });
}

seed.on('ready', () => seed.listen(0, async () => {
  for (const pick of [1, 2]) {
    const seen = { plain: 0, secret: 0 }, s = peer(pick, Buffer.from(seed.infoHash, 'hex'), seen);
    await new Promise(r => s.listen(0, '127.0.0.1', r));
    const e = torrentStream(torrent, { path: path.join(root, 'got' + pick), dht: false, tracker: false });
    e.swarm.secure = mse.secure;
    e.connect('127.0.0.1:' + s.address().port);
    const got = await new Promise((ok, no) => {
      setTimeout(() => no(new Error('nothing came, picked ' + pick)), 20000).unref();
      e.on('ready', () => { const parts = []; e.files[0].createReadStream().on('data', d => parts.push(d)).on('end', () => ok(Buffer.concat(parts))); });
    });
    assert.ok(got.equals(film));
    assert.deepStrictEqual(seen, { plain: 1, secret: 1 });
    await new Promise(r => e.destroy(r));
    s.close();
  }
  seed.destroy(() => { fs.rmSync(root, { recursive: true, force: true }); console.log('mse ok'); process.exit(0); });
}));
