// node service/remote.test.js — a phone pairs by the digits and by the code, is heard, and is turned away once removed;
// its side is written here from RemoteLink.kt and RemoteAsk.kt, the powers with BigInt rather than Diffie-Hellman.
'use strict';
const assert = require('assert'), crypto = require('crypto'), dgram = require('dgram'), http = require('http'), net = require('net');
const remote = require('./remote'), mdns = require('./mdns');

const HOST = '127.0.0.1', ID = '0011223344556677', KEY = '00112233445566778899aabbccddeeff';
const sha = (kind, s) => crypto.createHash(kind).update(s).digest();
const P = BigInt('0x' + crypto.getDiffieHellman('modp14').getPrime('hex')); // Node's own copy of the 2048-bit prime
const pow = (b, e) => { let r = 1n; for (b %= P; e; e >>= 1n) { if (e & 1n) r = r * b % P; b = b * b % P; } return r; };
const big = b => BigInt('0x' + b.toString('hex'));
const random = n => crypto.randomBytes(n);

/** A line to the TV: say(text), and hear() for the next one, null once it has closed. */
function dial(port) {
  const s = net.connect(port, HOST), got = [], wait = [];
  let rest = '', closed = false;
  s.on('error', () => {});
  s.on('data', d => { rest += d; for (let i; (i = rest.indexOf('\n')) >= 0; rest = rest.slice(i + 1)) { const l = rest.slice(0, i); if (wait.length) wait.shift()(l); else got.push(l); } });
  s.on('close', () => { closed = true; wait.splice(0).forEach(f => f(null)); });
  return { s, say: l => s.write(l + '\n'), hear: () => got.length ? Promise.resolve(got.shift()) : closed ? Promise.resolve(null) : new Promise(r => wait.push(r)) };
}
async function link(port, key) {
  const l = dial(port), mine = random(16).toString('hex');
  l.say('WATCHLY1 ' + sha('sha256', 'id:' + key).toString('hex').slice(0, 16) + ' ' + mine);
  const theirs = await l.hear();
  if (!theirs || theirs === 'no') return theirs;
  const of = from => crypto.createHmac('sha256', Buffer.from(key, 'hex')).update(mine + ':' + theirs + ':' + from).digest();
  let sent = 0, got = 0;
  return { raw: l, send: m => l.say(remote.seal(of('phone'), sent++ + ':' + JSON.stringify(m))), read: async () => {
    const text = remote.unseal(of('tv'), await l.hear() || '');
    if (text === null) return null;
    assert.strictEqual(text.split(':')[0], String(got++));
    return JSON.parse(text.slice(text.indexOf(':') + 1));
  } };
}
/** What the digits [typed] come to; [seen] gives those on the TV. */
async function pair(port, typed) {
  const l = dial(port), said = [];
  l.say('WATCHLYPAIR ' + Buffer.from('Sam’s phone').toString('hex'));
  if (await l.hear() !== 'code') return ['busy'];
  const shown = (await news(n => n.ask)).ask;
  assert.strictEqual(shown.name, 'Sam’s phone');
  assert.ok(/^\d{4}$/.test(shown.code));
  for (const t of typed) {
    const code = t === 'right' ? shown.code : shown.code === t ? '0000' : t;
    const secret = big(random(32)), mine = pow(pow(big(sha('sha512', 'watchly:' + ID + ':' + code)), 2n), secret);
    l.say(mine.toString(16));
    const theirs = BigInt('0x' + await l.hear());
    const mix = sha('sha256', mine.toString(16) + ':' + theirs.toString(16) + ':' + pow(theirs, secret).toString(16));
    const proof = w => crypto.createHmac('sha256', mix).update(w).digest('hex');
    l.say(proof('phone'));
    const r = await l.hear();
    said.push(r === proof('tv') ? proof('key').slice(0, 32) : r);
  }
  return said;
}
// The app's side, through serve() as over the loopback.
let port = 0;
const app = http.createServer((req, res) => remote.serve(req, res, req.url.slice(1), HOST));
const ask = (what, body) => new Promise((ok, no) => {
  const r = http.request({ host: HOST, port: app.address().port, path: '/' + what, method: 'POST' }, res => { let s = ''; res.on('data', d => { s += d; }); res.on('end', () => ok(JSON.parse(s))); });
  r.on('error', no);
  r.end(JSON.stringify(body || {}));
});
const heard = [];
async function news(want) {
  for (;;) {
    const at = heard.findIndex(want);
    if (at >= 0) return heard.splice(at, 1)[0];
    heard.push(...((await ask('next')).news || []));
  }
}

(async () => {
  await new Promise(r => app.listen(0, HOST, r));
  const start = phones => ask('open', { id: ID, name: 'LG 43UR', phones }).then(r => { assert.ok(r.port, JSON.stringify(r)); port = r.port; });
  await start([]);

  // By the digits: a miss, then the right ones, and the key is one the TV knows.
  const [miss, key] = await pair(port, ['1234', 'right']);
  assert.strictEqual(miss, 'no');
  assert.strictEqual(key.length, 32);
  assert.deepStrictEqual((await news(n => n.paired)).paired, { key, name: 'Sam’s phone' });
  await news(n => n.asked);
  assert.deepStrictEqual(await pair(port, ['1111', '2222', '3333']), ['no', 'no', 'over'], 'three misses end it');

  const phone = await link(port, key);
  phone.send({ name: 'Sam’s phone' });
  const on = await news(n => n.on);
  await ask('state', { name: 'LG 43UR', nav: true });
  assert.deepStrictEqual(await phone.read(), { name: 'LG 43UR', nav: true });
  phone.send({ t: 'text', id: 3, v: '日本 "x"\nline' });
  assert.deepStrictEqual(await news(n => n.from === on.on), { from: on.on, m: { t: 'text', id: 3, v: '日本 "x"\nline' } });
  await ask('state', { name: 'LG 43UR', nav: false });
  assert.strictEqual((await phone.read()).nav, false);

  // Not sealed by it, or by a key the TV doesn't know: the line ends, and nothing is heard.
  const forger = dial(port);
  forger.say('WATCHLY1 ' + remote.keyId(key) + ' ' + '0'.repeat(32));
  await forger.hear();
  forger.say('ab'.repeat(40));
  assert.strictEqual(await forger.hear(), null);
  assert.strictEqual(await link(port, KEY), 'no');

  // By the code on the screen, once; its page is there only while it is.
  const get = at => new Promise(ok => http.get({ host: HOST, port, path: at }, r => { let s = ''; r.on('data', d => { s += d; }); r.on('end', () => ok([r.statusCode, s])); }));
  assert.strictEqual((await get('/r'))[0], 404);
  const url = (await ask('offer')).url, scanned = /#([0-9a-f]{32})([0-9a-f]{16})$/.exec(url);
  assert.strictEqual(scanned[2], ID);
  const page = await get('/r');
  assert.strictEqual(page[0], 200);
  assert.ok(page[1].includes('watchly://tv-remote?at=' + HOST + ':' + port + '&id=' + ID + '&name=LG%2043UR&key=') && !page[1].includes(scanned[1]), 'the key is not on the page');
  const second = await link(port, scanned[1]);
  second.send({ name: 'Tab' });
  assert.strictEqual((await second.read()).name, 'LG 43UR');
  assert.deepStrictEqual(await news(n => n.paired), { paired: { key: scanned[1], name: 'Tab' }, code: true });

  // Removed on the TV: cut off, and not known again. The other stays.
  await start([{ key, name: 'Sam’s phone' }]);
  while (await second.read());
  assert.strictEqual(await link(port, scanned[1]), 'no');
  assert.ok(await phone.read());

  // Numbers that would give the same key whatever the digits are.
  for (const n of ['0', '1', (P - 1n).toString(16), P.toString(16), 'xyz', '', 'f'.repeat(513)]) assert.strictEqual(remote.number(n), null, n.slice(0, 9));
  assert.ok(remote.number((P - 2n).toString(16)));

  // Listed: a question from any port is answered with the service, where it is and what it is called.
  const q = Buffer.concat([Buffer.from([0, 9, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 11]), Buffer.from('_watchly-tv'), Buffer.from([4]), Buffer.from('_tcp'), Buffer.from([5]), Buffer.from('local'), Buffer.from([0, 0, 12, 0, 1])]);
  assert.deepStrictEqual(mdns.questions(q), [{ name: '_watchly-tv._tcp.local', type: 12, unicast: false }]);
  assert.deepStrictEqual(mdns.questions(Buffer.concat([q.slice(0, 12), Buffer.from([0xc0, 12, 0, 12, 0, 1])])), [], 'a name that points at itself');
  const udp = dgram.createSocket('udp4');
  const reply = await new Promise(ok => {
    udp.on('message', ok);
    const again = setInterval(() => udp.send(q, 5353, HOST), 200);
    setTimeout(() => { clearInterval(again); ok(null); }, 3000);
  });
  udp.close();
  if (reply) assert.ok(reply.readUInt16BE(0) === 9 && reply.includes('Watchly-' + ID) && reply.includes('name=LG 43UR'));
  else console.log('skipped the listing: another program has port 5353 here');

  await ask('close');
  while (await phone.read());
  assert.deepStrictEqual(await ask('next'), { closed: true });
  console.log('remote ok');
  process.exit(0);
})().catch(e => { console.error(e); process.exit(1); });
