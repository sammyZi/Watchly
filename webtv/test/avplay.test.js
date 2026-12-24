// Samsung's player, over an AVPlay that takes no call while a file opens or a jump is on its way (each one is a TV that
// stands still), and the styles that kept its picture black. node test/avplay.test.js
'use strict';
const assert = require('assert'), fs = require('fs'), path = require('path'), vm = require('vm');
const read = f => fs.readFileSync(path.join(__dirname, '../app', f), 'utf8');
const wait = ms => new Promise(r => setTimeout(r, ms));

let st = 'NONE', busy = false, bad = [], calls = [], asks = 0, prepared = null, landed = null, hear = {};
const av = new Proxy({}, { get: (_, n) => (...a) => {
  if (busy && n !== 'getState' && n !== 'close') bad.push(n);
  if (/^get/.test(n)) asks++; else calls.push(n + (typeof a[0] === 'number' || typeof a[0] === 'string' ? ' ' + a[0] : ''));
  if (n === 'open') st = 'IDLE';
  if (n === 'setListener') hear = a[0];
  if (n === 'prepareAsync') { busy = true; prepared = () => { busy = false; st = 'READY'; a[0](); }; }
  if (n === 'seekTo') { busy = true; landed = () => { busy = false; a[1](); }; }
  if (n === 'play') st = 'PLAYING';
  if (n === 'pause') st = 'PAUSED';
  if (n === 'stop') st = 'IDLE';
  if (n === 'close') { st = 'NONE'; busy = false; }
  return { getState: st, getCurrentTime: 5000, getDuration: 100000, getTotalTrackInfo: [], getCurrentStreamInfo: [] }[n];
} });
const node = () => ({ style: {}, classList: { toggle() {} }, set onload(f) { setTimeout(f); } });
const document = { createElement: node, head: { appendChild() {} }, body: Object.assign(node(), { insertBefore() {} }), documentElement: node(), addEventListener() {} };
const window = { tizen: {}, webapis: { avplay: av }, addEventListener() {} };
const ctx = vm.createContext({ window, document, navigator: { userAgent: '' }, setTimeout, clearTimeout, console, Promise });
vm.runInContext(read('tv.js'), ctx);

(async () => {
  const p = await ctx.TV.player(), heard = [];
  p.on(k => heard.push(k));

  // Asked, paused, given a speed and left while it opens: AVPlay hears of none of it until it is open.
  p.load('u', 60);
  ctx.TV.avplay(a => a.setSpeed(2));
  p.time(); p.duration(); p.paused(); p.audioTracks(); p.textTracks();
  assert.ok(!calls.includes('setSpeed 2'));
  prepared();
  assert.ok(calls.includes('setSpeed 2') && calls.includes('seekTo 60000'), calls.join());
  p.time(); p.paused();
  assert.ok(!heard.includes('playing'), 'it plays once it is at its spot');
  landed();
  assert.ok(heard.includes('playing'));

  // Many questions, one look at the TV.
  asks = 0;
  for (let i = 0; i < 20; i++) { p.time(); p.duration(); p.paused(); }
  assert.ok(asks <= 3, asks + ' calls');
  assert.strictEqual(p.duration(), 100);

  // Three quick jumps: the first, then only the last; paused meanwhile, it pauses once it lands.
  calls = [];
  p.seek(10); p.seek(20); p.seek(30);
  assert.strictEqual(p.time(), 30);
  p.pause();
  assert.strictEqual(p.paused(), true);
  landed();
  assert.deepStrictEqual(calls, ['seekTo 10000', 'seekTo 30000']);
  landed();
  assert.deepStrictEqual(calls, ['seekTo 10000', 'seekTo 30000', 'pause']);

  // Left while the next one opens: closed at once, and what it says afterwards counts for nothing.
  p.load('v', 0);
  const late = prepared;
  heard.length = 0; calls = [];
  p.stop();
  assert.deepStrictEqual(calls, ['close']);
  late();
  assert.deepStrictEqual(heard, []);

  // Tizen 6: ready, and it never says so.
  p.load('w', 0);
  busy = false; st = 'READY';
  await wait(700);
  assert.ok(heard.includes('playing'));
  p.stop();
  assert.deepStrictEqual(bad, []);

  // The picture is seen through #avplay: it fills the screen, and the page's own <video> isn't put over it.
  const css = read('style.css');
  assert.ok(/#avplay \{[^}]*width: 100%; height: 100%/.test(css));
  assert.ok(!/\.playing #video/.test(css), 'an empty black <video> over the picture');
  assert.ok(/body\.playing \{ background: transparent/.test(css));
  console.log('avplay: ok');
  process.exit(0);
})().catch(e => { console.error(e); process.exit(1); });
