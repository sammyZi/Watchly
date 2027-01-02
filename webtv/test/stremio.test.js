// node test/stremio.test.js — what the TV writes to a Stremio account keeps what is there: the title's progress and fields.
// The account is a fake one, in memory.
'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');
const deep = (a, b, why) => assert.deepStrictEqual(JSON.parse(JSON.stringify(a)), b, why);

const mem = {}, server = { items: {}, calls: [], down: false };
const answer = {
  datastoreGet: b => b.all ? Object.values(server.items) : b.ids.map(id => server.items[id]).filter(Boolean),
  addonCollectionGet: () => ({ addons: server.addons }),
  addonCollectionSet: b => { server.addons = b.addons; return { success: true }; },
  datastorePut: b => { b.changes.forEach(x => { server.items[x._id] = x; }); return { success: true }; }
};
const ctx = vm.createContext({
  console, setTimeout, clearTimeout, Promise, JSON, Date, Math, URL, atob, btoa,
  navigator: { language: 'en' },
  localStorage: { getItem: k => (k in mem ? mem[k] : null), setItem: (k, v) => { mem[k] = String(v); }, removeItem: k => { delete mem[k]; } },
  document: { documentElement: { style: { setProperty() {} } }, createElement: () => ({ style: {} }), getElementById: () => null, addEventListener() {} },
  TV: { platform: 'web', getJSON: () => Promise.reject(new Error('offline')), postJSON: (url, body) => new Promise((ok, no) => setTimeout(() => {
    const method = url.split('/').pop();
    server.calls.push([method, body.authKey]);
    if (server.down) return no(new Error('Timed out'));
    if (server.says) return ok({ error: server.says });
    try { ok({ result: JSON.parse(JSON.stringify(answer[method](body))) }); } catch (e) { no(e); }
  }, 2)) }
});
ctx.window = ctx;
const read = f => fs.readFileSync(path.join(__dirname, '..', 'app', f), 'utf8');
vm.runInContext(read('core.js') + '\n' + read('data.js') + '\n' + read('sync.js') + '\nthis.pstore = pstore; this.store = store;', ctx);
const run = js => vm.runInContext(js, ctx);
const written = () => run('stremioBox.flush(pstore.who)').catch(() => {});

(async () => {
  run('pstore.who = { id: "p1", name: "Sam" }; pstore.set("stremio", { authKey: "k1" });');
  const show = 'var show = { id: "tt5", type: "series", name: "Show" }';
  run(show);

  // My List over an item that is there: only whether it is in the library changes.
  const had = { _id: 'tt5', name: 'Show', type: 'series', poster: 'p', posterShape: 'poster', removed: false, temp: true, _ctime: '2020-01-01T00:00:00.000Z', _mtime: '2020-01-01T00:00:00.000Z', extra: 1,
    state: { timeWatched: 7, timeOffset: 600000, overallTimeWatched: 9, timesWatched: 2, flaggedWatched: 1, duration: 1800000, lastWatched: '2020-01-01T00:00:00.000Z', video_id: 'tt5:1:4', watched: 'bits', noNotif: true } };
  server.items.tt5 = JSON.parse(JSON.stringify(had));
  run('toggleList(show)');
  await written();
  deep(Object.assign({}, server.items.tt5, { _mtime: had._mtime }), Object.assign({}, had, { temp: false }));

  // Left part-way, then finished, at once: both reach it, one after the other.
  run('syncAll("spot", { meta: show, videoId: "tt5:1:5" }, 300, 1000); setMarked(show, ["tt5:1:5", "tt5:1:6"], true)');
  await written();
  const st = server.items.tt5.state;
  deep([st.timesWatched, st.flaggedWatched, st.timeOffset, st.duration, st.video_id, st.watched], [3, 1, 0, 1000000, 'tt5:1:6', 'bits']);

  // Taken out of the library there, then watched here: still out of it, as on Android.
  server.items.tt5.removed = true;
  run('syncAll("spot", { meta: show, videoId: "tt5:1:7" }, 300, 1000)');
  await written();
  deep([server.items.tt5.removed, server.items.tt5.state.timeOffset], [true, 300000]);

  // The read fails: nothing is written, and the change waits, on the TV, for the next load, which it goes ahead of.
  server.down = true; server.calls.length = 0;
  run('toggleList(show)'); // off the list
  await written();
  deep(server.calls.filter(c => c[0] !== 'datastoreGet'), []);
  assert.strictEqual(JSON.parse(mem['watchly.p.p1.stremio-queue']).length, 1);
  server.down = false; server.items.tt5.removed = false; server.calls.length = 0;
  await run('stremioLoad()');
  deep(server.calls.map(c => c[0]), ['datastoreGet', 'datastorePut', 'datastoreGet']);
  deep([server.items.tt5.removed, run('stremioLib.list.length'), run('stremioBox.rows(pstore.who)')], [true, 0, []]);

  // One it refuses, or five times an error of its own, doesn't hold back the ones after it.
  const get = answer.datastoreGet;
  for (const [status, tries] of [[400, 1], [503, 5]]) {
    answer.datastoreGet = b => { if (b.ids[0] === 'tt5') throw Object.assign(new Error('no'), { status }); return get(b); };
    run('stremioUpdate(show, { keep: true }); stremioUpdate({ id: "tt9", type: "movie", name: "After" }, { keep: true })');
    for (let i = 1; i < tries; i++) await written();
    await written();
    deep([run('stremioBox.rows(pstore.who)'), !!server.items.tt9], [[], true], status);
    delete server.items.tt9;
  }
  answer.datastoreGet = get;

  // One that waited (Stremio.kt's changed): the list whatever, its state only if not watched since, and unticking only what was last played.
  const at = Date.parse('2026-11-05T12:00:00Z'), hour = 36e5;
  const waited = (row, watched, wait) => run('stremioChanged')({ _id: 'tt1', removed: false, state: { lastWatched: watched, video_id: 'tt1:1:2', timesWatched: 1, timeOffset: 9 } }, Object.assign({ m: { id: 'tt1' }, at }, row), at + wait);
  const spot = { state: { timeOffset: 5 }, played: true };
  assert.strictEqual(waited({ keep: false }, '2026-11-05T12:30:00.000Z', hour).removed, true);
  deep([waited(spot, '2026-11-05T11:00:00.000Z', hour), waited(spot, '2026-11-05T12:30:00.000Z', hour)].map(x => [x.state.timeOffset, x.state.timesWatched]), [[5, 2], [9, 1]]);
  deep([['tt1:1:1'], ['tt1:1:2']].map(only => waited({ state: { timeOffset: 5 }, only }, '2026-11-05T11:00:00.000Z', 0).state.timeOffset), [9, 5]);

  // A film Stremio hasn't got: whole, and only in Continue Watching. The profile changed meanwhile: still the first one's account.
  server.calls.length = 0;
  run('syncAll("spot", { meta: { id: "tt6", type: "movie", name: "Film" }, videoId: "tt6" }, 300, 1000); pstore.who = { id: "p2", name: "Ann" }');
  await written();
  const film = server.items.tt6;
  deep([film.removed, film.temp, film.state.timeOffset, film.state.timesWatched, film.state.video_id, film.state.noNotif], [false, true, 300000, 0, null, false]);
  deep(server.calls.map(c => c[1]), ['k1', 'k1']);

  // A series with no episode known can't be placed.
  run('pstore.who = { id: "p1", name: "Sam" }');
  server.calls.length = 0;
  run('syncAll("spot", { meta: show, videoId: "tt5" }, 300, 1000); syncAll("watched", [partsOf("tt5", "series")], show)');
  await written();
  deep(server.calls, []);

  // The library, asked for by one profile and answered in the next, isn't the next one's.
  await run('stremioLoad()');
  assert.ok(run('stremioLib.list.length + stremioLib.paused.length') > 0);
  const late = run('stremioLoad()');
  run('pstore.who = { id: "p2", name: "Ann" }; stremioLoad()');
  await late;
  deep(run('stremioLib'), { list: [], paused: [], films: {}, episodes: {}, finishedAt: {} });
  run('pstore.who = { id: "p1", name: "Sam" }');

  // The episode last finished there has its tick here; one left part-way hasn't. Unticked here, it goes.
  const show9 = (id, state) => { server.items[id] = { _id: id, name: id, type: 'series', removed: false, temp: false, _mtime: '2026-01-01T00:00:00.000Z', state }; };
  show9('tt8', { timesWatched: 1, timeOffset: 0, duration: 100, lastWatched: '2026-02-01T00:00:00.000Z', video_id: 'tt8:2:3' });
  show9('tt9', { timesWatched: 1, timeOffset: 50, duration: 100, lastWatched: '2026-03-01T00:00:00.000Z', video_id: 'tt9:1:1' });
  await run('stremioLoad()');
  deep(['tt8:2:3', 'tt8:2:2', 'tt9:1:1'].map(id => run('syncedEp("' + id + '")')), [true, false, false]);
  deep(run('stremioLib.finishedAt.tt8'), Date.parse('2026-02-01T00:00:00.000Z'));
  deep(run('stremioLib.list.map(m => m.id).filter(id => id > "tt7")'), ['tt9', 'tt8'], 'the last played first');
  run('setMarked({ id: "tt8", type: "series", name: "tt8" }, ["tt8:2:3"], false)');
  deep([run('syncedEp("tt8:2:3")'), run('"tt8" in stremioLib.finishedAt')], [false, false]);
  await written();

  // Which episodes were watched (StremioTest.kt's episodesWatchedOnStremio): as Stremio's own apps write it, and back.
  const videos = (id, eps) => run('stremioVideos')(eps.map(e => ({ id: id + ':' + e, season: Number(e.split(':')[0]), episode: Number(e.split(':')[1]) })));
  const nine = videos('tt2934286', [1, 2, 3, 4, 5, 6, 7, 8, 9].map(n => '1:' + n)), five = 'tt2934286:1:5:5:eJyTZwAAAEAAIA==';
  const eps = run('watchedEps'), put = run('withWatched');
  deep(eps(five, nine), ['1:1', '1:2', '1:3', '1:4', '1:5']);
  assert.strictEqual(eps('tt7767422:3:8:24:eJz7//8/AAX9Av4=', videos('tt7767422', Array.from({ length: 24 }, (_, i) => 3 - (i >> 3) + ':' + (i % 8 + 1)))).length, 24);
  deep([put(five, nine, ['1:7'], true).slice(0, 16), eps(put(five, nine, ['1:7'], true), nine).length, eps(put(five, nine, ['1:2'], false), nine)], ['tt2934286:1:7:7:', 6, ['1:1', '1:3', '1:4', '1:5']]);
  deep(eps(put(null, videos('tt1', ['0:1', '1:1', '1:2', '1:3']), ['1:1', '1:2'], true), videos('tt1', ['1:1', '1:2', '1:3', '0:1', '0:2', '0:3'])), ['1:1', '1:2'], 'specials first, and two added since');
  assert.ok(put(null, videos('tt2', ['2004:1', '2005:1', '0:1']), ['2:1'], true).startsWith('tt2:2005:1:3:'), 'seasons by year keep their ids');
  deep([eps('tt9:1:1:1:eJyTZwAAAEAAIA==', nine), put('tt2934286:1:5:5:nonsense', nine, ['1:1'], true)], [null, null]);
  // Node's own zlib makes what every kind of block unzlib meets, and reads what the TV writes.
  const zlib = require('zlib'), bytes = Array.from({ length: 900 }, (_, i) => i % 7 ? (i * i >> 3) & 255 : 0);
  [[{}, bytes], [{ strategy: zlib.constants.Z_FIXED }, bytes], [{ level: 0 }, bytes], [{}, Array(700).fill(255)], [{}, [31, 0]]].forEach(x => deep(run('unzlib')(Array.from(zlib.deflateSync(Buffer.from(x[1]), x[0]))), x[1]));
  deep(Array.from(zlib.inflateSync(Buffer.from(run('zlib')(bytes)))), bytes);

  // Gone on with on another device: what was watched there has its ticks here, and what was watched here before goes up, once.
  const penguin = ['0:1', '1:1', '1:2', '1:3', '1:4'].map(e => ({ id: 'tt20:' + e, season: Number(e[0]), episode: Number(e[2]) }));
  ctx.TV.getJSON = url => /tt20\.json$/.test(url) ? Promise.resolve({ meta: { videos: penguin } }) : Promise.reject(new Error('offline'));
  const list = videos('tt20', ['0:1', '1:1', '1:2', '1:3', '1:4']), there = () => eps(server.items.tt20.state.watched, list);
  show9('tt20', { timesWatched: 1, timeOffset: 50, duration: 100, lastWatched: '2026-03-01T00:00:00.000Z', video_id: 'tt20:1:3', watched: put(null, list, ['1:1'], true) });
  run('pstore.set("history", { "tt20:1:2": { id: "tt20", videoId: "tt20:1:2", type: "series", name: "P", season: 1, episode: 2, t: 95, d: 100, at: 1 } })');
  const load = async () => { await run('stremioLoad()'); await run('stremioMore'); await written(); };
  await load();
  deep([run('syncedEp("tt20:1:1")'), run('syncedEp("tt20:1:3")'), there()], [true, false, ['1:1', '1:2']]);
  deep([server.items.tt20.state.timeOffset, server.items.tt20.state.video_id, server.items.tt20.state.timesWatched], [50, 'tt20:1:3', 1], 'its spot stays');
  server.items.tt20.state.watched = put(server.items.tt20.state.watched, list, ['1:2'], false); // unticked on another device
  await load();
  deep(there(), ['1:1']);
  // Ticked and unticked here.
  run('setMarked({ id: "tt20", type: "series", name: "P" }, ["tt20:1:3", "tt20:1:4"], true); setMarked({ id: "tt20", type: "series", name: "P" }, ["tt20:1:1"], false)');
  await written();
  deep(there(), ['1:3', '1:4']);

  // Send my addons: the account's own stay, in their place and as they were; only what it hasn't got is added.
  const own = [{ transportUrl: 'https://a.example/manifest.json', manifest: { id: 'a' }, flags: { protected: true } }, { transportUrl: 'https://b.example/manifest.json', manifest: { id: 'b' }, flags: { official: true } }];
  server.addons = own.slice();
  run('addons = ["b", "c"].map(x => ({ url: "https://" + x + ".example", manifest: { id: x } }))');
  assert.strictEqual(await run('stremioPushAddons()'), 2);
  deep(server.addons.slice(0, 2), own);
  deep(server.addons.slice(2).map(x => x.transportUrl), ['https://c.example/manifest.json']);
  // One added here goes there by itself, a moment later.
  ctx.TV.getJSON = () => Promise.resolve({ id: 'd', name: 'D', resources: ['stream'], types: ['movie'] });
  await run('addAddon("https://d.example")');
  await new Promise(r => setTimeout(r, 1800));
  deep(server.addons.slice(3).map(x => x.transportUrl), ['https://d.example/manifest.json']);
  // One with a page of its own to be set up on: bare it is no use, and the link that comes back takes the old one's place.
  const kept = run('addons.slice()'), hints = { configurable: true, configurationRequired: true };
  ctx.TV.getJSON = () => Promise.resolve({ id: 'e', name: 'E', resources: ['stream'], types: ['movie'], behaviorHints: hints });
  const bare = await run('addAddon("https://e.example")').then(() => null, e => e);
  deep([bare.setup, run('addons.length')], ['https://e.example/configure', kept.length]);
  await run('addAddon("https://e.example/one")');
  assert.strictEqual(run('addons[addons.length - 1].setup'), 'https://e.example/one/configure');
  run('settingUp = "https://e.example/one"');
  await run('addAddon("https://e.example/two")');
  deep(run('addons.slice(' + kept.length + ').map(a => a.url)'), ['https://e.example/two']);
  await run('addAddon("https://e.example/three")');
  assert.strictEqual(run('addons.length'), kept.length + 2, 'not set up again: one beside it');
  // Hide watched titles: what was seen here or ticked, and only with it on.
  run('pstore.set("marks", { tt71: 1, "tt72:1:1": 1 })');
  const seenOff = 'unwatched([{ id: "tt71" }, { id: "tt72" }, { id: "tt73" }]).map(m => m.id)';
  assert.strictEqual(run(seenOff).length, 3);
  run('setSettings({ hideWatched: true })');
  deep(run(seenOff), ['tt73']);
  run('setSettings({ hideWatched: false }); pstore.set("marks", {}); addons.length = ' + kept.length + '; saveAddons();');
  await new Promise(r => setTimeout(r, 1800));
  ctx.TV.getJSON = () => Promise.reject(new Error('offline'));
  server.addons = null;
  await assert.rejects(() => run('stremioPushAddons()'));
  deep(server.addons, null, 'nothing set over an answer without them');

  // From before signing in: each title's latest play and My List go up, in one write and once. Not over what was watched
  // there since, nor a finish it has, and one taken off the list there afterwards stays off.
  const iso = t => new Date(t).toISOString(), t0 = Date.now() - 36e5;
  server.items = {}; server.calls.length = 0;
  show9('tt42', { timesWatched: 1, timeOffset: 0, duration: 100000, lastWatched: iso(t0 + 6e5), video_id: null });
  Object.assign(server.items.tt42, { type: 'movie', removed: true });
  run('saveProfiles([{ id: "p3", name: "Kim" }, { id: "p4", name: "Lee" }]); pstore.who = profiles()[0]');
  ctx.t0 = t0;
  run(`var spot = (id, t, ep) => ({ id, type: ep ? "series" : "movie", name: id, videoId: ep ? id + ":1:" + ep : id, season: ep ? 1 : null, episode: ep || null, t, d: 1000, at: t0 });
    pstore.set("history", { "tt40": spot("tt40", 300), "tt41:1:2": spot("tt41", 950, 2), "tt42": spot("tt42", 400), "tt43": spot("tt43", 5) });
    pstore.set("list", [{ id: "tt44", type: "movie", name: "Listed" }]); pstore.set("stremio", { authKey: "k3" })`);
  await run('stremioLoad()');
  deep(server.calls.filter(c => c[0] === 'datastorePut').length, 1);
  deep(Object.keys(server.items).sort(), ['tt40', 'tt41', 'tt42', 'tt44']);
  const of = id => { const x = server.items[id]; return [x.removed, x.temp, x.state.timeOffset, x.state.timesWatched, x.state.video_id]; };
  deep([of('tt40'), of('tt41'), of('tt44').slice(0, 2), server.items.tt42.state.timeOffset], [[false, true, 300000, 0, null], [false, true, 0, 1, 'tt41:1:2'], [false, false], 0]);
  deep([server.items.tt40.state.lastWatched, run('stremioLib.list.map(m => m.id)')], [iso(t0), ['tt44']]);
  // Finished there since: out of Continue Watching here, though its spot is kept.
  deep([run('continueWatching().map(e => e.id)'), !!run('history().tt42')], [['tt40'], true]);
  server.items.tt44.removed = true; server.calls.length = 0;
  await run('stremioLoad()');
  deep([server.calls.map(c => c[0]), server.items.tt44.removed], [['datastoreGet'], true]);

  // Gone on with on another device: this TV goes on from there. A moment's difference is its own stop.
  Object.assign(server.items.tt40.state, { timeOffset: 700000, lastWatched: iso(t0 + 6e5) });
  await run('stremioLoad()');
  deep([run('spotOf("tt40").t'), run('spotOf("tt40").at')], [700, t0 + 6e5]);
  Object.assign(server.items.tt40.state, { timeOffset: 650000, lastWatched: iso(t0 + 6e5 + 5000) });
  await run('stremioLoad()');
  assert.strictEqual(run('spotOf("tt40").t'), 700);

  // An error that may pass keeps the change and the sign-in; a session that ended signs out every profile on it, and only those.
  run('store.set("p.p4.stremio", { authKey: "k3" }); store.set("p.p1.stremio", { authKey: "k1" })');
  server.says = { code: 5, message: 'busy' };
  run('toggleList({ id: "tt45", type: "movie", name: "New" })');
  await written();
  deep([run('stremioBox.rows(pstore.who).length'), !!run('stremioAccount()')], [1, true]);
  server.says = { code: 1, message: 'Session does not exist' };
  await run('stremioLoad()');
  await new Promise(r => setTimeout(r, 20));
  deep([run('stremioAccount()'), run('store.get("p.p4.stremio", null)'), run('stremioBox.rows(pstore.who)'), run('stremioLib.list.length'), run('store.get("p.p1.stremio", null)')], [null, null, [], 0, { authKey: 'k1' }]);
  server.says = null;
  console.log('stremio ok');
})().catch(e => { console.error(e); process.exit(1); });
