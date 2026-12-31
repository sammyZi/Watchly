// node test/accounts.test.js — what a profile's accounts hold and are told (sync.js, data.js), against a fake Nuvio.
'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');
const deep = (a, b, why) => assert.deepStrictEqual(JSON.parse(JSON.stringify(a)), b, why);

const mem = {}, nuvio = { library: [], progress: [], watched: [], calls: [] };
let tokens = null; // what a renewal, and Simkl, answer: [status, body]
const answers = { sync_pull_watch_progress: () => nuvio.progress, sync_pull_watched_items: () => nuvio.watched, sync_pull_library: () => nuvio.library };
const ctx = vm.createContext({
  console, setTimeout, clearTimeout, Promise, JSON, Date, Math, URL,
  navigator: { language: 'en' },
  localStorage: { getItem: k => (k in mem ? mem[k] : null), setItem: (k, v) => { mem[k] = String(v); }, removeItem: k => { delete mem[k]; } },
  document: { documentElement: { style: { setProperty() {} } }, createElement: () => ({ style: {} }), getElementById: () => null, addEventListener() {} },
  TV: { platform: 'web', getJSON: () => Promise.reject(new Error('offline')) },
  fetch: (url, o) => new Promise((r, no) => setTimeout(() => {
    const name = url.split('/').pop().replace(/&app-name.*/, '');
    if (nuvio.down) return no(new TypeError('Failed to fetch'));
    if (/^token|^activities/.test(name) && tokens) { const a = tokens(name, o); if (a) return r({ ok: a[0] < 300, status: a[0], headers: { get: () => null }, text: () => Promise.resolve(JSON.stringify(a[1])) }); }
    nuvio.calls.push([name, JSON.parse(o.body || '{}')]);
    r({ ok: true, status: 200, headers: { get: () => null }, text: () => Promise.resolve(JSON.stringify((answers[name] || (() => null))())) });
  }, 2))
});
ctx.window = ctx;
const read = f => fs.readFileSync(path.join(__dirname, '..', 'app', f), 'utf8');
vm.runInContext(read('core.js') + '\n' + read('data.js') + '\n' + read('sync.js') + '\nthis.pstore = pstore;', ctx);
const run = js => vm.runInContext(js, ctx);
const wait = async ms => { await new Promise(r => setTimeout(r, ms)); await run('nuvioBox.flush(pstore.who)').catch(() => {}); };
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
  run('pstore.set("simkl", { access: "x", expires: Date.now() + 9e9 }); parseSimkl({ shows: [{ show: { title: "Far", ids: { imdb: "tt27" } }, seasons: [{ number: 2, episodes: [{ number: 10 }, { number: 9 }] }] }] }, TRACKERS[0].lib); ["tt21", "tt23"].forEach(id => { TRACKERS[0].lib.names[id] = "Too"; TRACKERS[0].lib.films[id] = 1; })');
  const lib = from => run('accountTitles')(from).map(x => x.m.id + ' ' + x.who + ' ' + run('standing')(x));
  deep(lib(null), ['tt22 Nuvio 60% in', 'tt21 Nuvio Watched', 'tt26 Simkl Watched', 'tt27 Simkl Last watched S02E10'], 'each title once, none played here');
  deep(lib('Simkl').sort(), ['tt21 Simkl Watched', 'tt23 Simkl Watched', 'tt26 Simkl Watched', 'tt27 Simkl Last watched S02E10'], 'all of its own, played here too');
  deep([run('shownList(HERE)').length, run('shownList("Simkl")').length, run('watchedShelf(HERE)').map(x => x.id), run('watchedShelf("Simkl")').map(x => x.id).sort()], [0, 0, ['tt23', 'tt5'], ['tt21', 'tt23', 'tt26', 'tt27']]);
  assert.strictEqual(run('standing')({ m: { progress: 0, ep: { season: 1, episode: 3 } }, left: true }), 'Up next  ·  S1:E3');
  run('pstore.set("simkl", null); ["tt21", "tt23"].forEach(id => { delete TRACKERS[0].lib.names[id]; delete TRACKERS[0].lib.films[id]; }); TRACKERS[0].lib.episodes = {}');
  deep(run('nuvioLib.finishedAt'), { tt21: 40, tt24: 60 }, 'one left part-way since is not finished');
  const shelf = run('watchedShelf()');
  deep(shelf.slice(0, 3).map(x => x.id + ' ' + x.type + ' ' + x.name), ['tt23 movie tt23', 'tt24 series ', 'tt21 movie Saved']);
  deep(shelf.slice(3).map(x => x.id + ' ' + x.name).sort(), ['tt22 Half', 'tt26 Named', 'tt5 ']);

  // My List changed with no network: it waits on the TV, goes ahead of the next load, for the account's profile it was
  // made in, and signing out forgets it.
  signedIn('p9');
  nuvio.down = true;
  run('toggleList(film("tt10")); setMarked(film("tt11"), ["tt11"], true)');
  await wait(30);
  deep(run('nuvioBox.rows(pstore.who)').map(r => r.name), ['sync_push_library_items', 'sync_push_watched_items', 'sync_delete_watch_progress']);
  nuvio.down = false; nuvio.calls.length = 0;
  run('pstore.set("nuvio", Object.assign(nuvioSession(), { profile: 2 }))');
  await run('nuvioLoad()');
  deep(nuvio.calls.slice(0, 4).map(c => [c[0], c[1].p_profile_id]), [['sync_push_library_items', 1], ['sync_push_watched_items', 1], ['sync_delete_watch_progress', 1], ['sync_pull_watch_progress', 2]]);
  deep(run('nuvioBox.rows(pstore.who)'), []);
  nuvio.down = true;
  run('toggleList(film("tt10"))');
  await wait(30);
  run('nuvioSave(null)');
  deep(run('nuvioBox.rows(pstore.who)'), []);
  nuvio.down = false;

  // Left here, then finished on another device: out of Continue Watching, and the old spot isn't sent back up, which put it
  // in there again. Another episode finished there takes neither from this one; gone on with there, it is that spot here.
  signedIn('p11');
  ctx.t1 = Date.now() - 36e5;
  run(`var spot = (id, t, ep) => ({ id, type: ep ? "series" : "movie", name: id, videoId: ep ? id + ":1:" + ep : id, season: ep ? 1 : null, episode: ep || null, t, d: 1000, at: t1 });
    pstore.set("history", { tt31: spot("tt31", 300), "tt32:1:1": spot("tt32", 300, 1), "tt33:1:2": spot("tt33", 300, 2), tt34: spot("tt34", 300), "tt35:1:1": spot("tt35", 300, 1) })`);
  nuvio.watched = [{ content_id: 'tt31', content_type: 'movie', watched_at: ctx.t1 + 6e5 }, { content_id: 'tt32', content_type: 'series', season: 1, episode: 1, watched_at: ctx.t1 + 6e5 },
    { content_id: 'tt33', content_type: 'series', season: 1, episode: 1, watched_at: ctx.t1 - 6e5 }, { content_id: 'tt35', content_type: 'series', season: 1, episode: 1, watched_at: ctx.t1 - 6e5 }];
  nuvio.progress = [{ content_id: 'tt34', content_type: 'movie', position: 700000, duration: 1000000, last_watched: ctx.t1 + 6e5 },
    { content_id: 'tt35', content_type: 'series', season: 1, episode: 2, position: 200000, duration: 1000000, last_watched: ctx.t1 + 6e5 }];
  nuvio.calls.length = 0;
  await run('nuvioLoad()');
  await wait(30);
  deep(run('continueWatching()').map(e => e.id + ' ' + e.t).sort(), ['tt33 300', 'tt34 700']);
  deep([].concat(...told('sync_push_watch_progress').map(b => b.p_entries || b.p_items || [])).map(x => x.content_id).sort(), ['tt33', 'tt35']);

  // A renewal is shared: a spent refresh token is refused, and a refusal signs out.
  let fresh = 'r', renewals = 0;
  tokens = (name, o) => {
    if (!/^token/.test(name)) return [o.headers.Authorization === 'Bearer a1' ? 200 : 401, {}];
    const sent = /refresh_token=([^&]*)$/.exec(o.body) || [0, JSON.parse(/^{/.test(o.body) ? o.body : '{}').refresh_token];
    if (sent[1] !== fresh) return [400, { error: 'spent' }];
    renewals++; fresh = 'r' + renewals;
    return [200, { access_token: 'a' + renewals, refresh_token: fresh, expires_in: 9e6 }];
  };
  signedIn('p8');
  run('pstore.set("nuvio", Object.assign(nuvioSession(), { expires: 0 }))');
  await run('Promise.all([nuvioRpc("x", {}), nuvioRpc("y", {}), nuvioRpc("z", {})])');
  deep([renewals, run('nuvioSession().refresh')], [1, 'r1']);
  await run('nuvioRefreshed({ access: "a" })'); // refused with a token renewed since
  deep([renewals, run('nuvioSession().access')], [1, 'a1']);
  fresh = 'r'; renewals = 0;
  run('var simkl = TRACKERS[0]; pstore.set("simkl", { access: "a", refresh: "r", expires: Date.now() + 9e9 }); simkl.pull(); simkl.pull()');
  await wait(80);
  deep([renewals, run('simkl.connected()'), run('pstore.get("simkl").access')], [1, true, 'a1']);

  // AniList's own notifications: each kind in its words, tied to a title here where the mapping knows it, and read by being fetched.
  tokens = null;
  const media = { id: 7, title: { english: null, romaji: 'Show' }, coverImage: { medium: 'p.jpg' } };
  answers['graphql.anilist.co'] = () => ({ data: { Page: { notifications: [
    { id: 1, episode: 3, contexts: ['Episode ', ' of ', ' aired.'], createdAt: 5, media },
    { id: 2, context: ' started following you.', createdAt: 4, user: { name: 'Ann' } },
    { id: 3, context: ' was added.', createdAt: 3, media: { id: 8, title: { english: 'Other' } } },
    { id: 4, context: ' was deleted.', createdAt: 2, deletedMediaTitle: 'Gone' }, {}
  ] } } });
  run('pstore.set("anilist", { access: "t", expires: Date.now() + 9e9, user: 1 }); aniUseLines(["tt77 7 1 TV"]); AniList.unread = 2; var said = 0; AniList.onChange = () => { said++; }');
  deep((await run('aniNotices(true)')).map(n => [n.text, n.at, n.poster, n.title]), [
    ['Episode 3 of Show aired.', 5000, 'p.jpg', { id: 'tt77', type: 'series', name: 'Show' }],
    ['Ann started following you.', 4000, '', null], ['Other was added.', 3000, '', null], ['Gone was deleted.', 2000, '', null]]);
  deep([run('unread()'), run('said')], [0, 1]);

  // Every site's score, in the sites' order and own scales; and AniList's line on a title.
  deep(run('parseSiteRatings')({ ratings: [{ source: 'letterboxd', value: 4.2 }, { source: 'tomatoes', value: 93 }, { source: 'metacritic', value: null }, { source: 'elsewhere', value: 5 }] }).map(x => [x.site, x.score]), [['Rotten Tomatoes', '93%'], ['Letterboxd', '4.2']]);
  const anime = { averageScore: 84, studios: { nodes: [{ name: 'Studio' }] }, episodes: 12, nextAiringEpisode: { episode: 5, airingAt: 3 * 86400 + 60 }, mediaListEntry: { status: 'CURRENT', progress: 4 } };
  assert.strictEqual(run('aniLine')(anime, true, 0), '84%  ·  Studio  ·  Episode 5 in 3d  ·  On your list  ·  4 of 12 watched');
  assert.strictEqual(run('aniLine')({ status: 'FINISHED', episodes: 12, mediaListEntry: { status: 'COMPLETED' } }, false, 0), '12 episodes');
  console.log('accounts ok');
  process.exit(0); // the half minutes its requests were given are still running
})().catch(e => { console.error(e); process.exit(1); });
