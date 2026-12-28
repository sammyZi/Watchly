// node --test party/cache.test.mjs
import { test, beforeEach } from 'node:test';
import assert from 'node:assert/strict';
import { DatabaseSync } from 'node:sqlite';
import { readFileSync } from 'node:fs';
import { cached, stock, sweep } from './cache.js';
import { cachePage } from './cachepage.js';

const DAY = 864e5;
const FILM = 'v3-cinemeta.strem.io/meta/movie/tt1160419.json';
const KEY = '0123456789abcdef0123456789abcdef';
let db, env, asked, service, near;

beforeEach(() => {
  db = new DatabaseSync(':memory:');
  for (const f of ['0001_titles', '0002_cache_page']) db.exec(readFileSync(new URL(`./migrations-titles/${f}.sql`, import.meta.url), 'utf8'));
  // Just enough of Cloudflare's D1 over Node's own SQLite, and of its cache over a Map.
  env = { TALLY_MS: 0, STATS_KEY: 'k', TITLES: {
    prepare: (sql) => ({ bind: (...a) => ({ run: async () => ({ meta: { changes: Number(db.prepare(sql).run(...a).changes) } }), first: async () => db.prepare(sql).get(...a) ?? null, all: async () => ({ results: db.prepare(sql).all(...a) }) }) }),
    batch: (all) => Promise.all(all.map((s) => s.all())),
  } };
  near = new Map();
  globalThis.caches = { default: { match: async (k) => near.get(k)?.clone(), put: async (k, v) => { near.set(k, v); } } };
  asked = [];
  service = () => Response.json({ meta: { name: 'Dune' } });
  globalThis.fetch = async (url) => { asked.push(url); return service(url); };
});
const rows = () => db.prepare('SELECT * FROM titles ORDER BY path').all();
const age = (ms) => { near.clear(); db.prepare('UPDATE titles SET at = at - ?1, seen = seen - ?1').run(ms); };
/** [wait]: the phone can't ask the service itself. */
async function get(path, { wait = false, method = 'GET' } = {}) {
  const later = [];
  const res = await cached(new Request('https://x/cache/' + path, { method, headers: wait ? { 'x-watchly-wait': '1' } : {} }), env, { waitUntil: (p) => later.push(p) });
  // What is left for later may leave more for later.
  for (const p of later) await p;
  return res;
}
const show = async (query = '') => (await cachePage(new Request('https://x/stats/cache' + query, { headers: { authorization: 'Basic ' + btoa('me:k') } }), env)).text();
const name = async (res) => (await res.json()).meta.name;

test('not kept: said so at once, and there for the next one', async () => {
  const first = await get(FILM);
  assert.equal(first.status, 204);
  assert.equal(first.headers.get('x-watchly-cache'), '1');
  for (let i = 0; i < 3; i++) assert.equal(await name(await get(FILM)), 'Dune');
  assert.deepEqual(asked, ['https://' + FILM]);
  assert.deepEqual(Object.keys(rows()[0]), ['path', 'kind', 'name', 'size', 'at', 'seen', 'body']);
  assert.deepEqual([rows()[0].kind, rows()[0].name], ['Titles', 'Dune']);
  assert.equal(near.size, 1);
});

test('the "not kept" does not wait for the service', async () => {
  let let_go;
  service = () => new Promise((r) => { let_go = () => r(Response.json({ meta: { name: 'Dune' } })); });
  const later = [];
  const res = await cached(new Request('https://x/cache/' + FILM), env, { waitUntil: (p) => later.push(p) });
  assert.equal(res.status, 204);
  let_go();
  for (const p of later) await p;
  assert.equal(rows().length, 1);
});

test('a phone that cannot ask itself is given it in one go', async () => {
  assert.equal(await name(await get(FILM, { wait: true })), 'Dune');
  assert.equal(rows().length, 1);
});

test('old: answered at once with what there is, and new for the next one', async () => {
  await get(FILM);
  age(DAY);
  service = () => new Response('slow down', { status: 429 });
  assert.equal(await name(await get(FILM)), 'Dune');
  service = () => Response.json({ meta: { name: 'Dune: Part One' } });
  assert.equal(await name(await get(FILM)), 'Dune');
  assert.equal(await name(await get(FILM)), 'Dune: Part One');
  assert.equal(asked.length, 3);
});

test('a refusal, an error page and a missing title are not kept', async () => {
  const wait = true;
  service = () => new Response('slow down', { status: 429 });
  assert.equal((await get(FILM, { wait })).status, 502);
  service = () => new Response('<h1>Sorry</h1>');
  assert.equal((await get(FILM, { wait })).status, 502);
  service = () => { throw new Error('no answer'); };
  assert.equal((await get(FILM, { wait })).status, 502);
  service = () => new Response('', { status: 404 });
  const gone = await get(FILM, { wait });
  assert.equal(gone.status, 404);
  assert.equal(gone.headers.get('x-watchly-cache'), '1');
  assert.equal(rows().length, 0);
});

test('with the database used up for the day, phones are told so and go on', async () => {
  env.TITLES.prepare = () => ({ bind: () => ({ run: async () => { throw new Error('limit'); }, first: async () => { throw new Error('limit'); } }) });
  assert.equal((await get(FILM)).status, 204);
  assert.equal(await name(await get(FILM, { wait: true })), 'Dune');
});

test('a search is passed on when it has to be, and never written down', async () => {
  const search = 'v3-cinemeta.strem.io/catalog/movie/top/search=dune.json';
  assert.equal((await get(search)).status, 204);
  assert.equal(asked.length, 0);
  assert.equal((await get(search, { wait: true })).status, 200);
  assert.equal(rows().length + near.size, 0);
});

test('pictures come through, and only pictures', async () => {
  service = () => new Response('x', { headers: { 'content-type': 'image/webp' } });
  const res = await get('images.metahub.space/poster/medium/tt1160419/img');
  assert.equal(res.headers.get('content-type'), 'image/webp');
  assert.equal(rows().length, 0);
  service = () => new Response('<script>', { headers: { 'content-type': 'text/html' } });
  assert.equal((await get('images.metahub.space/poster/medium/tt1160419/img')).status, 502);
});

test('no other site, path or method', async () => {
  for (const bad of ['example.com/a.json', 'v3-cinemeta.strem.io/manifest.json', 'v3-cinemeta.strem.io.evil.com/meta/movie/tt1.json', 'images.metahub.space/poster/medium/tt1/img/x', 'images.metahub.space/poster/huge/tt1/img', '', 'https://' + FILM]) {
    const res = await get(bad);
    assert.equal(res.status, 400, bad);
    assert.equal(res.headers.get('x-watchly-cache'), '1', bad);
  }
  assert.equal((await get(FILM, { method: 'POST' })).status, 405);
  assert.equal(asked.length, 0);
});

test('what nobody asks for goes after 30 days, and asking keeps it', async () => {
  const other = FILM.replace('1160419', '0050083');
  await get(FILM);
  await get(other);
  age(20 * DAY);
  await get(FILM);
  const now = Date.now();
  await sweep(env, now + 9 * DAY);
  assert.equal(rows().length, 2);
  await sweep(env, now + 11 * DAY);
  assert.deepEqual(rows().map((r) => r.path), [FILM]);
});

test('the home rows are kept new, and the titles new in them fetched', async () => {
  const ROW = 'cinemeta-catalogs.strem.io/top/catalog/movie/top/genre=Action.json';
  const metas = [{ id: 'tt1160419', imdb_id: 'tt1160419', type: 'movie' }, { id: 'tt0050083', type: 'movie' }, { id: 'kitsu:1', type: 'series' }];
  service = (url) => Response.json(url.includes('/catalog/') ? { metas } : { meta: { name: 'Dune' } });
  await get(FILM);
  await get(ROW);
  // A page further down: its titles are left alone.
  metas.push({ id: 'tt0000009', type: 'movie' });
  await get(ROW.replace('Action', 'Action&skip=50'));
  asked = [];
  const run = async () => { const later = []; await stock(env, { waitUntil: (p) => later.push(p) }); for (const p of later) await p; };
  await run();
  assert.deepEqual(asked, ['https://' + FILM.replace('1160419', '0050083')]);
  await run();
  assert.equal(asked.length, 1);
  age(DAY);
  await run();
  assert.deepEqual(asked.slice(1), ['https://' + ROW]);
  await run();
  assert.match(asked.at(-1), /tt0000009/);
});

test('past the room there is, the longest unasked for goes', async () => {
  const put = db.prepare("INSERT INTO titles VALUES (?1, 'Titles', NULL, 100, ?2, ?2, '{}')");
  const now = Date.now();
  for (let i = 0; i < 8; i++) put.run('p' + i, now - i);
  await sweep(env, now, 500);
  assert.deepEqual(rows().map((r) => r.path), ['p0', 'p1', 'p2', 'p3', 'p4']);
});

test('TMDB is asked with the key it came with, which is not written down', async () => {
  service = () => Response.json({ name: 'Zoë' });
  await get(`api.tmdb.org/3/person/31?append_to_response=combined_credits&api_key=${KEY}`);
  assert.equal((await get(`api.tmdb.org/3/person/31?api_key=${KEY}&append_to_response=combined_credits`)).status, 200);
  assert.deepEqual(asked, [`https://api.tmdb.org/3/person/31?append_to_response=combined_credits&api_key=${KEY}`]);
  assert.equal(rows()[0].path, 'api.tmdb.org/3/person/31?append_to_response=combined_credits');
  assert.equal(rows()[0].size, Buffer.byteLength(rows()[0].body));
  assert.equal(JSON.stringify([rows(), [...near.keys()]]).includes(KEY), false);
});

test('every kind of thing a title page asks for is taken', async () => {
  const wait = true;
  const tmdb = ['find/tt1160419?external_source=imdb_id', 'movie/438631?append_to_response=credits,release_dates,recommendations,reviews,videos', 'tv/1399/season/3?language=pt-BR',
    'movie/11/external_ids', 'tv/1399/images?include_image_language=null', 'collection/10', 'trending/tv/week',
    'discover/tv?with_networks=213&sort_by=popularity.desc&include_adult=false&page=1&first_air_date.gte=1990-01-01&vote_average.gte=7'];
  for (const p of tmdb) assert.equal((await get(`api.tmdb.org/3/${p}${p.includes('?') ? '&' : '?'}api_key=${KEY}`, { wait })).status, 200, p);
  for (const p of ['api.tiffara.com/titles/tt1160419/parentsGuide', 'api.tvmaze.com/lookup/shows?imdb=tt0388629', 'api.tvmaze.com/shows/1505/episodes',
    'en.wikipedia.org/w/api.php?action=query&format=json&redirects=1&prop=pageimages%7Cdescription&pithumbsize=250&titles=Zo%C3%AB%20Kravitz']) assert.equal((await get(p, { wait })).status, 200, p);
  service = () => new Response('x', { headers: { 'content-type': 'image/jpeg' } });
  for (const p of ['image.tmdb.org/t/p/w500/d5NXSklXo0qyIYkgV94XAgMIckC.jpg', 'static.tvmaze.com/uploads/images/medium_landscape/2/5110.jpg',
    'thumb.wikimedia.org/wikipedia/commons/thumb/5/5c/Timoth%C3%A9e_%28cropped%29.jpg/250px-Timoth%C3%A9e_%28cropped%29.jpg?utm_source=x']) assert.equal((await get(p)).status, 200, p);
});

test('nothing personal of TMDB, nor any other page of Wikipedia', async () => {
  for (const bad of ['api.tmdb.org/3/person/31', `api.tmdb.org/3/account?api_key=${KEY}`, `api.tmdb.org/3/search/person?query=x&api_key=${KEY}`, `api.tmdb.org/3/movie/11?x=<b>&api_key=${KEY}`,
    'en.wikipedia.org/w/api.php?action=edit&titles=x', 'en.wikipedia.org/wiki/Dune', 'api.tvmaze.com/lookup/shows?imdb=x', 'api.tiffara.com/titles/tt1/parentsGuide?a=1']) assert.equal((await get(bad)).status, 400, bad);
  assert.equal(asked.length, 0);
});

test('the totals of a day, and what went wrong', async () => {
  const size = Buffer.byteLength(JSON.stringify({ meta: { name: 'Dune' } }));
  await get(FILM);
  await get(FILM);
  await get(FILM, { wait: true });
  service = () => new Response('slow down', { status: 429 });
  const other = FILM.replace('1160419', '0050083');
  await get(other, { wait: true });
  await get(other);
  service = () => new Response('12345', { headers: { 'content-type': 'image/webp', 'content-length': '5' } });
  await get('images.metahub.space/poster/medium/tt1160419/img');
  const [day] = db.prepare('SELECT * FROM traffic').all();
  assert.deepEqual({ ...day }, { day: new Date().toISOString().slice(0, 10), looks: 5, hits: 2, pictures: 1, got: size + 5, sent: 2 * size + 5 });
  assert.deepEqual(db.prepare('SELECT what, times FROM log').all().map((r) => ({ ...r })), [{ what: 'v3-cinemeta.strem.io answered 429', times: 2 }]);
});

test('past its share of the day it tells the apps to stop, and the next day goes on', async (t) => {
  // Its own day: what a server has counted outlives a test.
  t.mock.timers.enable({ apis: ['Date'], now: Date.UTC(2031, 0, 1, 12) });
  env.SHARE = 3;
  for (let i = 0; i < 3; i++) assert.notEqual((await get(FILM)).status, 429);
  const res = await get(FILM);
  assert.equal(res.status, 429);
  assert.equal(res.headers.get('x-watchly-cache'), null);
  assert.match(await res.text(), /1027/);
  assert.match(await show(), /share of the day/);
  t.mock.timers.setTime(Date.UTC(2031, 0, 2, 1));
  assert.equal((await get(FILM)).status, 200);
});

test('counting that fails is not felt', async () => {
  db.exec('DROP TABLE traffic; DROP TABLE log');
  await get(FILM);
  assert.equal(await name(await get(FILM)), 'Dune');
});

test('the page: password, what is stored, search, pages, clean-ups', async () => {
  assert.equal((await cachePage(new Request('https://x/stats/cache'), env)).status, 401);
  assert.match(await show(), /Nothing here/);
  await get(FILM);
  service = () => Response.json({ id: 1 });
  await get(`api.tmdb.org/3/discover/tv?with_networks=213&page=2&api_key=${KEY}`);
  await get('en.wikipedia.org/w/api.php?action=query&format=json&redirects=1&prop=pageimages%7Cdescription&pithumbsize=250&titles=Zo%C3%AB%20Kravitz');
  const first = await show();
  assert.match(first, /<b>1<\/b>titles stored/); assert.match(first, /<b>3<\/b>answers stored/);
  assert.match(first, /<td>Dune<small>/); assert.doesNotMatch(first, /Zoë/);
  const all = await show('?kind=All');
  assert.match(all, /Zoë Kravitz/); assert.match(all, /networks 213/); assert.equal(all.includes(KEY), false);
  assert.match(await show('?q=TT1160419'), /<td>Dune<small>/); assert.match(await show('?q=dUNe'), /<td>Dune<small>/);
  assert.match(await show('?q=nothing'), /Nothing here/);
  assert.doesNotMatch(await show('?kind=' + encodeURIComponent('"><script>') + '&q=' + encodeURIComponent('"><script>')), /<script>/);
  db.prepare("INSERT INTO titles VALUES ('v3-cinemeta.strem.io/meta/movie/%zz.json', 'Titles', NULL, 1, 1, 1, '{}')").run();
  assert.match(await show(), /%zz/);
  const put = db.prepare("INSERT INTO titles VALUES (?1, 'Titles', ?1, 1, ?2, ?2, '{}')");
  for (let i = 0; i < 60; i++) put.run('film ' + i + 'x', i + 2);
  assert.match(await show('?q=x'), /Page 1 of 2/); assert.match(await show('?q=x&page=2'), /film 9x/);
  await sweep(env);
  assert.match(await show(), /Cleaned up: answers unused for 30 days<td>61/);
  env.TITLES.batch = async () => { throw new Error('limit'); };
  assert.match(await show(), /did not answer/);
});
