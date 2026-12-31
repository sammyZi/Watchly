// node test/play.test.js — a film in the player itself, over a TV that only takes notes and a page and a clock made of
// nothing: TorBox giving up mid-film, a stream that breaks off, a key held down, the remote's Next.
'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');

/* ---- A clock that is wound by hand ---- */
let now = 1.7e12, timers = [], ids = 0;
const later = (f, ms, every) => { timers.push({ id: ++ids, at: now + (ms || 0), f, every }); return ids; };
const drop = id => { timers = timers.filter(t => t.id !== id); };
const flush = () => new Promise(r => setImmediate(r));
async function pass(ms, each) {
  const until = now + ms;
  await flush();
  for (;;) {
    const next = timers.filter(t => t.at <= until).sort((a, b) => a.at - b.at || a.id - b.id)[0];
    if (!next) break;
    if (each) each(next.at - now);
    now = next.at;
    if (next.every) next.at += next.every; else drop(next.id);
    next.f();
    await flush();
  }
  if (each) each(until - now);
  now = until;
}

/* ---- As much of a page as the player asks of one ---- */
const NAMES = /\.([\w-]+)|\[([\w-]+)(?:="([^"]*)")?\]|^(\w+)/g;
class El {
  constructor(tag) { this.tagName = tag.toUpperCase(); this.children = []; this.parentNode = null; this.attrs = {}; this.on = {}; this.names = new Set(); this.text = ''; this.offsetWidth = 960; this.style = { setProperty() {}, cssText: '' };
    this.classList = { add: (...n) => n.forEach(x => this.names.add(x)), remove: (...n) => n.forEach(x => this.names.delete(x)), contains: n => this.names.has(n),
      toggle: (n, on) => { if (on === undefined ? !this.names.has(n) : on) this.names.add(n); else this.names.delete(n); } }; }
  get className() { return [...this.names].join(' '); } set className(v) { this.names = new Set(v.split(' ').filter(Boolean)); }
  get firstChild() { return this.children[0] || null; } get lastChild() { return this.children[this.children.length - 1] || null; }
  get textContent() { return this.text + this.children.map(c => c.textContent).join(''); } set textContent(v) { this.children = []; this.text = String(v); }
  appendChild(c) { if (c.parentNode) c.parentNode.removeChild(c); c.parentNode = this; this.children.push(c); return c; }
  insertBefore(c) { return this.appendChild(c); }
  removeChild(c) { this.children.splice(this.children.indexOf(c), 1); c.parentNode = null; return c; }
  contains(x) { for (; x; x = x.parentNode) if (x === this) return true; return false; }
  setAttribute(k, v) { this.attrs[k] = String(v); if (k === 'class') this.className = String(v); } getAttribute(k) { return k in this.attrs ? this.attrs[k] : null; } hasAttribute(k) { return k in this.attrs; }
  addEventListener(k, f) { (this.on[k] = this.on[k] || []).push(f); }
  fire(k, e) { for (let x = this; x; x = x.parentNode) (x.on[k] || []).forEach(f => f(e)); }
  is(sel) { let ok = true; sel.replace(NAMES, (_, name, attr, val, tag) => { if (name ? !this.names.has(name) : attr ? !(attr in this.attrs) || (val != null && this.attrs[attr] !== val) : this.tagName !== tag.toUpperCase()) ok = false; }); return ok; }
  querySelectorAll(sel) { const last = sel.split(' ').pop(); return this.children.reduce((l, c) => l.concat(c.is && c.is(last) ? [c] : [], c.querySelectorAll ? c.querySelectorAll(last) : []), []); }
  querySelector(sel) { return this.querySelectorAll(sel)[0] || null; }
  closest(sel) { for (let x = this; x; x = x.parentNode) if (x.is(sel)) return x; return null; }
  getClientRects() { return [1]; } getBoundingClientRect() { return { left: 0, right: 0, width: 0, top: 0, bottom: 0 }; }
}
const byId = {}, body = new El('body'), kept = {};
const document = { body, head: new El('head'), documentElement: new El('html'), activeElement: body, addEventListener() {}, createElement: t => new El(t), createElementNS: (_, t) => new El(t),
  createTextNode: t => ({ textContent: t, parentNode: null }), getElementById: id => byId[id] || (byId[id] = body.appendChild(new El('div'))) };

/* ---- The TV: what it is asked for, and what the test has it say ---- */
const tv = { loads: [], seeks: [], t: 0, d: 6000, still: true, tell: () => {} };
const answers = u => {
  if (/checkcached/.test(u)) return { data: [{ hash: HASH, files: [{ name: 'Film/Film.mkv', size: 9e9 }] }] };
  if (/createtorrent/.test(u)) return { data: { torrent_id: 1 } };
  if (/mylist/.test(u)) return { data: { download_finished: true, files: [{ id: 2, name: 'Film/Film.mkv', size: 9e9 }] } };
  if (/requestdl/.test(u)) return { data: 'https://torbox.test/film.mp4' };
  if (/ru\.srt/.test(u)) return Uint8Array.from([...Buffer.from('1\n00:00:01,000 --> 00:00:09,000\n'), 0xCF, 0xF0, 0xE8, 0xE2, 0xE5, 0xF2]); // Windows-1251
};
const HASH = 'a'.repeat(40), asked = [];
let files = [{ name: 'Sample.mkv', length: 1e6 }, { name: 'Film.mkv', length: 9e9 }], extra = () => null;
const TV = {
  platform: 'webos', focus: el => { document.activeElement = el || body; }, avplay() {}, move: () => false, service: () => Promise.resolve('http://127.0.0.1:6987'),
  sound: () => Promise.resolve({ no: [], convert: false }),
  getJSON: u => {
    asked.push(u);
    const own = extra(u);
    if (own) return Promise.resolve(own);
    if (/\/create\?/.test(u)) return Promise.resolve({ idx: 0, files });
    if (/\/stats/.test(u)) return Promise.resolve({ open: true, peers: 3, down: 0, ahead: 9e9, left: 9e9 });
    return Promise.reject(new Error('HTTP 404'));
  },
  player: () => Promise.resolve({
    on: f => { tv.tell = f; }, load: (u, t, hold) => { tv.loads.push(u.replace(/\?.*/, '') + '@' + t); tv.t = t; tv.still = false; if (hold) hold(() => tv.tell('playing')); else { tv.tell('ready'); } },
    play() { tv.still = false; }, pause() { tv.still = true; }, paused: () => tv.still, time: () => tv.t, duration: () => tv.d, seek: t => { tv.t = t; tv.seeks.push(Math.round(t)); }, stop() {}, audioTracks: () => [], setAudio() {}
  })
};
class Clock extends Date { constructor(...a) { super(...(a.length ? a : [now])); } static now() { return now; } }
const ctx = vm.createContext({ TV, document, console: { warn() {}, log: console.log }, Date: Clock, URL, FormData: function () { this.append = () => {}; }, TextDecoder, atob, Image: function () { return new El('img'); }, innerWidth: 960, innerHeight: 540, addEventListener() {},
  navigator: { language: 'en', userAgent: '' }, setTimeout: (f, ms) => later(f, ms), clearTimeout: drop, setInterval: (f, ms) => later(f, ms, ms), clearInterval: drop,
  localStorage: { getItem: k => (k in kept ? kept[k] : null), setItem: (k, v) => { kept[k] = v; }, removeItem: k => { delete kept[k]; }, key: i => Object.keys(kept)[i], get length() { return Object.keys(kept).length; } },
  fetch: u => { const a = answers(u); return a ? Promise.resolve({ ok: true, json: () => Promise.resolve(a), arrayBuffer: () => Promise.resolve(a.buffer) }) : Promise.reject(new Error('no net')); } });
ctx.window = ctx;
['icons', 'pgs', 'pick', 'core', 'data', 'servers', 'sync', 'party', 'title', 'sound', 'player'].forEach(f => vm.runInContext(fs.readFileSync(path.join(__dirname, '../app', f + '.js'), 'utf8'), ctx, { filename: f + '.js' }));
const run = s => vm.runInContext(s, ctx);
run('ICONS').x = [];

const running = ms => { if (!tv.still) tv.t += ms / 1000; }; // the film goes on as the clock does
const said = () => document.getElementById('toast').textContent;
/** A key as shell.js passes it on: to the page, then to the layer on top. */
function press(k, o) {
  const e = Object.assign({ keyCode: { left: 37, right: 39, next: 176 }[k] || 0, repeat: false }, o);
  document.activeElement.fire('keydown', e);
  run('topLayer()').onKey(k);
  if (!o) document.activeElement.fire('keyup', e);
}
const film = () => ({ meta: { id: 'tt1', type: 'movie', name: 'Film' }, videoId: 'tt1', start: 0 });
const hitOf = o => Object.assign({ id: HASH, name: 'Film.mkv', release: 'Film', stream: { infoHash: HASH }, addon: 'A', size: 9e9 }, o);
function play(c, h, all) { tv.loads.length = tv.seeks.length = asked.length = 0; tv.d = 6000; ctx.args = [c, h, all || [h]]; run('playHit(args[0], args[1], args[2])'); }

(async () => {
  run("setTorboxKey('k'); setSettings({ contentWarnings: false, partyOn: false })");

  // TorBox fails 20 minutes in, its player's own time gone: the same file from peers, from there.
  play(film(), hitOf());
  await pass(500);
  assert.deepStrictEqual(tv.loads, ['https://torbox.test/film.mp4@0']);
  tv.tell('playing');
  tv.t = 1200;
  await pass(2000, running);
  tv.t = 0;
  tv.tell('error', 'gone');
  await pass(500);
  assert.strictEqual(said(), 'TorBox stopped — streaming from peers instead.');
  assert.strictEqual(tv.loads.length, 2, tv.loads.join());
  assert.ok(/6987\/a{40}\/1@120[12]/.test(tv.loads[1]), 'the film, not the sample the service took: ' + tv.loads[1]);
  tv.tell('error', 'gone');
  await pass(500);
  assert.strictEqual(run('playing'), null, 'the peers’ failure is the film’s');

  // It opens and never plays: 45 s, then peers. One that plays is left alone.
  play(film(), hitOf());
  await pass(44000);
  assert.strictEqual(tv.loads.length, 1);
  await pass(2000);
  assert.ok(/^TorBox didn't start/.test(said()) && tv.loads.length === 2, tv.loads.join());
  play(film(), hitOf());
  await pass(500);
  tv.tell('playing');
  await pass(60000, running);
  assert.strictEqual(tv.loads.length, 1);
  run('playing.close()');
  console.log('ok: TorBox to peers');

  // A plain link that breaks off half way, the TV putting it at its very end: from where it was, three times and no more.
  const link = hitOf({ id: 'https://x.test/film.mp4', direct: true, stream: { url: 'https://x.test/film.mp4' } });
  play(film(), link);
  await pass(500);
  tv.tell('playing');
  tv.t = 3000;
  for (let i = 1; i <= 3; i++) {
    await pass(2000, running);
    tv.t = tv.d; tv.still = true;
    tv.tell('ended');
    await pass(500);
    assert.ok(tv.loads.length === 1 + i && /film\.mp4@30\d\d/.test(tv.loads[i]) && !tv.still, tv.loads.join());
    tv.tell('playing');
  }
  assert.ok(run('spotOf')('tt1').t < 5000, 'not watched to its end');
  await pass(1000, running);
  tv.t = tv.d;
  tv.tell('ended');
  await pass(500);
  assert.strictEqual(run('playing'), null);
  // One that ends where films do: the end.
  play(film(), link);
  await pass(500);
  tv.tell('playing');
  tv.t = 5970;
  await pass(500);
  tv.t = tv.d;
  tv.tell('ended');
  await pass(500);
  assert.deepStrictEqual([tv.loads.length, run('playing')], [1, null]);
  console.log('ok: a stream that broke off');

  // The bar hidden: each press jumps at once. Held, on a TV that says it repeats and one that doesn't: the first jump, then one.
  play(film(), link);
  await pass(500);
  tv.tell('playing');
  await pass(6000);
  assert.ok(!run('topLayer()').el.classList.contains('bar'));
  tv.t = 1000;
  press('right'); press('right'); press('left');
  assert.deepStrictEqual(tv.seeks, [1010, 1020, 1010]);
  for (const says of [true, false]) {
    tv.seeks.length = 0;
    tv.t = 1000;
    press('right', {});
    assert.deepStrictEqual(tv.seeks, [1010]);
    for (let i = 1; i <= 17; i++) { await pass(100); press('right', { repeat: says }); }
    assert.deepStrictEqual(tv.seeks, [1010], 'nothing more while it is held');
    document.activeElement.fire('keyup', {});
    await pass(800);
    assert.deepStrictEqual(tv.seeks, [1010, 1010 + 2 * 10 + 5 * 30 + 8 * 60 + 2 * 120]);
  }
  // Back while it is held: no jump, and still in the film.
  tv.seeks.length = 0;
  press('left', { repeat: true });
  run('topLayer()').onBack();
  await pass(800);
  assert.deepStrictEqual([tv.seeks.length, !!run('playing')], [0, true]);
  run('playing.close()');
  console.log('ok: a key held down');

  // A subtitle found online, in an old encoding, is there again the next time, and on where it is in the Settings language.
  run("setSettings({ subLang: 'rus' })");
  const c = film();
  play(c, link);
  await pass(500);
  tv.tell('playing');
  c.subs.push({ url: 'https://x.test/' + 'x'.repeat(1000), lang: 'eng' }, { url: 'https://x.test/ru.srt', lang: 'rus', name: 'Film' }); // as Find subtitles adds them
  tv.t = 100;
  run('playing.close()');
  assert.strictEqual(run('spotOf')('tt1').subs.map(s => s.url).join(), 'https://x.test/ru.srt','a link as long as a text isn’t kept');
  play(film(), link);
  await pass(500);
  tv.t = 5;
  tv.tell('playing');
  await pass(1000, running);
  assert.strictEqual(run('topLayer()').el.querySelector('.subs').textContent, 'Привет');
  run('playing.close()');
  console.log('ok: subtitles remembered');

  // Stats for nerds, over a torrent's .mkv: what is in past the picture in minutes, the seeds, the sound's layout and rate.
  run("setTorboxKey('')");
  extra = u => /\/stats/.test(u) ? { open: true, peers: 12, seeds: 5, down: 0, downloaded: 0, have: 1, pieces: 2, ahead: 9e9, left: 9e9, edge: 4.5e9 }
    : /\/create/.test(u) ? { idx: 1, files } : /audio\/tracks/.test(u) ? { tracks: [{ number: 2, codec: 'A_EAC3', language: 'eng', name: '', channels: 6, rate: 48000, def: true }] } : null;
  play(film(), hitOf());
  await pass(1500);
  run('topLayer()').el.querySelector('[data-k="more"]').onclick();
  run('topLayer()').el.querySelectorAll('.opt').filter(x => /^Stats/.test(x.textContent))[0].onclick();
  tv.t = 1200;
  await pass(1000);
  const rows = run('topLayer()').el.querySelector('.statspanel').children.map(r => r.textContent).join('\n');
  assert.ok(/^Buffer30m 0s downloaded$/m.test(rows) && /12 peers {2}· {2}5 seeds/.test(rows) && /Dolby Digital Plus 5\.1 {2}· {2}48 kHz$/m.test(rows), rows);
  run('playing.close()');
  extra = () => null;
  console.log('ok: stats');

  // The remote's Next and Previous: the episode beside this one; pressed again while that opens, nothing.
  const show = { id: 'tt2', type: 'series', name: 'Show', videos: [1, 2, 3].map(e => ({ id: 'tt2:1:' + e, season: 1, episode: e, name: 'E' + e })) };
  const went = () => asked.filter(u => /addon\/stream/.test(u)).map(u => decodeURIComponent(u).slice(-12, -5)).join(' ');
  run('addons.push({ url: "http://addon", name: "A", on: true, resources: [{ name: "stream", types: ["series"] }] })');
  run("setTorboxKey('')");
  play({ meta: show, videoId: 'tt2:1:1', season: 1, episode: 1, start: 0 }, hitOf());
  await pass(1000);
  extra = u => /addon\/stream/.test(u) ? { streams: [{ infoHash: HASH, title: 'Show' }] } : /\/create/.test(u) ? new Promise(() => {}) : null; // the next one never opens
  press('prev');
  press('next');
  await pass(1500);
  press('next');
  await pass(1500);
  assert.strictEqual(went(), 'tt2:1:2');
  await pass(8000);
  press('next');
  await pass(1500);
  press('prev');
  await pass(1500);
  assert.strictEqual(went(), 'tt2:1:2 tt2:1:3');
  run('playing.close()');
  console.log('ok: Next and Previous');

  // Up next goes by the film's spot: it waits while paused, goes when rewound out of and comes back, and Cancel is for good.
  extra = u => /addon\/stream/.test(u) ? { streams: [] } : null;
  const at = (e, videos) => ({ meta: Object.assign({}, show, videos ? { videos } : null), videoId: 'tt2:1:' + e, season: 1, episode: e, start: 0 });
  const card = () => { const l = run('topLayer()'), c = l && l.el.querySelector('.upnext'); return c && c.querySelector('.playfill').textContent; };
  const open = async c => { play(c, link); await pass(500); tv.tell('playing'); await pass(500, running); };
  await open(at(1));
  tv.t = tv.d - 8.5;
  await pass(250);
  assert.strictEqual(card(), 'Play 9s');
  tv.still = true;
  await pass(20000, running);
  assert.strictEqual(card(), 'Play 9s', 'paused, it waits');
  tv.t = tv.d - 100;
  await pass(250);
  assert.strictEqual(card(), null);
  tv.t = tv.d - 5; tv.still = false;
  await pass(1000, running);
  assert.strictEqual(card(), 'Play 4s');
  run('topLayer()').onBack();
  await pass(1000, running);
  assert.deepStrictEqual([card(), went()], [null, 'tt2:1:2'], 'cancelled; its sources were only looked for');
  tv.t = tv.d; tv.still = true;
  tv.tell('ended');
  await pass(500);
  assert.strictEqual(run('playing'), null);

  // Left alone it goes on by itself. No source for the next: this one plays to its end and closes, not started over.
  await open(at(1));
  tv.t = tv.d - 2;
  await pass(1800, running);
  await pass(1500);
  assert.ok(/^No sources found for/.test(said()) && !tv.still && card() === null, said());
  tv.t = tv.d; tv.still = true;
  tv.tell('ended');
  await pass(3000);
  assert.deepStrictEqual([run('playing'), tv.still], [null, true]);

  // One not out yet isn't offered; one after it that is, is.
  const videos = [1, 2, 3].map(e => ({ id: 'tt2:1:' + e, season: 1, episode: e, name: 'E' + e, released: e === 2 ? new Date(now + 9e8).toISOString() : '2020-01-01' }));
  await open(at(1, videos.slice(0, 2)));
  assert.strictEqual(run('playing.film.next()'), false);
  run('playing.close()');
  await open(at(1, videos));
  tv.t = tv.d - 5;
  await pass(250);
  assert.ok(/E3 · E3/.test(run('topLayer()').el.querySelector('.upnext').textContent));
  run('playing.close()');
  console.log('ok: up next');

  // Breaks an evening long, each after it went on well: never the last of three.
  play(film(), link);
  await pass(500);
  tv.tell('playing');
  tv.t = 3000;
  for (let i = 1; i <= 6; i++) {
    await pass(8000, running);
    tv.t = tv.d; tv.still = true;
    tv.tell('ended');
    await pass(500);
    assert.strictEqual(tv.loads.length, 1 + i, 'break ' + i);
    tv.tell('playing');
  }
  run('playing.close()');
  console.log('ok: breaks far apart');

  // A pack whose names don't say: the viewer picks, nothing plays before, and Resume has the one picked.
  files = [{ name: 'one.mkv', length: 5e8 }, { name: 'info.nfo', length: 1 }, { name: 'two.mkv', length: 6e8 }];
  extra = u => /\/create/.test(u) ? { idx: -2, files } : /addon\/stream/.test(u) ? { streams: [] } : null;
  play(at(2), hitOf());
  await pass(1000);
  const asks = run('topLayer()').el.querySelectorAll('.opt');
  assert.deepStrictEqual([tv.loads.length, asks.map(x => x.querySelector('.lbl').textContent)], [0, ['one.mkv', 'two.mkv']]);
  assert.ok(asked.some(u => /create\?idx=-1&s=1&e=2/.test(u)));
  asks[1].onclick();
  await pass(500);
  assert.ok(/a{40}\/2@0/.test(tv.loads[0]), tv.loads[0]);
  tv.tell('playing');
  tv.t = 100;
  run('playing.close()');
  assert.strictEqual(run('spotOf')('tt2:1:2').stream.fileIdx, 2);
  // Back from the question is back from the film.
  play(at(2), hitOf());
  await pass(1000);
  run('topLayer()').onBack();
  await pass(500);
  assert.deepStrictEqual([run('playing'), tv.loads.length], [null, 0]);
  console.log('ok: which file');
  process.exit(0);
})().catch(e => { console.error(e); process.exit(1); });
