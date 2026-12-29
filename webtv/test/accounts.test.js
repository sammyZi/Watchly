// node test/accounts.test.js — what a profile's accounts hold and are told (sync.js, data.js), against a fake Nuvio.
'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');
const deep = (a, b, why) => assert.deepStrictEqual(JSON.parse(JSON.stringify(a)), b, why);

const mem = {}, nuvio = { library: [], progress: [], watched: [], calls: [] };
const answers = { sync_pull_watch_progress: () => nuvio.progress, sync_pull_watched_items: () => nuvio.watched, sync_pull_library: () => nuvio.library };
const ctx = vm.createContext({
  console, setTimeout, clearTimeout, Promise, JSON, Date, Math, URL,
  navigator: { language: 'en' },
  localStorage: { getItem: k => (k in mem ? mem[k] : null), setItem: (k, v) => { mem[k] = String(v); }, removeItem: k => { delete mem[k]; } },
  document: { documentElement: { style: { setProperty() {} } }, createElement: () => ({ style: {} }), getElementById: () => null, addEventListener() {} },
  TV: { platform: 'web', getJSON: () => Promise.reject(new Error('offline')) },
  fetch: (url, o) => new Promise(r => setTimeout(() => {
    const name = url.split('/').pop();
    nuvio.calls.push([name, JSON.parse(o.body || '{}')]);
    r({ ok: true, status: 200, headers: { get: () => null }, text: () => Promise.resolve(JSON.stringify((answers[name] || (() => null))())) });
  }, 2))
});
ctx.window = ctx;
const read = f => fs.readFileSync(path.join(__dirname, '..', 'app', f), 'utf8');
vm.runInContext(read('core.js') + '\n' + read('data.js') + '\n' + read('sync.js') + '\nthis.pstore = pstore;', ctx);
const run = js => vm.runInContext(js, ctx);
const wait = ms => new Promise(r => setTimeout(r, ms));
const told = name => nuvio.calls.filter(c => c[0] === name).map(c => c[1]);
const signedIn = id => run('pstore.who = { id: "' + id + '" }; pstore.set("nuvio", { access: "a", refresh: "r", expires: Date.now() + 9e6, profile: 1, addons: 1 })');

(async () => {
  // One profile's Nuvio isn't the next one's: gone at once, and an answer that comes after the switch is let go.
  const none = { list: [], paused: [], films: {}, episodes: {}, finishedAt: {} };
  nuvio.library = [{ content_id: 'tt1', content_type: 'movie', name: 'Film' }];
  nuvio.progress = [{ content_id: 'tt1', content_type: 'movie', position: 600000, duration: 6000000, last_watched: 5 }];
  nuvio.watched = [{ content_id: 'tt2', content_type: 'movie' }, { content_id: 'tt3', content_type: 'series', season: 1, episode: 2 }];
  signedIn('p1');
  await run('nuvioLoad()');
  deep([run('nuvioLib.list').length, run('nuvioLib.paused').length, run('nuvioLib.films'), run('nuvioLib.episodes')], [1, 1, { tt2: 1 }, { tt3: { '1:2': 1 } }]);
  run('pstore.who = { id: "p2" }');
  await run('nuvioLoad()');
  deep(run('nuvioLib'), none);
  signedIn('p1');
  const late = run('nuvioLoad()');
  run('pstore.who = { id: "p2" }; nuvioLoad()');
  await late;
  deep(run('nuvioLib'), none);

  // Switched while a sign-in is being answered, or while it waits to be told which Nuvio profile: not the new one's.
  answers['token?grant_type=password'] = () => ({ access_token: 'x', refresh_token: 'y' });
  run('pstore.who = { id: "p4" }');
  const signing = run('nuvioSignIn("a@b.c", "p")');
  run('pstore.who = { id: "p5" }');
  await signing;
  deep(run('[nuvioSession(), nuvioPending]'), [null, null]);
  answers.sync_pull_profiles = () => [{ profile_index: 1, name: 'A' }, { profile_index: 2, name: 'B' }];
  deep((await run('nuvioSignIn("a@b.c", "p")')).length, 2);
  run('pstore.who = { id: "p6" }');
  await run('nuvioLoad()');
  await run('nuvioChoose({ index: 2, name: "B" })');
  deep(run('nuvioSession()'), null);
  delete answers.sync_pull_profiles;

  // Unticked, what was played to the end here is back at its start, in every release it was played from; the account is
  // told, and isn't sent it again as watched on the next open.
  nuvio.library = []; nuvio.progress = []; nuvio.watched = [];
  signedIn('p3');
  run('var show = { id: "tt5", type: "series", name: "Show" }; var play = (n, t) => saveSpot({ meta: show, videoId: "tt5:1:" + n, season: 1, episode: n, stream: { infoHash: "a" }, hit: { id: "a", name: "A" } }, t, 1000)');
  run('play(1, 990); play(2, 980)');
  run('setMarked(show, ["tt5:1:2"], false)');
  deep([run('ratioOf("tt5:1:1")'), run('ratioOf("tt5:1:2")')], [1, 0]);
  deep([run('spotOf("tt5:1:2").releases.a.t'), run('spotOf("tt5:1:2").episode')], [0, 2]);
  await wait(30);
  deep(told('sync_delete_watched_items').map(b => b.p_keys), [[{ content_id: 'tt5', season: 1, episode: 2 }]]);
  nuvio.calls.length = 0;
  await run('nuvioLoad()');
  deep(told('sync_push_watched_items').filter(b => b.p_items.some(x => x.episode === 2)), []);

  // A film seen through comes off My List, here and in the account, once; part-way it stays, and so does a series.
  nuvio.library = [{ content_id: 'tt7', content_type: 'movie', name: 'Theirs' }];
  signedIn('p4');
  await run('nuvioLoad()');
  run('var film = id => ({ id, type: "movie", name: id }); var see = (m, vid, t) => { const c = { meta: m, videoId: vid }; saveSpot(c, t, 1000); saveSpot(c, t + 1, 1000); }');
  run('["tt6", "tt8"].forEach(id => toggleList(film(id))); toggleList(show)');
  await wait(30);
  nuvio.calls.length = 0;
  run('see(film("tt6"), "tt6", 950); see(film("tt7"), "tt7", 950); see(film("tt8"), "tt8", 500); see(show, "tt5:1:1", 950); see(film("tt9"), "tt9", 950)');
  deep(run('shownList()').map(x => x.id).sort(), ['tt5', 'tt8']);
  deep(['tt6', 'tt7', 'tt8'].map(id => run('inList("' + id + '")')), [false, false, true]);
  await wait(30);
  deep(told('sync_delete_library_items').map(b => b.p_keys[0].content_id), ['tt6', 'tt7']);
  deep(told('sync_push_library_items'), [], 'one not on it isn\'t put there');
  // One only ticked as watched is not shown there, but not taken out of it either, as on Android.
  run('setMarked(film("tt8"), ["tt8"], true)');
  deep([run('shownList()').map(x => x.id), run('inList("tt8")')], [['tt5'], true]);

  // The Library: what the accounts have and this TV never played, left part-way first; and Watched, newest first — films and
  // series, played here, on an account, a tracker's by its name, and one only ticked here last.
  nuvio.library = [{ content_id: 'tt21', content_type: 'movie', name: 'Saved', added_at: 9 }, { content_id: 'tt22', content_type: 'movie', name: 'Half', added_at: 1 }, { content_id: 'tt23', content_type: 'movie', name: 'Mine' }];
  nuvio.progress = [{ content_id: 'tt22', content_type: 'movie', position: 600, duration: 1000, last_watched: 50 }];
  nuvio.watched = [{ content_id: 'tt21', content_type: 'movie', watched_at: 40 }, { content_id: 'tt22', content_type: 'movie', watched_at: 30 }, { content_id: 'tt24', content_type: 'series', season: 1, episode: 2, watched_at: 60 }];
  signedIn('p7');
  await run('nuvioLoad()');
  run('see(film("tt23"), "tt23", 950); see(film("tt25"), "tt25", 500); setMarked(show, ["tt5:1:1"], true)');
  run('parseSimkl({ movies: [{ status: "completed", movie: { title: "Named", ids: { imdb: "tt26" } } }] }, TRACKERS[0].lib = { films: {}, episodes: {}, names: {} }); mergeTrackers()');
  deep(run('syncedNotHere()').map(x => x.id), ['tt22', 'tt21']);
  deep(run('nuvioLib.finishedAt'), { tt21: 40, tt24: 60 }, 'one left part-way since is not finished');
  const shelf = run('watchedShelf()');
  deep(shelf.slice(0, 3).map(x => x.id + ' ' + x.type + ' ' + x.name), ['tt23 movie tt23', 'tt24 series ', 'tt21 movie Saved']);
  deep(shelf.slice(3).map(x => x.id + ' ' + x.name).sort(), ['tt22 Half', 'tt26 Named', 'tt5 ']);
  console.log('accounts ok');
})().catch(e => { console.error(e); process.exit(1); });
