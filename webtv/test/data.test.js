// node test/data.test.js — the pure pieces of data.js against their Android originals: search ranking,
// Sync to this line, subtitle ranking, "Choppy here", Upcoming, TorBox's file choice, the phone backup.
'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');
// Arrays and objects made in the vm are another realm's: compared as JSON.
const deep = (a, b) => assert.deepStrictEqual(JSON.parse(JSON.stringify(a)), b);

const mem = {};
const ctx = vm.createContext({
  console, setTimeout, clearTimeout, Promise, JSON, Date, Math, URL, TextDecoder,
  navigator: { language: 'en-GB' },
  localStorage: { getItem: k => (k in mem ? mem[k] : null), setItem: (k, v) => { mem[k] = String(v); }, removeItem: k => { delete mem[k]; } },
  document: { documentElement: { style: { setProperty() {} } }, createElement: () => ({ style: {} }), getElementById: () => null, addEventListener() {} },
  // An AV1 decoder up to 1080p only, as many 2019 sets.
  MediaSource: { isTypeSupported: t => !/av01\.0\.13M/.test(t) },
  SCALES: [['fit', 'Best fit'], ['zoom', 'Zoom to fill']],
  TV: { platform: 'web', getJSON: () => Promise.reject(new Error('offline')) },
  stremioLib: { list: [], paused: [], films: {} }, nuvioLib: { list: [], paused: [], films: {} }
});
ctx.window = ctx;
const read = f => fs.readFileSync(path.join(__dirname, '..', 'app', f), 'utf8');
vm.runInContext(read('core.js') + '\n' + read('pick.js') + '\n' + read('data.js') + '\nthis.pstore = pstore; this.store = store;', ctx);
const run = js => vm.runInContext(js, ctx);
run('pstore.who = { id: "p1", name: "Sam" }; function syncedList() { return []; } function syncAll() {} function syncedEp() { return false; }');
run(/function partsOf[^]*?\n}/.exec(read('sync.js'))[0]);

// Search (Meta.kt): place + match + popularity, films and series alternating.
const m = (id, name) => ({ id, name });
const ranked = run('rankSearch')('the office', [m('tt1', 'Office Space'), m('tt2', 'The Office')], [m('tt3', 'The Office'), m('tt4', 'Office Girls')], [m('tt9', 'Post Office')], ['tt1'], ['tt3']);
deep(ranked.map(x => x.id), ['tt3', 'tt1', 'tt2', 'tt4', 'tt9']); // popular outweighs an exact name, as on Android

// Sync to this line: the line nearest the press (less the reaction) moves to it; the anchored line is skipped.
const sync = run('syncMatch');
deep(sync([10000, 20000], 12250, 0, null), { delayMs: 2000, lineMs: 10000 });
deep(sync([10000, 20000], 12250, 0, 10000), { delayMs: -8000, lineMs: 20000 });
assert.strictEqual(sync([10000], 60000, 0, null), null);

// Subtitles: the language asked for, then the most words shared with the release.
const subs = [{ url: 'a', lang: 'spa', name: 'Film.2020.1080p.WEB' }, { url: 'b', lang: 'eng', name: 'Film 2020 720p' }, { url: 'c', lang: 'eng', name: 'Film.2020.1080p.WEB.x264' }, { url: 'c', lang: 'eng', name: 'dupe' }];
deep(run('rankSubtitles')(subs, 'eng', 'Film.2020.1080p.WEB.x264-GRP').map(s => s.url), ['c', 'b']);
deep(run('rankSubtitles')(subs, 'fre', 'Film.2020.1080p').map(s => s.url), ['a', 'c', 'b']); // none in it: every language
assert.strictEqual(run('subdlLang')('eng'), 'EN');
assert.strictEqual(run('subdlLang')('fre'), 'FR');
assert.strictEqual(run('subdlLang')('gre'), 'EL');
// Its bytes: UTF-8 and UTF-16 as they say, anything older by the language.
const text = (bytes, lang) => run('subText')(Uint8Array.from(bytes), lang);
assert.strictEqual(text(Buffer.from('\uFEFFПривет', 'utf8'), 'rus'), 'Привет');
assert.strictEqual(text(Buffer.from('\uFEFFПривет', 'utf16le'), 'rus'), 'Привет');
assert.strictEqual(text([0xCF, 0xF0, 0xE8, 0xE2, 0xE5, 0xF2], 'ru'), 'Привет');
assert.strictEqual(text([0xE3, 0xD1, 0xCD, 0xC8, 0xC7], 'ara'), 'مرحبا');
assert.strictEqual(text([0xC3, 0xE5, 0xE9, 0xDC], 'ell'), 'Γειά');
assert.strictEqual(text([0xFE, 0x65, 0x79], 'tur'), 'şey');
assert.strictEqual(text([0x68, 0xE9], undefined), 'hé');

// A release with programs in it (LibTest.kt's runnableInRelease): named, two of them, the links to a site not counted.
const beside = names => run('runnableWarning')(names.map(name => ({ name })));
assert.strictEqual(beside(['Film/Film.mkv', 'Film/Codec Installer.exe', 'Film/Play.LNK', 'Film/Film.mp4.exe. ', 'Film/English.srt', 'app.apk', 'Film/More films.url']),
  'This release also holds a program (Codec Installer.exe, Play.LNK and 2 more). Releases like that are usually fake or carry malware — Watchly never downloads it, but consider another release.');
assert.strictEqual(beside(['Film/Film.mkv', 'Film/More films.url']), null);

// Choppy: AV1 at 4K is beyond this decoder; at 1080p it is fine; a name with no codec says nothing.
assert.strictEqual(run('choppy')('Film.2020.2160p.WEB.AV1-GRP'), 'AV1 4K');
assert.strictEqual(run('choppy')('Film.2020.1080p.WEB.AV1-GRP'), null);
assert.strictEqual(run('choppy')('Film.2020.1080p.WEB'), null);
deep(JSON.parse(JSON.stringify(run('videoOf')('Show.S01E01.720p.60fps.x265'))), { codec: 'HEVC', width: 1280, height: 720, fps: 60 });

// Upcoming: in the window, soonest first, specials out, each title once.
const show = { id: 'tt5', type: 'series', name: 'Show', videos: [
  { season: 0, episode: 1, released: '2026-12-08T00:00:00Z' }, { season: 2, episode: 5, released: '2026-12-10T00:00:00Z', name: 'The Long Night' },
  { season: 2, episode: 6, released: '2026-12-17T00:00:00Z' }, { season: 1, episode: 1, released: '2025-01-01T00:00:00Z' }] };
const film = { id: 'tt6', type: 'movie', name: 'Film', released: '2026-12-09T00:00:00Z' };
const up = run('upcomingOf')([show, film], '2026-12-07', '2027-02-05');
deep(up.map(c => c.meta.id + ' ' + c.date), ['tt6 2026-12-09', 'tt5 2026-12-10']);
assert.strictEqual(run('upcomingWhat')(up[1]), 'S2 E5 · The Long Night');
assert.strictEqual(run('upcomingLabel')('2026-12-08', Date.parse('2026-12-07T12:00:00Z')), 'Tomorrow');

// TorBox: the addon's filename, else the episode, else the biggest video; its own copy found by size and name.
const files = [{ name: 'Pack/Show.S01E01.mkv', size: 5 }, { name: 'Pack/Show.S01E02.mkv', size: 4 }, { name: 'Pack/sample.mkv', size: 1 }, { name: 'Pack/info.nfo', size: 9 }];
const hit = f => ({ stream: { behaviorHints: f ? { filename: f } : {} } });
assert.strictEqual(run('torboxPickFile')(files, hit(null), 1, 2).name, 'Pack/Show.S01E02.mkv');
assert.strictEqual(run('torboxPickFile')(files, hit('sample.mkv'), 1, 2).name, 'Pack/sample.mkv');
assert.strictEqual(run('torboxPickFile')(files, hit(null), 0, 0).name, 'Pack/Show.S01E01.mkv');
assert.strictEqual(run('torboxPickFile')(files, hit(null), 9, 9), run('PICK.ASK'));
assert.strictEqual(run('torboxPickFile')(files, { stream: { torboxFile: 'Pack/Show.S01E01.mkv' } }, 9, 9).name, 'Pack/Show.S01E01.mkv', 'the one picked then');
assert.strictEqual(run('torboxMatch')([{ id: 7, name: 'Show.S01E02.mkv', size: 4 }, { id: 8, name: 'x.mkv', size: 4 }], 'Pack/Show.S01E02.mkv', 4).id, 7);

// Home's rows: Continue Watching, not there yet when the rows were moved, comes in where it belongs and not last.
deep(run('arrangeRows')(['resume', 'upcoming', 'a', 'b', 'c'], ['a', 'upcoming', 'gone', 'b', 'c']), ['resume', 'a', 'upcoming', 'b', 'c']);
deep(run('arrangeRows')(['resume', 'a', 'new', 'b'], ['b', 'a', 'resume']), ['b', 'a', 'new', 'resume']);
deep(run('arrangeRows')(['resume', 'a'], []), ['resume', 'a']);
// The networks and studios start off, and one switch turns a row over.
deep(['networks', 'studios', 'resume', 'list'].filter(k => run('hidesRow')(['networks', 'resume'], k)), ['studios', 'resume']);

// A list is kept without its episodes.
deep(run('slim')({ metas: [{ id: 'tt1', name: 'A', type: 'series', links: [1], videos: [{ season: 0 }, { season: 1 }, { season: 2 }, { season: 2 }] }, { id: 'tt2', name: 'B' }] }),
  { metas: [{ id: 'tt1', name: 'A', type: 'series' }, { id: 'tt2', name: 'B' }] });

// The TV's storage full of kept answers: a resume spot is saved all the same, the oldest answers making room.
{
  const ls = ctx.localStorage, plain = ls.setItem;
  const used = () => Object.keys(mem).reduce((n, k) => n + k.length + mem[k].length, 0);
  Object.defineProperty(ls, 'length', { configurable: true, get: () => Object.keys(mem).length });
  ls.key = i => Object.keys(mem)[i];
  ls.setItem = (k, v) => { if (used() - (k in mem ? k.length + mem[k].length : 0) + k.length + v.length > 20000) throw new Error('QuotaExceededError'); plain(k, v); };
  for (let i = 0; i < 8; i++) plain('watchly.c.u' + i, JSON.stringify({ at: 1000 + i, r: 'x'.repeat(2400) }));
  run('saveSpot({ meta: { id: "tt77", type: "movie", name: "Full" }, videoId: "tt77", stream: { infoHash: "b".repeat(1500) } }, 600, 6000)');
  assert.strictEqual(run('spotOf("tt77").t'), 600);
  assert.ok(!('watchly.c.u0' in mem) && 'watchly.c.u7' in mem, 'the oldest go, the newest stay');
  run('store').set('c.huge', { at: 9, r: 'x'.repeat(30000) }); // more than there is: given up on, the spots untouched
  assert.strictEqual(run('spotOf("tt77").t'), 600);
  ls.setItem = plain;
  // A deleted profile's things go with it; the others' stay, one whose id only starts the same too.
  run('saveProfiles([{ id: "p1" }, { id: "p1x" }]); store.set("p.p1.stremio", { authKey: "k" }); store.set("p.p1x.history", { a: 1 }); removeProfile("p1")');
  deep(Object.keys(mem).filter(k => /^watchly\.p\./.test(k)), ['watchly.p.p1x.history']);
  deep(run('profiles()'), [{ id: 'p1x' }]);
  Object.keys(mem).forEach(k => { delete mem[k]; });
}

// Press me: a skipped one stays away until all were shown, then not the last first; the only one again; nothing from nothing; the rating and decade asked for.
for (let i = 0; i < 40; i++) {
  const shown = [], got = [1, 2, 3, 4].map(() => run('pressPick')([m('a'), m('b'), m('c')], shown).id);
  assert.strictEqual(new Set(got.slice(0, 3)).size, 3);
  assert.notStrictEqual(got[3], got[2]);
}
assert.strictEqual(run('pressPick')([m('d')], ['d']).id, 'd');
assert.strictEqual(run('pressPick')([], ['d']), null);
{
  const has = run('pressHasAll'), both = { genres: ['Drama', 'Horror', 'Comedy'] };
  assert(has(both, ['Horror', 'Comedy']) && !has(both, ['Horror', 'War']) && has(both, ['War']) && has(both, []), 'a title with both genres, not one of them');
  const fits = run('pressFits'), t = { releaseInfo: '2019-2022', imdbRating: '7.4' };
  deep([fits(t, 0, null), fits(t, 7, 2010), fits(t, 8, null), fits(t, 0, 2020)], [true, true, false, false]);
  deep([fits({ releaseInfo: '1972' }, 0, 0), fits({}, 0, 0), fits({}, 6, null)], [true, false, false]);
}

// A watch order: what its films add up to, and which were seen, here or on an account.
deep([run('totalRuntime')([{ runtime: '107 min' }, { runtime: '95 min' }, {}]), run('totalRuntime')([{}])], ['3h 22m', '']);
run('function syncedFilm(id) { return id === "tt3"; } pstore.set("marks", { tt1: 1 }); pstore.set("history", { tt2: { t: 95, d: 100 }, tt4: { t: 50, d: 100 } })');
deep(['tt1', 'tt2', 'tt3', 'tt4', 'tt5'].filter(run('filmsSeen()')), ['tt1', 'tt2', 'tt3']);
run('pstore.set("marks", null); pstore.set("history", null)');

// The day streak:nothing watched yet today doesn't break it, a whole day without does.
const streak = (...on) => run('streakOf')(on.reduce((o, n) => { o[new Date(2026, 11, n).toDateString()] = 1; return o; }, {}), new Date(2026, 11, 25));
deep([streak(23, 24, 25), streak(23, 24), streak(22, 23), streak(22, 24, 25), streak()], [3, 2, 0, 2, 0]);

// Your stats, as Android's LibTest has them: last year's evening isn't this year's, three days in a row, and what the accounts
// say was watched counted once — not a title timed or played here — with one of no date in all time only.
{
  const H = 3600, now = new Date(2026, 10, 14, 12).getTime();
  const log = { base: 10 * H, days: { '2025-12-31': { tt1: 5 * H }, '2026-03-02': { tt1: 2 * H, tt2: H }, '2026-11-12': { tt2: H }, '2026-11-13': { tt2: 2 * H }, '2026-11-14': { tt3: H / 2 } },
    titles: { tt1: { n: 'A', k: 'tv' }, tt2: { n: 'B', k: 'movie' }, tt3: { n: 'C', k: 'movie' } } };
  const s = run('watchStats')(log, now);
  deep([s.allTime, s.thisYear, s.thisMonth, s.top[0], s.shows, s.films, s.streak, s.longest, s.activeDays, s.busiest], [21.5 * H, 6.5 * H, 3.5 * H, ['tt2', 4 * H], 1, 2, 3, 3, 5, 'Wednesdays']);
  const far = { films: { tt2: 1, tt4: 1, tt9: 1 }, episodes: { tt5: { '1:1': 1, '1:2': 1, '1:3': 1 } }, finishedAt: { tt4: new Date(2026, 10, 13, 20).getTime() }, names: { tt4: 'Four' } };
  const all = run('withAccounts')(log, far, { tt9: 1 }), a = run('watchStats')(all.log, now), film = 110 * 60, eps = 3 * 42 * 60;
  deep([all.estimated, a.allTime, a.thisMonth, a.shows, a.films, all.log.titles.tt4.n], [film + eps, s.allTime + film + eps, s.thisMonth + film, 1, 3, 'Four']);
  deep(log.days['2026-11-13'], { tt2: 2 * H }, 'the log itself untouched');
  deep([3 * H + 300, 42 * 60].map(run('hoursOf')), ['3h 05m', '42m']);
  // As a film plays: the first save counts nothing, nor does a jump or a pause; the days past the most kept go, and their titles.
  run('pstore.set("history", null); pstore.set("watch-log", null); var c = { meta: { id: "tt1", type: "series", name: "A" }, videoId: "tt1:1:1" }; [100, 110, 110, 500, 512, 505].forEach(t => saveSpot(c, t, 1000))');
  const kept = run('watchLog()'), today = run('localDay(Date.now())');
  deep(kept, { base: 100, days: { [today]: { tt1: 22 } }, titles: { tt1: { n: 'A', k: 'tv' } } });
  const noon = new Date(new Date().setHours(12)); // the clocks changing never skips a day from here
  for (let i = 1; i <= 400; i++) kept.days[run('localDay')(noon.getTime() - i * 864e5)] = { ['tt' + (100 + i)]: 60 };
  Object.keys(kept.days).forEach(d => Object.keys(kept.days[d]).forEach(id => { kept.titles[id] = kept.titles[id] || { n: id, k: 'movie' }; }));
  run('pstore').set('watch-log', kept);
  run('logWatched({ id: "tt1", type: "series", name: "A" }, 10)');
  const after = run('watchLog()');
  deep([Object.keys(after.days).length, 'tt500' in after.titles, 'tt499' in after.titles, after.days[today].tt1], [400, false, true, 32]);
  run('pstore.set("history", null); pstore.set("watch-log", null)');
}

// The episode a party's file is, by its name: the file's own before its folder's, and none rather than a guess.
deep(['Show.S01E03.1080p.mkv', 'Show S01E01/Show s2e07v2.mkv', 'Show.1x04.mkv', 'Show.S01E05/video.mkv', 'Show.S01/Extra.1080p.mkv', null].map(run('epOfName')),
  [{ season: 1, episode: 3 }, { season: 2, episode: 7 }, { season: 1, episode: 4 }, { season: 1, episode: 5 }, null, null]);

// How Play picks (Search.kt's rank, rankEpisode and merge): a link, then the most seeds whatever the quality, other apps' last.
{
  const h = (id, seeders, o) => Object.assign({ id, seeders, release: id, size: 0, scope: 'Episode', direct: false, external: false, quality: null }, o);
  const order = (l, type, season) => run('rankHits')(l, type, season).map(x => x.id);
  deep(order([h('hd', 5, { quality: '1080p' }), h('app', 0, { external: true }), h('sd', 90), h('link', 0, { direct: true })], 'movie'), ['link', 'sd', 'hd', 'app']);
  // The same torrent from two addons: once, as the one that found more seeds has it, with the bigger size told.
  const both = run('rankHits')([h('a', 3, { addon: 'A', size: 9 }), h('b', 5), h('a', 8, { addon: 'B' })], 'movie');
  deep(both.map(x => [x.id, x.seeders, x.addon || '', x.size]), [['a', 8, 'B', 9], ['b', 5, '', 0]]);
  // An episode of season 2: its pack, the loose ones, then what holds more, is another season's or nobody has.
  const pack = (release, seeders) => h(release, seeders, { scope: 'Season pack' });
  deep(order([h('one', 50), pack('Show S01', 99), pack('Show S02', 4), h('dead', 0), h('all', 70, { scope: 'Complete series' }), pack('Show S02 old', 0), h('link', 0, { direct: true })], 'series', 2),
    ['link', 'Show S02', 'one', 'Show S01', 'all', 'dead', 'Show S02 old']);
  deep(['Show.S01E02.1080p', 'Show.S02.1080p', 'Show S01-S04', 'Show Season 3', 'Show Complete Series', 'Show S2 [29]', 'Show S01E01-E12', 'Show S01E01-03', 'Show'].map(run('scopeOf')),
    ['Episode', 'Season pack', 'Complete series', 'Season pack', 'Complete series', 'Episode', 'Season pack', 'Season pack', 'Episode']);
}

// The phone's backup: history to resume spots, saved to My List, the phone's own setting names.
const backup = { app: 'watchly', version: 1, data: {
  'torrent-history': JSON.stringify([{ uri: 'magnet:?xt=urn:btih:' + 'a'.repeat(40), imdb: 'tt5', kind: 'tv', titleName: 'Show', torrentName: 'Show.S01.1080p',
    files: [{ index: 3, name: 'Show/Show.S01E04.mkv', size: 900 }], positions: { 3: 600 }, durations: { 3: 1800 }, played: { 3: 1700000000000 } }]),
  saved: JSON.stringify([{ imdb: 'tt6', kind: 'movie', title: 'Film', at: 5 }]),
  searches: JSON.stringify(['dune']),
  settings: JSON.stringify({ subLang: 'EN', playerScale: 'Zoom to fill', subSize: 'large', subColor: 'yellow', partyHoldSec: 45, autoSkipIntro: true,
    addons: [{ url: 'https://addon.example/manifest.json', on: false, manifest: JSON.stringify({ id: 'x', name: 'X', version: '1', resources: ['stream'], types: ['movie'], catalogs: [{ type: 'movie', id: 'new' }] }) }] }),
  'marked-watched': JSON.stringify({ films: ['tt8'], episodes: { tt5: ['1:1', '1:2'] } }),
  homeOrder: JSON.stringify(['list', 'chart:tv', 'shelf:movie:addon:' + run('javaHash')('https://addon.example|movie|new'), 'shelf:movie:trending', 'shelf:tv:Drama']),
  homeHidden: JSON.stringify(['upcoming'])
} };
// Java's own: 99162322, and -2147483648 taken as unsigned.
deep(['hello', 'polygenelubricants'].map(run('javaHash')), [(99162322).toString(36), (2147483648).toString(36)]);
assert.strictEqual(run('restoreBackup')(JSON.stringify(backup)), 5);
deep(Object.keys(run('marks()')), ['tt8', 'tt5:1:1', 'tt5:1:2']);
deep([run('settings().homeOrder'), run('settings().homeHidden')], [['list', 'chart:series', 'addon:https://addon.example:movie:new', 'shelf:movie:', 'shelf:series:Drama'], ['upcoming']]);const h = run('history()')['tt5:1:4'];
assert.strictEqual(h.t, 600);
assert.strictEqual(h.stream.infoHash, 'a'.repeat(40));
assert.strictEqual(h.stream.behaviorHints.filename, 'Show.S01E04.mkv');
assert.strictEqual(run('myList()')[0].id, 'tt6');
const s = run('settings()');
assert.strictEqual(s.subLang, 'eng');
assert.strictEqual(s.playerScale, 'zoom');
deep(JSON.parse(JSON.stringify(s.subtitles)), { size: 'large', yellow: true, box: false, edge: 'outline', raise: 0, font: '' }); // the rest as they come
assert.strictEqual(s.partyWaitSec, 30);
assert.strictEqual(s.autoSkipIntro, true);
assert.strictEqual(run('addons.length'), 1);
assert.strictEqual(run('addons[0].on'), false);
assert.throws(() => run('restoreBackup')('{"app":"other"}'), /isn’t a Watchly backup/);

// A backup made here, opened by another profile: all of it as it was, by the phone's names for it in the file.
{
  run('toggleLiked({ id: "tt9", type: "series", name: "Loved" }); pstore.set("aired-counts", { tt9: 4 }); setSettings({ genres: ["Drama"], cinematic: false, accent: "#3366CC" })');
  run(`{ const c = { meta: { id: "tt5", type: "series", name: "Show" }, videoId: "tt5:2:7", hit: null }, all = history();
    all["tt5:2:7"] = { id: "tt5", type: "series", name: "Show", videoId: "tt5:2:7", season: 2, episode: 7, t: 300, d: 1500, at: 1800000000000, stream: { infoHash: "${'c'.repeat(40)}", fileIdx: 6 }, release: "Show S02", size: 5, seeders: 3 };
    pstore.set("history", all); }`);
  const kinds = ['history', 'list', 'liked', 'marks', 'aired-counts', 'searches', 'watch-log'], all = () => JSON.parse(JSON.stringify([kinds.map(k => run('pstore').get(k, null)), run('settings()')]));
  const spots = l => Object.keys(l[0][0]).sort().map(k => { const e = l[0][0][k]; return [k, e.t, e.d, e.at, e.name, e.stream.infoHash]; });
  const file = run('exportBackup()'), was = all(), sent = JSON.parse(file), st = JSON.parse(sent.data.settings);
  deep([sent.app, sent.version, Object.values(sent.data).every(v => typeof v === 'string')], ['watchly', 1, true]);
  deep([st.accent, st.playerScale, st.subLang, st.partyHoldSec], [0xFF3366CC | 0, 'Zoom to fill', 'EN', 30]);
  deep(JSON.parse(sent.data.homeOrder), JSON.parse(backup.data.homeOrder));
  deep(JSON.parse(sent.data['torrent-history'])[0].files, [{ index: 6, name: 'S02E07 Show S02', size: 5, isVideo: true, isSubtitle: false }]);
  run('pstore.who = { id: "p2", name: "Kim" }');
  assert.strictEqual(run('restoreBackup')(file), 7);
  const is = all();
  deep(spots(is), spots(was));
  deep([1, 2].map(i => is[0][i].map(x => [x.id, x.type, x.name])), [1, 2].map(i => was[0][i].map(x => [x.id, x.type, x.name])));
  deep([Object.keys(is[0][3]).sort(), is[0].slice(4, 6), is[1]], [Object.keys(was[0][3]).sort(), was[0].slice(4, 6), was[1]]);
  // A file from anywhere: what isn't of its kind is passed over, and what isn't JSON in a string or isn't known isn't read.
  run('pstore.who = { id: "p3", name: "Lee" }');
  assert.strictEqual(run('restoreBackup')(JSON.stringify({ app: 'watchly', data: { profiles: '[1]', searches: ['x'], settings: '{"addons":[{"url":7},{"url":"https://bad.example","manifest":"{}"},{"url":"https://bad.example","manifest":"no"}]}', 'aired-counts': '{"tt1":"no","tt2":2}', saved: '[null,7,{"imdb":"tt3","title":{}}]',
    'marked-watched': '{"films":"tt1","episodes":{"tt4":["1:1",{},"x"],"y":["1:1"]}}', 'watch-log': '{"days":{"2026-01-01":{"tt1":"a","tt2":5},"z":{}},"titles":{"tt2":null}}', 'torrent-history': '[null,{"imdb":"tt5","positions":[1]}]' } })), 5);
  assert.strictEqual(run('addons.length'), 1);
  deep([run('airedCounts()'), run('myList()').map(x => [x.id, x.name]), Object.keys(run('marks()')), run('watchLog()'), run('history()'), run('searches()')],
    [{ tt2: 2 }, [['tt3', '']], ['tt4:1:1'], { base: 0, days: { '2026-01-01': { tt2: 5 } }, titles: { tt2: { n: '', k: 'movie' } } }, {}, []]);
  run('pstore.who = { id: "p1", name: "Sam" }');
}

// How sources and titles are listed: one without the number last either way, equals as they came.
{
  const src = [{ id: 'a', size: 5, seeders: 1 }, { id: 'b', size: 0, seeders: 9 }, { id: 'c', size: 9, seeders: 1 }], by = o => run('orderHits')(src, o).map(x => x.id).join('');
  deep(['best', 'biggest', 'smallest', 'seeders'].map(by), ['abc', 'cab', 'acb', 'bac']);
  const t = [{ id: 'a', name: 'beta', imdbRating: '7.1', year: '2020' }, { id: 'b', name: 'Alpha', releaseInfo: '2024-' }, { id: 'c', name: 'Gamma', imdbRating: '8' }], as = o => run('orderTitles')(t, o).map(x => x.id).join('');
  deep(['popular', 'rated', 'newest', 'name'].map(as), ['abc', 'cab', 'bac', 'bac']);
}

// The calendar: every date of a title, not its first alone; a month's six weeks from the week's first day.
{
  const s = { id: 'tt1', type: 'series', name: 'S', videos: [1, 2].map(e => ({ season: 1, episode: e, released: '2026-02-0' + (e * 3) + 'T00:00:00Z' })) };
  deep([run('datesOf')([s], '2026-02-01', '2026-02-28').length, run('upcomingOf')([s], '2026-02-01', '2026-02-28').length], [2, 1]);
  deep([run('monthAfter')('2025-12', 1), run('monthAfter')('2026-01', -1)], ['2026-01', '2025-12']);
  const page = run('monthPage')('2026-02', 1);
  deep([page.length, page[0], page[41]], [42, '2026-01-26', '2026-03-08']);
}

// Trending: by IMDb id, one without is left out, pictures at the sizes a card and a page take.
const week = run('trendingOf')([{ title: 'One', poster_path: '/p.jpg', backdrop_path: '/b.jpg', overview: 'Plot', release_date: '2026-11-02' }, { title: 'No id', poster_path: '/q.jpg' }, { title: 'No poster' }], ['tt7', null, 'tt8'], 'movie');
deep(week, [{ id: 'tt7', type: 'movie', name: 'One', description: 'Plot', releaseInfo: '2026', poster: 'https://image.tmdb.org/t/p/w342/p.jpg', background: 'https://image.tmdb.org/t/p/w1280/b.jpg' }]);

// When a film may start (Store.kt's own cases): fast at the least, half speed at five seconds, and the ring never back at 100.
const need = run('startBufferMs');
assert.strictEqual(need(4000, 1000), 3000);
assert.strictEqual(need(5000, 10000), 5000);
assert.strictEqual(need(1000, 10000), 9000);
const ring = run('startShare');
deep([ring(false, 0, 0), ring(false, 0.5, 0), ring(false, 3, 0), ring(true, 1, 0), ring(true, 1, 0.5), ring(true, 1, 1)], [0, 25, 50, 50, 75, 99]);

// The next episode: from the pack playing, else its quality, else the best that plays here.
const nx = run('nextHit');
const rel = (id, quality, external) => ({ id, name: id, quality, external: !!external, seeders: 9 });
assert.strictEqual(nx([rel('a', '4K'), rel('b', '1080p'), rel('me', '720p')], rel('me', '1080p')).id, 'me');
assert.strictEqual(nx([rel('a', '4K'), rel('b', '1080p')], rel('me', '1080p')).id, 'b');
assert.strictEqual(nx([rel('x', '1080p', true), rel('a', '4K')], rel('me', '1080p')).id, 'a');
assert.strictEqual(nx([rel('x', '1080p', true)], rel('me', '1080p')), null);

// The viewer's source filters, and the next episode like the last (SourceRulesTest.kt's own cases).
const shot = (name, more) => Object.assign({ id: name, name, quality: run('quality')(name), seeders: 50, size: 0 }, more), GB = 1073741824;
['Film.2024.1080p.HDCAM.x264', 'Film 2024 CAMRip', 'Film.2024.CAM', 'Film.2024.720p.HDTS', 'Film.2024.TELESYNC.1080p'].forEach(n => assert.strictEqual(run('gradeOf')(shot(n)), 'CAM', n));
['Cam.2018.1080p.WEB', 'Camera.Obscura.2017.1080p', 'Cambridge.2020.1080p'].forEach(n => assert.strictEqual(run('gradeOf')(shot(n)), '1080p', n));
assert.strictEqual(run('gradeOf')(shot('Film.2024.DVDRip')), 'Other');
const may = run('allowed');
deep([may(shot('F.2160p', { size: 60 * GB }), [], 0), may(shot('F.2160p'), ['4K'], 0), may(shot('F.1080p', { size: 11 * GB }), [], 10), may(shot('F.1080p', { size: 9 * GB }), [], 10),
  may(shot('F.1080p'), [], 2), may(shot('F.2160p', { size: 60 * GB, own: true }), ['4K'], 10)], [true, false, false, true, true, true]);
const eps = [shot('Show.S01E02.2160p', { seeders: 900 }), shot('Show.S01E02.1080p.Hindi'), shot('Show.S01E02.1080p'), shot('Show.S01E02.720p', { group: 'g' })], firstLike = (n, more) => run('likeLast')(eps, shot(n, more))[0].name;
deep([firstLike('Show.S01E01.1080p'), firstLike('Show.S01E01.1080p.Hindi'), firstLike('Show.S01E01.2160p', { group: 'g' })], ['Show.S01E02.1080p', 'Show.S01E02.1080p.Hindi', 'Show.S01E02.720p']);
assert.strictEqual(run('likeLast')([eps[0], shot('Show.S01E02.1080p', { seeders: 1 })], shot('Show.S01E01.1080p'))[0], eps[0]);

// Play's answer a second after the first addon's, the slow one's still to come.
const slowOne = { url: 'https://slow.example', name: 'Slow', on: true, resources: [{ name: 'stream', types: ['movie'] }], catalogs: [] };
run('addons').length = 0;
run('addons').push(Object.assign({}, slowOne, { url: 'https://fast.example', name: 'Fast' }), slowOne);
ctx.TV.getJSON = u => new Promise(r => setTimeout(r, /fast/.test(u) ? 50 : 2500, { streams: [{ infoHash: (/fast/.test(u) ? 'a' : 'b').repeat(40), title: 'Film 1080p' }] }));
const t0 = Date.now(), asked = run('findSources')('movie', 'tt1');
asked.soon.then(r => {
  assert.ok(Date.now() - t0 < 2000 && Date.now() - t0 > 900, 'a second after the first');
  assert.strictEqual(r.hits.length, 1);
  return asked;
}).then(r => { assert.strictEqual(r.hits.length, 2); console.log('sources ok'); }).then(() => {
  // Recap and intro: IntroDB's first, TheIntroDB's for what it lacks, in the order they come.
  run(`TV.getJSON = u => /theintrodb/.test(u) ? Promise.resolve({ recap: [{ start_ms: null, end_ms: 65000 }], intro: [{ start_ms: 1000, end_ms: 2000 }] })
    : Promise.resolve({ intro: { start_sec: 70, end_sec: 100 }, recap: null })`);
  return run('skipsOf("tt1", 1, 2)');
}).then(r => {
  deep(r, [{ start: 0, end: 65, span: 'Skip recap' }, { start: 70, end: 100, span: 'Skip intro' }]);
  run('TV.getJSON = () => Promise.reject(new Error("offline"))');
  return run('skipsOf("tt2", 1, 2)');
}).then(r => { deep(r, []); console.log('skips ok'); }).then(async () => {
  // An addon's list is asked for again once it is 20 minutes old, and kept then; Cinemeta's stays as it is.
  const now = Date.now, own = 'https://new.example/catalog/movie/new.json', theirs = run('shelfUrl("movie")');
  let day = 1, clock = now();
  Date.now = () => clock;
  ctx.TV.getJSON = () => Promise.resolve({ metas: [{ id: 'tt' + day, name: 'Day ' + day, poster: 'p' }] });
  const ids = async url => (await run('catalog')(url)).map(x => x.id).join();
  assert.strictEqual(await ids(own) + await ids(theirs), 'tt1tt1');
  day = 2; clock += 19 * 60e3;
  assert.strictEqual(await ids(own), 'tt1', 'not at every look');
  clock += 2 * 60e3;
  assert.strictEqual(await ids(own) + await ids(theirs), 'tt2tt1');
  assert.strictEqual(run('peekCatalog')(own)[0].id, 'tt2', 'what the next start shows');
  ctx.TV.getJSON = () => Promise.reject(new Error('offline'));
  clock += 21 * 60e3;
  assert.strictEqual(await ids(own), 'tt2', 'offline: as it was');
  ctx.TV.getJSON = () => Promise.resolve({ metas: [{ id: 'tt3', name: 'Day 3', poster: 'p' }] });
  clock += 864e5;
  assert.strictEqual(await ids(theirs), 'tt3', 'an app left open: a day at most');
  console.log('addon lists ok');

  // New episodes (Library.kt's alerts): for every profile but the kids', the first look only counting, twice a day at most.
  const at = d => new Date(clock + d * 864e5).toISOString(), told = [];
  const videos = [{ season: 0, episode: 1, released: at(-9) }, { season: 1, episode: 1, released: at(-8), name: 'Pilot' }, { season: 1, episode: 2, released: at(-7), name: 'Episode 2' }, { season: 1, episode: 5, released: at(99) }];
  ctx.TV.getJSON = u => Promise.resolve({ meta: { id: 'tt50', type: 'series', name: 'Show', videos: videos.slice() } });
  const show = { id: 'tt50', type: 'series', name: 'Show' }, store = ctx.store;
  store.set('profiles', [{ id: 'a1' }, { id: 'a2' }, { id: 'a3', kids: true }, { id: 'a4' }]);
  store.set('p.a1.history', { x: Object.assign({ at: 1, t: 1, d: 2 }, show) });
  ['a2', 'a3', 'a4'].forEach(p => store.set('p.' + p + '.list', [show]));
  store.set('p.a4.settings', { episodeAlerts: false });
  run('pstore.who = { id: "a2" }');
  const look = () => run('episodeAlerts')(t => told.push(t)), texts = p => store.get('p.' + p + '.inbox', []).map(n => n.text);
  await look();
  deep([told, texts('a1'), store.get('p.a1.alerted-counts')], [[], [], { tt50: 2 }]);
  videos.push({ season: 1, episode: 3, released: at(0), name: 'Third' });
  clock += 11 * 36e5;
  await look();
  deep(texts('a1'), []);
  clock += 864e5;
  await look();
  deep([told, texts('a1'), texts('a2'), texts('a3'), texts('a4')], [['New episode of Show'], ['New episode: S1:E3 · Third'], ['New episode: S1:E3 · Third'], [], []]);
  videos.push({ season: 1, episode: 4, released: at(0), name: 'Episode 4' }, { season: 2, episode: 1, released: at(1) });
  clock += 2 * 864e5;
  await look();
  assert.strictEqual(texts('a1')[0], 'New episode: 2 new episodes, the latest is S2:E1');
  Date.now = now;
  console.log('alerts ok');

  // A kids profile's My List and Upcoming: family titles only, from an account by the family list alone, which has no genres.
  const soon = new Date(now() + 5 * 864e5).toISOString(), genres = { tt61: ['Family'], tt62: ['Animation', 'Horror'], tt63: ['Horror'], tt64: ['Drama'] };
  ctx.TV.getJSON = u => { const id = /(tt\d+)\.json/.exec(u)[1]; return Promise.resolve({ meta: { id, type: 'movie', name: id, genres: genres[id], released: soon } }); };
  run('pstore.who = { id: "k1", kids: true }; familyIds = { tt64: 1 }; syncedFilm = () => false; syncedList = () => ["tt63", "tt64"].map(id => ({ id, type: "movie", name: id }))');
  run('pstore.set("list", ["tt61", "tt62"].map(id => ({ id, type: "movie", name: id })))');
  deep((await run('kidsList(shownList())')).map(x => x.id), ['tt61', 'tt64']);
  deep((await run('upcoming()')).map(c => c.meta.id).sort(), ['tt61', 'tt64']);
  console.log('kids ok');

  // New Episodes: a series met for the first time only sets its count; more out since is new, until its page is opened. One liked is followed.
  const out = n => ({ id: 'tt70', type: 'series', name: 'New', videos: Array.from({ length: n }, (_, i) => ({ season: 1, episode: i + 1, released: new Date(now() - 864e5).toISOString() })) });
  ctx.TV.getJSON = () => Promise.resolve({ meta: out(3) });
  run('pstore.who = { id: "n1" }; syncedList = () => []');
  assert.strictEqual(run('toggleLiked')({ id: 'tt70', type: 'series', name: 'New' }), true);
  deep([run('isLiked("tt70")'), run('myList()'), await run('newEpisodes()'), run('airedCounts()')], [true, [], [], { tt70: 3 }]);
  run('pstore.set("aired-counts", { tt70: 1 })');
  deep((await run('newEpisodes()')).map(x => [x.meta.id, x.count, x.aired]), [['tt70', 2, 3]]);
  run('markSeen')(out(3));
  deep(await run('newEpisodes()'), []);
  assert.strictEqual(run('toggleLiked')({ id: 'tt70' }), false);
  deep(run('liked()'), []);

  // A source's seeders as the trackers count them now: the higher number, and as they were with no answer.
  const src = [{ id: 'a'.repeat(40), seeders: 2 }, { id: 'b'.repeat(40), seeders: 9 }, { id: 'https://x.example/f.mkv', seeders: 0 }];
  ctx.TV.service = () => Promise.resolve('http://tv');
  ctx.TV.getJSON = () => Promise.resolve({ ['a'.repeat(40)]: 5, ['b'.repeat(40)]: 1 });
  deep((await run('liveSeeds')(src)).map(x => x.seeders), [5, 9, 0]);
  ctx.TV.getJSON = () => Promise.reject(new Error('offline'));
  assert.strictEqual(await run('liveSeeds')(src), src);
  console.log('new episodes ok');
}).catch(e => { console.error(e); process.exit(1); });

console.log('data ok');
