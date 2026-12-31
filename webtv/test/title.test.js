// node test/title.test.js — title.js and tv.js: what TMDB says of a title read as Android reads it, episodes' names in another
// language, and which trailer; that a trailer's page is served for a video's id and nothing else.
'use strict';
const assert = require('assert'), fs = require('fs'), path = require('path'), vm = require('vm'), http = require('http');
const deep = (a, b) => assert.deepStrictEqual(JSON.parse(JSON.stringify(a)), b);
const read = f => fs.readFileSync(path.join(__dirname, '..', 'app', f), 'utf8');
let on = true, tag = 'pt';
const ctx = vm.createContext({ tmdbImage: (size, p) => p ? size + p : '', settings: () => ({ localDetails: on }), languageTag: () => tag });
vm.runInContext(read('title.js'), ctx);
// Every script of the app reads as one, the pages' too, which no test runs: a bracket missing there was a black screen.
fs.readdirSync(path.join(__dirname, '..', 'app')).filter(f => /\.js$/.test(f)).forEach(f => new vm.Script(read(f), { filename: f }));

const o = {
  networks: [{ id: 1, name: 'One', logo_path: '/a.png' }, { id: 1, name: 'One' }, { id: 2, name: 'Two', logo_path: null }], production_companies: [{ id: 9, name: 'Maker' }],
  reviews: { results: [{ author: 'Ann', author_details: { rating: 8 }, content: '**Good** <em>film</em>, [see](https://a.example/x)\r\n\n\n\nEnd', created_at: '2024-05-06T01:02:03Z' }, { author: 'Bo', author_details: { rating: null }, content: ' ' }] },
  videos: { results: [{ site: 'YouTube', type: 'Teaser', key: 'teaser_____' }, { site: 'YouTube', type: 'Trailer', key: 'fanmade____' }, { site: 'YouTube', type: 'Trailer', official: true, key: 'official___' }] } };
deep(ctx.titleExtras(o, true), { studios: [{ id: 1, name: 'One', logo: 'w300/a.png', network: true }, { id: 2, name: 'Two', logo: '', network: true }],
  reviews: [{ author: 'Ann', score: '8', text: 'Good film, see\n\nEnd', on: '2024-05-06' }], trailer: 'official___' });
assert.strictEqual(ctx.titleExtras(o, false).studios[0].name, 'Maker');
deep(ctx.titleExtras({}, true), { studios: [], reviews: [], trailer: '' });

assert.strictEqual(ctx.trailerOf({ trailers: [{ type: 'Clip', source: 'clip_______' }, { type: 'Trailer', source: 'trailer____' }] }), 'trailer____');
assert.strictEqual(ctx.trailerOf({ trailerStreams: [{ ytId: '"><script>' }] }), '');

const w = ctx.parseEpisodeWords({ episodes: [{ episode_number: 5, name: 'Folge 5', overview: 'Es war' }, { episode_number: 6, name: '第6話', overview: '' }, { episode_number: 7, name: 'Die 7 Samurai kommen' }, { episode_number: 8, name: 'Kapitel 9' }] });
deep(Object.keys(w).map(n => w[n].name), ['', '', 'Die 7 Samurai kommen', 'Kapitel 9']);
assert.strictEqual(w[5].story, 'Es war');

assert.strictEqual(ctx.wordsIn(), 'pt-BR');
tag = 'de'; assert.strictEqual(ctx.wordsIn(), 'de');
tag = 'en'; assert.strictEqual(ctx.wordsIn(), '');
tag = 'de'; on = false; assert.strictEqual(ctx.wordsIn(), '');

// Kids, and names as two sites spell them.
deep(['PG-13', 'TV-MA', '16', 'PG', 'TV-Y7', '', null].map(ctx.tooOldForKids), [true, true, true, false, false, false, false]);
deep([ctx.sameName('D.B. Weiss', 'DB weiss'), ctx.sameName('Ann', 'Anna'), ctx.sameName('', '-')], [true, false, false]);

// Where a series stands: left part-way, gone on from, an account's, and what is seen here or there.
const eps = [[1, 1], [1, 2], [2, 1], [0, 1]].map(x => ({ id: 'tt1:' + x[0] + ':' + x[1], season: x[0], episode: x[1] }));
const spots = {}, seen = {}; let paused = [];
let since = []; // the ids finished on another device since they were left here
Object.assign(ctx, { WATCHED_AT: 0.8, finishedSince: e => since.indexOf(e.videoId) >= 0, ANIME_GENRE: 'Anime', AniList: { lib: { upNext: [] } }, syncedPaused: () => paused, spotOf: id => spots[id] || null,
  ratioOf: id => seen[id] ? 1 : spots[id] ? spots[id].t / spots[id].d : 0, inProgress: e => e.t > 30 && e.t / e.d < 0.95, dayOf: () => '2026-01-02' });
const at = () => ctx.continueAt({ id: 'tt1' }, eps).id;
assert.strictEqual(at(), 'tt1:1:1');
seen['tt1:1:1'] = 1; assert.strictEqual(at(), 'tt1:1:2');
paused = [{ id: 'tt1', ep: { season: 2, episode: 1 }, t: 600, progress: 25 }]; assert.strictEqual(at(), 'tt1:2:1');
deep(ctx.leftOffAt({ id: 'tt1' }, eps[2]), { t: 600, left: 1800 });
assert.strictEqual(ctx.leftOffAt({ id: 'tt1' }, eps[1]), null);
spots['tt1:1:2'] = { videoId: 'tt1:1:2', t: 100, d: 1000, at: 5 }; assert.strictEqual(at(), 'tt1:1:2');
deep(ctx.leftOffAt({ id: 'tt1' }, eps[1]), { t: 100, left: 900 });
since = ['tt1:1:2']; deep([at(), ctx.leftOffAt({ id: 'tt1' }, eps[1])], ['tt1:2:1', null]); since = []; // seen through elsewhere: on from what the account has
spots['tt1:1:2'].t = 950; assert.strictEqual(at(), 'tt1:2:1');
spots['tt1:2:1'] = { videoId: 'tt1:2:1', t: 990, d: 1000, at: 6 }; assert.strictEqual(at(), 'tt1:1:1'); // the last was the last: not the specials
deep([ctx.isOut({ released: '2026-01-02T00:00:00Z' }), ctx.isOut({ released: '2026-01-03' }), ctx.isOut({})], [true, false, true]);

// A long-running anime: numbers through the show, whether each season counts from 1 or goes on; a hundred to a chip.
const long = [];
for (let e = 1; e <= 61; e++) long.push({ id: 'a' + e, season: 1, episode: e });
for (let e = 1; e <= 60; e++) long.push({ id: 'b' + e, season: 2, episode: e });
long.push({ id: 'c', season: 3, episode: 122 }, { id: 's', season: 0, episode: 1 });
assert.ok(ctx.numberedThrough({ genres: ['Animation'] }, long) && !ctx.numberedThrough({ genres: ['Drama'] }, long) && !ctx.numberedThrough({ genres: ['Anime'] }, eps));
const n = ctx.absoluteNumbers(long);
deep([n.a61, n.b1, n.b60, n.c, n.s], [61, 62, 121, 122, undefined].map(x => x === undefined ? null : x));
deep(ctx.episodeGroups(long, true).map(g => g.length), [100, 22]);
deep(ctx.episodeGroups(eps, false).map(g => g.length), [2, 1, 1]);

process.env.WATCHLY_PORT = '6995';
process.env.WATCHLY_NO_UPNP = '1';
const get = p => new Promise((ok, no) => http.get('http://127.0.0.1:6995' + p, r => { let t = ''; r.on('data', d => { t += d; }); r.on('end', () => ok([r.statusCode, t])); }).on('error', no));
require('../service/server').start(async () => {
  const good = await get('/trailer?v=abc-DEF_123'), bad = await get('/trailer?v=' + encodeURIComponent('abc"});alert('));
  assert.ok(good[0] === 200 && good[1].includes('videoId:"abc-DEF_123"'));
  assert.strictEqual(bad[0], 400);
  assert.strictEqual((await get('/trailer?v=abc-DEF_123&v=abc-DEF_124'))[0], 400);
  console.log('title ok');
  process.exit(0);
});
