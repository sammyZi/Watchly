// node --test party/cache.test.mjs
import { test, beforeEach } from 'node:test';
import assert from 'node:assert/strict';
import { DatabaseSync } from 'node:sqlite';
import { readFileSync } from 'node:fs';
import { cached, sweep } from './cache.js';

const DAY = 864e5;
const FILM = 'v3-cinemeta.strem.io/meta/movie/tt1160419.json';
const KEY = '0123456789abcdef0123456789abcdef';
let db, env, asked, service, near;

beforeEach(() => {
  db = new DatabaseSync(':memory:');
  db.exec(readFileSync(new URL('./migrations-titles/0001_titles.sql', import.meta.url), 'utf8'));
  // Just enough of Cloudflare's D1 over Node's own SQLite, and of its cache over a Map.
  env = { TITLES: { prepare: (sql) => ({ bind: (...a) => ({ run: async () => db.prepare(sql).run(...a), first: async () => db.prepare(sql).get(...a) ?? null }) }) } };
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
  await Promise.all(later);
  return res;
}
const name = async (res) => (await res.json()).meta.name;

test('not kept: said so at once, and there for the next one', async () => {
  const first = await get(FILM);
  assert.equal(first.status, 204);
  assert.equal(first.headers.get('x-watchly-cache'), '1');
  for (let i = 0; i < 3; i++) assert.equal(await name(await get(FILM)), 'Dune');
  assert.deepEqual(asked, ['https://' + FILM]);
  assert.deepEqual(Object.keys(rows()[0]), ['path', 'body', 'size', 'at', 'seen']);
  assert.equal(near.size, 1);
});

test('the "not kept" does not wait for the service', async () => {
  let let_go;
  service = () => new Promise((r) => { let_go = () => r(Response.json({ meta: { name: 'Dune' } })); });
  const later = [];
  const res = await cached(new Request('https://x/cache/' + FILM), env, { waitUntil: (p) => later.push(p) });
  assert.equal(res.status, 204);
  let_go();
  await Promise.all(later);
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

test('past the room there is, the longest unasked for goes', async () => {
  const put = db.prepare("INSERT INTO titles VALUES (?1, '{}', 100, ?2, ?2)");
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
