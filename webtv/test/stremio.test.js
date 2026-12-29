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
  console, setTimeout, clearTimeout, Promise, JSON, Date, Math, URL,
  navigator: { language: 'en' },
  localStorage: { getItem: k => (k in mem ? mem[k] : null), setItem: (k, v) => { mem[k] = String(v); }, removeItem: k => { delete mem[k]; } },
  document: { documentElement: { style: { setProperty() {} } }, createElement: () => ({ style: {} }), getElementById: () => null, addEventListener() {} },
  TV: { platform: 'web', getJSON: () => Promise.reject(new Error('offline')), postJSON: (url, body) => new Promise((ok, no) => setTimeout(() => {
    const method = url.split('/').pop();
    server.calls.push([method, body.authKey]);
    if (server.down) return no(new Error('Timed out'));
    ok({ result: JSON.parse(JSON.stringify(answer[method](body))) });
  }, 2)) }
});
ctx.window = ctx;
const read = f => fs.readFileSync(path.join(__dirname, '..', 'app', f), 'utf8');
vm.runInContext(read('core.js') + '\n' + read('data.js') + '\n' + read('sync.js') + '\nthis.pstore = pstore; this.store = store;', ctx);
const run = js => vm.runInContext(js, ctx);
const written = () => run('stremioWrites');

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

  // The read fails: nothing is written.
  server.down = true; server.calls.length = 0;
  run('toggleList(show)');
  await written();
  deep(server.calls.map(c => c[0]), ['datastoreGet']);
  server.down = false;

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

  // Send my addons: the account's own stay, in their place and as they were; only what it hasn't got is added.
  const own = [{ transportUrl: 'https://a.example/manifest.json', manifest: { id: 'a' }, flags: { protected: true } }, { transportUrl: 'https://b.example/manifest.json', manifest: { id: 'b' }, flags: { official: true } }];
  server.addons = own.slice();
  run('addons = ["b", "c"].map(x => ({ url: "https://" + x + ".example", manifest: { id: x } }))');
  assert.strictEqual(await run('stremioPushAddons()'), 2);
  deep(server.addons.slice(0, 2), own);
  deep(server.addons.slice(2).map(x => x.transportUrl), ['https://c.example/manifest.json']);
  server.addons = null;
  await assert.rejects(() => run('stremioPushAddons()'));
  deep(server.addons, null, 'nothing set over an answer without them');
  console.log('stremio ok');
})().catch(e => { console.error(e); process.exit(1); });
