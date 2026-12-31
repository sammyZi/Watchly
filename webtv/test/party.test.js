// node test/party.test.js — party.js against Party.kt's recipe, done here with Node's own crypto:
// the same room id and key from a code, and AES-GCM messages either side can open.
'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');
const nodeCrypto = require('crypto');

const ctx = vm.createContext({ crypto: globalThis.crypto, TextEncoder, TextDecoder, performance, console, setTimeout, clearTimeout, KEY: {} });
vm.runInContext(fs.readFileSync(path.join(__dirname, '..', 'app', 'party.js'), 'utf8') + '\nthis.api = { sha256, codeRoom, seal, unseal, partyCodeOf, catchUpRate, magnetHash, toHex };', ctx);
const api = ctx.api;

// Party.kt codeRoom, with Node's SHA-256.
function kotlinRoom(code) {
  const sha = b => nodeCrypto.createHash('sha256').update(b).digest();
  let h = sha(Buffer.from('watchly-party:' + code));
  for (let i = 0; i < 100000; i++) h = sha(h);
  return { id: sha(Buffer.concat([Buffer.from('room'), h])).subarray(0, 16).toString('hex'), key: sha(Buffer.concat([Buffer.from('key'), h])).subarray(0, 16) };
}

for (const s of ['', 'abc', 'x'.repeat(55), 'y'.repeat(56), 'z'.repeat(64), 'q'.repeat(200)]) {
  assert.strictEqual(api.toHex(api.sha256(new TextEncoder().encode(s))), nodeCrypto.createHash('sha256').update(s).digest('hex'), 'sha256 of ' + s.length + ' bytes');
}
const code = 'K7Q2M9XD', mine = api.codeRoom(code), theirs = kotlinRoom(code);
assert.strictEqual(mine.id, theirs.id);
assert.strictEqual(api.toHex(mine.key), theirs.key.toString('hex'));
assert.strictEqual(api.partyCodeOf(' k7q2-m9xd '), 'K7Q2M9XD');
assert.strictEqual(api.partyCodeOf('K7Q2-M9X'), null);
assert.strictEqual(api.partyCodeOf('i0lo-ABCD'), '1010ABCD');
assert.strictEqual(api.catchUpRate(0.1, 1), 1);
assert.strictEqual(api.catchUpRate(1, 1), 1.08);
assert.strictEqual(api.magnetHash('magnet:?xt=urn:btih:08ADA5A7A6183AAE1E09D831DF6748D566095A10&dn=x'), '08ada5a7a6183aae1e09d831df6748d566095a10');
const b32 = hex => { let bits = ''; Buffer.from(hex, 'hex').forEach(b => { bits += b.toString(2).padStart(8, '0'); }); return bits.match(/.{5}/g).map(x => 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'[parseInt(x, 2)]).join(''); };
assert.strictEqual(api.magnetHash('magnet:?xt=urn:btih:' + b32('08ada5a7a6183aae1e09d831df6748d566095a10')), '08ada5a7a6183aae1e09d831df6748d566095a10');

(async () => {
  const key = await globalThis.crypto.subtle.importKey('raw', mine.key, { name: 'AES-GCM' }, false, ['encrypt', 'decrypt']);
  // Sealed here, opened as Kotlin does (iv 12 + ciphertext + tag 16).
  const sealed = Buffer.from(await api.seal(key, '{"t":"hello"}'), 'hex');
  const d = nodeCrypto.createDecipheriv('aes-128-gcm', theirs.key, sealed.subarray(0, 12));
  d.setAuthTag(sealed.subarray(sealed.length - 16));
  assert.strictEqual(Buffer.concat([d.update(sealed.subarray(12, sealed.length - 16)), d.final()]).toString(), '{"t":"hello"}');
  // Sealed as Kotlin does, opened here; and noise from a stranger opens to nothing.
  const iv = nodeCrypto.randomBytes(12), c = nodeCrypto.createCipheriv('aes-128-gcm', theirs.key, iv);
  const ct = Buffer.concat([c.update('{"t":"chat"}'), c.final()]);
  assert.strictEqual(await api.unseal(key, Buffer.concat([iv, ct, c.getAuthTag()]).toString('hex')), '{"t":"chat"}');
  assert.strictEqual(await api.unseal(key, nodeCrypto.randomBytes(40).toString('hex')), null);

  // The room's clock: ten minutes in standby, with the TV's own clock standing still, are added at once; what was measured
  // before doesn't outvote what comes after, nor does an answer asked for before; and somebody setting the time changes nothing.
  {
    let own = 1000, wall = 5e6;
    const pings = [], own2 = ctx.performance;
    ctx.performance = { now: () => own };
    ctx.DateWas = vm.runInContext('Date.now', ctx);
    vm.runInContext('Date', ctx).now = () => wall;
    const room = vm.runInContext('new Room("r", new Uint8Array(16), false, "")', ctx), pass = ms => { own += ms; wall += ms; };
    room.ws = { send: t => pings.push(JSON.parse(t).c) };
    const real = () => wall + 9e6, answered = c => { pass(100); room.receive(JSON.stringify({ t: 'time', c, s: real() - (own - c) / 2 })); };
    for (let i = 0; i < 8; i++) { room.askTime(); answered(pings.pop()); pass(1000); }
    assert.ok(Math.abs(room.now() - real()) < 2, 'settled');
    room.askTime();
    const before = pings.pop();
    pass(200);
    wall += 600e3;
    assert.ok(Math.abs(room.now() - real()) < 2 && pings.length === 1, 'the sleep added, and asked anew');
    answered(before);
    assert.strictEqual(room.samples.length, 0);
    answered(pings.pop());
    assert.ok(room.samples.length === 1 && Math.abs(room.now() - real()) < 2);
    const was = room.now();
    wall -= 3600e3;
    assert.strictEqual(room.now(), was, 'the clock set back');
    ctx.performance = own2;
    vm.runInContext('Date.now = DateWas', ctx);
  }

  // A guest whose film loads while the leader is paused: paused as it is ready, not started and left playing.
  Object.assign(ctx, { setInterval, clearInterval, h: () => ({}), add() {}, swap() {}, settings: () => ({}) });
  const film = { loaded: false, did: [] };
  const state = { playing: false, pos: 9, rate: 1, stamp: 0, wait: [], media: { file: 'Show.S01E03.mkv' } };
  Object.assign(ctx, { film, state });
  vm.runInContext(`Party.room = { leader: false, accepted: true, ownSource: true, lastState: null, hello() {}, setStatus() {}, now: () => 0, myName: () => 'me' };
    this.drv = partyDriver({ loaded: () => film.loaded, starved: () => false, paused: () => false, time: () => 9, rate: () => 1, fileName: () => 'Show.S01E03.mkv', imdb: () => null,
      setPaused: on => film.did.push(on), say() {}, showRate() {}, steerRate() {}, jump() {}, repaint() {} });
    Party.room.lastState = state; Party.emit('state', state);`, ctx);
  assert.deepStrictEqual(film.did, [], 'a film still loading is let load');
  film.loaded = true;
  await new Promise(r => setTimeout(r, 700));
  assert.deepStrictEqual(film.did, [true]);
  ctx.drv.stop();
  console.log('ok: codes, room id and key, sealing both ways, and a guest that loads while the leader is paused');
})().catch(e => { console.error(e); process.exit(1); });
