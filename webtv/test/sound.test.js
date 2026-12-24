// node test/sound.test.js — which sound track a film plays with, and what happens when a TV or the converter refuses
// one, with a TV that only takes notes. The converting itself: service/audio/sound.test.js.
'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const TRACKS = {
  dts: { number: 2, codec: 'A_DTS', language: 'eng', name: '', channels: 6, def: true },
  ac3: { number: 3, codec: 'A_AC3', language: 'eng', name: 'Compatibility', channels: 6, def: false },
  talk: { number: 4, codec: 'A_AAC', language: 'eng', name: 'Director’s commentary', channels: 2, def: false },
  jpn: { number: 5, codec: 'A_FLAC', language: 'ja', name: '', channels: 2, def: false },
  opus: { number: 6, codec: 'A_OPUS', language: 'eng', name: '', channels: 2, def: false },
  hindi: { number: 7, codec: 'A_EAC3', language: 'hin', name: '', channels: 6, def: false }
};
const list = names => names.split(' ').map(n => TRACKS[n]);
const settle = () => new Promise(r => setTimeout(r, 5));

function open(names, o) {
  const asked = [], said = [], loads = [], sent = [];
  let on = null, control = { g: 0 };
  const ctx = vm.createContext({
    console: { warn() {} }, Promise, JSON, Object, setInterval, clearInterval, Blob: function () {}, enc: encodeURIComponent,
    setTimeout: (f, ms) => (ms > 5000 ? 0 : setTimeout(f, ms)),
    URL: { createObjectURL: () => 'blob:', revokeObjectURL() {} }, WebAssembly: {},
    Worker: function () { this.postMessage = m => { sent.push(m); ctx.worker = this; }; this.terminate = () => {}; },
    langCode: c => ({ ja: 'jpn', en: 'eng' }[c] || c), langName: c => ({ eng: 'English', ja: 'Japanese', hin: 'Hindi' }[c] || c),
    TV: {
      platform: o.platform || 'webos', service: () => Promise.resolve('http://127.0.0.1:6987'),
      sound: () => Promise.resolve({ no: o.no || ['DTS', 'Dolby TrueHD'], convert: o.convert !== false }),
      getJSON: u => {
        asked.push(u.replace(/^http:\/\/127\.0\.0\.1:6987/, '').replace(/&url=.*/, ''));
        if (/tracks/.test(u)) return names ? Promise.resolve({ tracks: list(names) }) : Promise.reject(new Error('not-matroska'));
        if (/open/.test(u)) return o.refuses && o.refuses.test(u) ? Promise.reject(new Error('cue-size')) : Promise.resolve({ id: 'x', path: '/audio-transcode/' + asked.length, format: 'dts', bitrate: 448 });
        if (/control/.test(u)) return Promise.resolve(control);
        return Promise.resolve({ g: 9 });
      }
    }
  });
  vm.runInContext(fs.readFileSync(path.join(__dirname, '../app/sound.js'), 'utf8') + '\nthis.withSound = withSound; this.pickSound = pickSound; this.soundHow = soundHow;', ctx);
  const tv = { t: 0, still: false };
  const p = {
    on: f => { on = f; }, load: (u, t, hold) => { loads.push(u.replace('http://127.0.0.1:6987', '') + '@' + t); tv.t = t; tv.still = !!hold; if (hold) hold(() => { tv.still = false; on('playing'); }); else { on('ready'); on('playing'); } },
    play() { tv.still = false; }, pause() { tv.still = true; }, paused: () => tv.still, time: () => tv.t, duration: () => 5400, seek: t => { tv.t = t; }, stop() {},
    audioTracks: () => o.lists || [], setAudio: id => loads.push('native ' + id)
  };
  if (o.platform === 'tizen') p.beforeSeek = f => { tv.before = f; };
  const s = ctx.withSound(p, { name: 'Film.mkv', lang: o.lang || '', say: t => said.push(t) });
  const events = [];
  s.on(k => events.push(k));
  s.load('http://127.0.0.1:6987/hash/0', o.start || 0, null);
  return { ctx, s, tv, asked, said, loads, sent, events, tell: (...a) => on(...a), control: c => { control = c; } };
}

(async () => {
  // Which track: the film's own language, one that plays before one to convert, never the commentary for it.
  const { ctx } = open('ac3', {}), no = ['DTS', 'Dolby TrueHD'];
  const pick = (names, lang, tv) => { const t = ctx.pickSound(list(names), lang, x => ctx.soundHow(x, tv || { no, convert: true })); return t && t.codec; };
  assert.strictEqual(pick('dts ac3 talk', ''), 'A_AC3');
  assert.strictEqual(pick('dts talk hindi', ''), 'A_DTS');
  assert.strictEqual(pick('dts talk hindi', 'hin'), 'A_EAC3');
  assert.strictEqual(pick('ac3 jpn', 'jpn'), 'A_FLAC');
  assert.strictEqual(pick('dts hindi', '', { no, convert: false }), 'A_EAC3');
  assert.strictEqual(pick('dts', '', { no, convert: false }), null);

  // Sound every TV plays: the film as it is, nothing said.
  let f = open('ac3 talk', { start: 60 });
  await settle();
  assert.deepStrictEqual(f.loads, ['/hash/0@60']);
  assert.deepStrictEqual(f.said, []);
  assert.strictEqual(f.s.time(), 60);

  // Not an .mkv after all: as it is.
  f = open(null, {});
  await settle();
  assert.deepStrictEqual(f.loads, ['/hash/0@0']);
  assert.strictEqual(f.s.knows(), false);

  // DTS beside Dolby Digital: LG gets the film with only that in it, Samsung is told to switch.
  f = open('dts ac3', {});
  await settle();
  assert.deepStrictEqual([f.asked[1], f.loads.length], ['/audio/open?track=3', 1]);
  assert(/audio-transcode/.test(f.loads[0]) && /DTS sound: playing Dolby Digital instead/.test(f.said[0]));
  f = open('dts ac3', { platform: 'tizen', lists: [{ id: 1, on: false }] });
  await settle();
  assert.deepStrictEqual(f.loads, ['/hash/0@0', 'native 1']);

  // DTS alone: converted, its worker started once the player reads, and told where the film is.
  f = open('dts', { start: 100 });
  await settle();
  assert.strictEqual(f.asked[1], '/audio/open?track=2&convert=1');
  f.control({ g: 1 });
  await new Promise(r => setTimeout(r, 700));
  assert(f.asked.some(u => /control\?time=100$/.test(u)));
  assert.deepStrictEqual([f.sent.length, f.sent[0].g, f.sent[0].follow, f.sent[0].bitrate], [1, 1, true, 448]);
  assert(/English {2}· {2}DTS 5\.1 → Dolby Digital/.test(f.s.audioTracks()[0].label));
  // It breaks an hour in, paused: the film goes on from there without it, still paused, and says so.
  f.tv.t = 3600; f.tv.still = true;
  f.ctx.worker.onmessage({ data: { error: 'cpu-budget' } });
  assert.deepStrictEqual([f.s.time(), f.s.duration(), f.s.paused()], [3600, 5400, true]);
  await settle();
  assert.deepStrictEqual([f.loads[1], f.s.paused(), f.s.time()], ['/hash/0@3600', true, 3600]);
  assert(/can’t play this film’s sound \(DTS\)/.test(f.said[1]));
  f.s.stop();

  // It can't be converted: the other language plays rather than none.
  f = open('dts hindi', { refuses: /convert/ });
  await settle();
  assert.deepStrictEqual(f.asked.filter(u => /open/.test(u)), ['/audio/open?track=2&convert=1', '/audio/open?track=7']);
  // The viewer picks one: from the same spot. One it can't play: said, nothing changes.
  f.tv.t = 50;
  f.s.setAudio(2);
  assert(/can’t play DTS sound/.test(f.said[f.said.length - 1]));
  assert.strictEqual(f.loads.length, 1);

  // A TV that refuses a film for a track beside the one that plays (webOS 6): once more without it, then no more.
  f = open('ac3 opus', {});
  await settle();
  f.tell('error', 'no');
  await settle();
  assert.deepStrictEqual([f.loads.length, f.asked[1]], [2, '/audio/open?track=3']);
  f.tell('error', 'no');
  await settle();
  assert.strictEqual(f.loads[2], '/hash/0@0'); // the film as it was
  f.tell('error', 'no');
  await settle(); // the link is looked at first
  assert.deepStrictEqual([f.loads.length, f.events[f.events.length - 1]], [3, 'error']);

  // Samsung: a jump waits for its sound, an older one is dropped.
  f = open('dts', { platform: 'tizen' });
  await settle();
  assert.strictEqual(f.asked[1], '/audio/open?track=2&convert=1&ahead=60');
  const went = [];
  f.tv.before(10, after => { went.push(10); after(); });
  f.tv.before(20, after => { went.push(20); after(); });
  await settle();
  assert.deepStrictEqual(went, [20]);
  assert(f.asked.some(u => /release\?g=9/.test(u)));
  f.s.stop();
  console.log('sound: ok');
  process.exit(0);
})().catch(e => { console.error(e); process.exit(1); });
