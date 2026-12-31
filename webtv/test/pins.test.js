// node test/pins.test.js — a profile's PIN and the waits after wrong tries, tinted pages, and the phone's newer settings (data.js).
'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const mem = {}, css = {};
let now = 1e12;
class FakeDate extends Date { static now() { return now; } }
const ctx = vm.createContext({
  console, setTimeout, Promise, JSON, Date: FakeDate, Math, URL, navigator: { language: 'en' },
  localStorage: { getItem: k => (k in mem ? mem[k] : null), setItem: (k, v) => { mem[k] = String(v); }, removeItem: k => { delete mem[k]; }, key: i => Object.keys(mem)[i], get length() { return Object.keys(mem).length; } },
  document: { documentElement: { style: { setProperty: (k, v) => { css[k] = v; } } }, getElementById: () => null, addEventListener() {} },
  SCALES: [['fit', 'Best fit']],
  TV: { platform: 'web', getJSON: () => Promise.reject(new Error('offline')) }
});
ctx.window = ctx;
const read = f => fs.readFileSync(path.join(__dirname, '..', 'app', f), 'utf8');
vm.runInContext(read('core.js') + '\n' + read('data.js'), ctx);
const run = js => vm.runInContext(js, ctx);
const deep = (a, b) => assert.deepStrictEqual(JSON.parse(JSON.stringify(a)), b);

// Four free, then 30 seconds, doubling up to 15 minutes.
deep([1, 4, 5, 6, 7, 9, 10, 99].map(run('pinWait')), [0, 0, 30e3, 60e3, 120e3, 480e3, 900e3, 900e3]);

run('saveProfiles([{ id: "a", name: "A" }, { id: "b", name: "B" }]); setPin("a", "1111", " my hint ")');
deep(run('profiles()'), [{ id: 'a', name: 'A', pin: '1111', hint: 'my hint' }, { id: 'b', name: 'B' }]);
const tries = pin => run('tryPin')('a', pin), left = () => run('pinWaitLeft')('a');
for (let i = 0; i < 4; i++) { assert.strictEqual(tries('0000'), false); assert.strictEqual(left(), 0); }
assert.strictEqual(tries('0000'), false);
assert.strictEqual(left(), 30e3);
assert.strictEqual(tries('1111'), false, 'shut, the right one is no way in either');
assert.strictEqual(left(), 30e3, 'and one while shut does not count');
assert(Object.keys(mem).indexOf('watchly.p.a.pinTries') >= 0, 'kept, so starting the app again is no way round');
now -= 1e9;
assert.strictEqual(left(), 30e3, 'a clock set back waits no longer than the whole of it');
now += 1e9 + 30e3;
assert.strictEqual(tries('0000'), false);
assert.strictEqual(left(), 60e3);
assert.strictEqual(run('pinWaitLeft')('b'), 0, 'another profile\'s box is not shut');
now += 60e3;
assert.strictEqual(tries('1111'), true);
for (let i = 0; i < 5; i++) tries('0000');
assert.strictEqual(left(), 30e3, 'the right one began the count again');

// Taken off, the hint goes with it; anything but four digits is no PIN; the profile removed, its tries are too.
run('pstore.who = profiles()[0]; setPin("a", "", "left over")');
deep(run('[profiles()[0], pstore.who]'), [{ id: 'a', name: 'A' }, { id: 'a', name: 'A' }]);
run('setPin("a", "12a4", "x")');
deep(run('profiles()[0]'), { id: 'a', name: 'A' });
run('removeProfile("a")');
deep(Object.keys(mem).filter(k => /^watchly\.p\.a\./.test(k)), []);

// The PIN Guest, a new profile and an unlocked one ask for (PinTest.kt): a grown-up's, where there is a kids profile to get out of.
const guard = list => { ctx.list = list; return run('saveProfiles(list); (pinGuard() || {}).id'); };
const kid = { id: 'kid', name: 'Kid', kids: true }, dad = { id: 'dad', name: 'Dad' }, mum = { id: 'mum', name: 'Mum', pin: '1234' };
deep([guard([kid, dad, mum]), guard([dad, mum]), guard([Object.assign({}, kid, { pin: '1111' }), dad])].map(x => x || ''), ['mum', '', '']);
run('saveProfiles([{ id: "b", name: "B" }])');

// Tinted, pages, cards and lines take a little of the accent; not, they are as they were.
run('pstore.who = profiles()[0]; setSettings({ accent: "#1E88E5" })');
deep([css['--bg'], css['--surface'], css['--surface2'], css['--stroke']], ['rgb(10,10,10)', 'rgb(24,24,24)', 'rgb(38,38,38)', 'rgb(51,51,51)']);
run('setSettings({ tintPages: true })');
deep([css['--bg'], css['--surface-rgb'], css['--stroke']], ['rgb(11,18,23)', '25,35,45', 'rgb(47,66,83)']);

// The phone's settings, by its names; its own font file is not on this TV, and one that makes no sense is as it comes.
const restored = st => { run('restoreBackup')(JSON.stringify({ app: 'watchly', data: { settings: JSON.stringify(st) } })); return run('settings()'); };
let s = restored({ askStillWatching: true, subLang: 'EN', subLang2: 'ES', hideSounds: true, contentWarnings: false, hideSpoilers: true, localDetails: false, tintPages: false, subEdge: 'shadow', subRaise: 12, subFont: 'serif' });
deep([s.stillWatching, s.subLang2, s.hideSounds, s.contentWarnings, s.hideSpoilers, s.localDetails, s.tintPages], [true, 'spa', true, false, true, false, false]);
deep(s.subtitles, { size: 'normal', yellow: false, box: false, edge: 'shadow', raise: 12, font: 'serif' });
s = restored({ askStillWatching: 'yes', contentWarnings: 3, subEdge: 'glow', subRaise: 7, subFont: '/data/fonts/mine.ttf' });
deep([s.stillWatching, s.contentWarnings, s.hideSounds, s.subtitles.edge, s.subtitles.raise, s.subtitles.font], [false, true, true, 'outline', 0, '']);
console.log('pins ok');
