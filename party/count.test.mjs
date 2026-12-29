// node --test party/count.test.mjs
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { DatabaseSync } from 'node:sqlite';
import { readFileSync, readdirSync } from 'node:fs';
import { ping } from './count.js';
import { stats } from './statspage.js';

/** Just enough of Cloudflare's D1 over Node's own SQLite. */
function d1() {
  const db = new DatabaseSync(':memory:'), folder = new URL('./migrations/', import.meta.url);
  for (const f of readdirSync(folder).sort()) db.exec(readFileSync(new URL(f, folder), 'utf8'));
  const prepare = (sql) => ({ bind: (...a) => ({ all: async () => ({ results: db.prepare(sql).all(...a) }) }) });
  return { db, prepare, batch: (all) => Promise.all(all.map((s) => s.all())), rows: (table = 'counts') => db.prepare(`SELECT * FROM ${table}`).all() };
}
const hello = (body, country) => {
  const text = typeof body === 'string' ? body : JSON.stringify(body);
  return Object.assign(new Request('https://x/ping', { method: 'POST', body: text, headers: { 'content-length': String(text.length) } }), { cf: { country } });
};
const look = (key, query = '', timezone) => Object.assign(new Request('https://x/stats' + query, { headers: key ? { authorization: 'Basic ' + btoa('me:' + key) } : {} }), { cf: { timezone } });
const see = async (env, query, timezone) => (await stats(look('k', query, timezone), env)).text();

/** An env whose clock stands at [now], with these rows: [day, app, country, devices, month, new] and [day, hour, app, country, devices, new]. */
function at(t, now, counts, hours = []) {
  t.mock.timers.enable({ apis: ['Date'], now: Date.parse(now) });
  const DB = d1();
  for (const [day, app, country, ...n] of counts) DB.db.prepare('INSERT INTO counts VALUES (?, ?, \'2.6.0\', ?, ?, ?, ?)').run(day, app, country, ...n);
  for (const [day, hour, app, country, ...n] of hours) DB.db.prepare('INSERT INTO hours VALUES (?, ?, ?, \'2.6.0\', ?, ?, ?)').run(day, hour, app, country, ...n);
  return { DB, STATS_KEY: 'k' };
}
/** The number under a tile's title, and the words after it. */
const tile = (html, title) => html.match(new RegExp(`<span class=t>${title}</span><b>([^<]*)</b>(.*?)</(?:a|div)>`))?.slice(1).map((s) => s.replace(/<[^>]*>/g, ''));
const tips = (html) => [...html.split('<section class=wide>')[0].matchAll(/data-tip="([^"]*)"/g)].map((m) => m[1]);

test('pings add up by day and by hour, and nothing else is kept', async (t) => {
  const env = at(t, '2026-12-29T14:10:00Z', []);
  await ping(hello({ app: 'phone', v: '2.6.0', month: true, first: true }, 'IN'), env);
  await ping(hello({ app: 'phone', v: '2.6.0', month: false, first: false }, 'IN'), env);
  await ping(hello({ app: 'tv', v: '2.6.0', month: true, first: false }, undefined), env);
  const rows = env.DB.rows();
  assert.deepEqual(rows.map((r) => [r.app, r.country, r.devices, r.month, r.new]), [['phone', 'IN', 2, 1, 1], ['tv', 'XX', 1, 1, 0]]);
  assert.deepEqual(Object.keys(rows[0]), ['day', 'app', 'version', 'country', 'devices', 'month', 'new']);
  assert.deepEqual(env.DB.rows('hours').map((r) => Object.values(r)), [['2026-12-29', 14, 'phone', '2.6.0', 'IN', 2, 1], ['2026-12-29', 14, 'tv', '2.6.0', 'XX', 1, 0]]);
  assert.deepEqual(Object.keys(env.DB.rows('hours')[0]), ['day', 'hour', 'app', 'version', 'country', 'devices', 'new']);
});

test('anything else is refused', async () => {
  const env = { DB: d1() };
  for (const bad of ['', 'null', '[]', '{', { app: 'constructor', v: '1.0.0' }, { app: 'phone', v: '<b>' }, { app: 'phone' }, { app: 'phone', v: '1.0.0', x: 'x'.repeat(600) }])
    assert.equal((await ping(hello(bad, 'IN'), env)).status, 400, JSON.stringify(bad));
  assert.equal((await ping(new Request('https://x/ping'), env)).status, 400);
  assert.equal(env.DB.rows().length + env.DB.rows('hours').length, 0);
});

test('the page needs the password, and filters', async () => {
  const env = { DB: d1() };
  assert.equal((await stats(look('anything'), env)).status, 503);
  env.STATS_KEY = 'a:long one';
  for (const wrong of [undefined, 'no', 'a']) for (const q of ['', '?csv=1']) assert.equal((await stats(look(wrong, q), env)).status, 401);
  assert.match(await (await stats(look('a:long one'), env)).text(), /Nothing yet/);
  env.STATS_KEY = 'k';
  await ping(hello({ app: 'phone', v: '2.6.0', month: true, first: true }, 'IN'), env);
  await ping(hello({ app: 'windows', v: '2.6.0', month: true, first: true }, 'DE'), env);
  for (const app of ['lg', 'samsung']) assert.equal((await ping(hello({ app, v: '2.6.0' }, 'DE'), env)).headers.get('access-control-allow-origin'), '*');
  const all = await see(env);
  assert.match(all, /India/); assert.match(all, /Germany/); assert.equal(tile(all, 'Unique users')[0], '2');
  const one = await see(env, '?country=IN');
  assert.equal(tile(one, 'Unique users')[0], '1'); assert.doesNotMatch(one, /Germany/);
  assert.equal(tile(one, 'This hour')[0], '1');
  for (const odd of ['version', 'app', 'country', 'view', 'metric', 'range', 'from', 'to'])
    assert.doesNotMatch(await see(env, `?${odd}=` + encodeURIComponent('"><script>x')), /<script>x|"><script/, odd);
  for (const odd of ['?from=2026-02-31&to=2026-13-01', '?from=9999-01-01&to=9999-01-02', '?from=2026-12-30&to=2020-01-01', '?view=constructor&metric=__proto__', '?range=all&view=month'])
    assert.equal((await stats(look('k', odd), env)).status, 200, odd);
});

test('a device that comes back is one unique user of the month', async (t) => {
  const env = at(t, '2026-12-29T14:10:00Z', []), add = (month, first) => ping(hello({ app: 'phone', v: '2.6.0', month, first }, 'IN'), env);
  await add(true, true); await add(false, false); await add(false, false); await add(true, false);
  const html = await see(env, '?view=month');
  assert.equal(tile(html, 'Unique users')[0], '2');
  assert.match(html, /December 2026<\/a><td>2<td>1<td>1<\/tr>/);
  assert.match(html, /India<\/a><td>4<td>100%<td>1<td>2<\/tr>/);
});

test('averages leave today out, and are set against the days before', async (t) => {
  const env = at(t, '2026-12-29T14:10:00Z', [
    ...['16', '17', '18', '19', '20', '21', '22'].map((d) => [`2026-12-${d}`, 'phone', 'IN', 10, 1, 2]),
    ...['23', '24', '25', '26', '27', '28'].map((d) => [`2026-12-${d}`, 'phone', 'IN', 15, 1, 1]), ['2026-12-29', 'phone', 'IN', 3, 0, 1]]);
  const html = await see(env, '?range=7d');
  assert.deepEqual(tile(html, 'Users a day'), ['15', '▲ 50% vs the 7 days before']);
  assert.deepEqual(tile(html, 'New installs'), ['7', '▼ 50% vs the 7 days before']);
  assert.deepEqual(tile(html, 'Returning a day'), ['14', '▲ 75% vs the 7 days before']);
  assert.equal(tips(html).length, 7);
  assert.equal(tips(html)[0], 'Wed, 23 Dec 2026|15 users|10 users 7 days earlier');
  assert.equal(tips(html)[6], 'Tue, 29 Dec 2026, so far|3 users|10 users 7 days earlier');
  // Counting began on the 16th: those are not 14 days with nobody.
  const long = await see(env, '?range=30d');
  assert.equal(tips(long).length, 14);
  assert.deepEqual(tile(long, 'Users a day'), ['12', 'nothing earlier to compare']);
});

test('a day chosen shows its hours, in the time of whoever looks', async (t) => {
  const env = at(t, '2026-12-29T14:10:00Z', [['2026-12-27', 'phone', 'IN', 9, 9, 9], ['2026-12-28', 'phone', 'IN', 6, 0, 1], ['2026-12-29', 'phone', 'IN', 8, 0, 2]],
    [['2026-12-28', 0, 'phone', 'IN', 1, 0], ['2026-12-28', 13, 'phone', 'IN', 3, 1], ['2026-12-28', 20, 'phone', 'IN', 2, 0], ['2026-12-29', 13, 'phone', 'IN', 6, 2], ['2026-12-29', 14, 'phone', 'IN', 2, 0]]);
  const today = tips(await see(env, '?range=today', 'Asia/Kolkata'));
  assert.equal(today.length, 24);
  assert.equal(today[13], '6:30 PM – 7:30 PM|6 users|3 users the day before');
  assert.equal(today[14], '7:30 PM – 8:30 PM, so far|2 users|0 users the day before');
  assert.equal(today[15], '8:30 PM – 9:30 PM|Not counted|0 users the day before');
  // Six by 7:30 PM, and yesterday four by then: the hour going on is in neither.
  assert.deepEqual(tile(await see(env, '?range=today', 'Asia/Kolkata'), 'Users'), ['8', '▲ 50% vs yesterday by 7:30 PM']);
  assert.equal(tips(await see(env, '?from=2026-12-28&to=2026-12-28'))[13], '1 PM – 2 PM|3 users');
  assert.match(await see(env, '?from=2026-12-27&to=2026-12-27'), /No hours for this day/);
  const usual = await see(env, '?range=7d&view=hour');
  assert.ok(tips(usual).includes('1 PM – 2 PM|4.5 users a day'));
  assert.deepEqual(tile(usual, 'Busiest hour'), ['1 PM', '4.5 users a day']);
  // Monday, 8 PM in London is Tuesday, 1:30 AM in India.
  assert.match(await see(env, '?range=7d', 'Asia/Kolkata'), /data-tip="Tuesday, 1:30 AM\|2 users"/);
  assert.match(await see(env, '?range=7d', 'nowhere'), /data-tip="Monday, 8 PM\|2 users"/);
});

test('the CSV holds the days shown, and only what the filters let through', async (t) => {
  const env = at(t, '2026-12-29T14:10:00Z', [['2026-12-01', 'phone', 'IN', 9, 9, 9], ['2026-12-28', 'phone', 'IN', 6, 0, 1], ['2026-12-28', 'tv', 'DE', 2, 1, 0]]);
  const res = await stats(look('k', '?range=7d&app=tv&csv=1'), env);
  assert.match(res.headers.get('content-disposition'), /watchly-2026-12-23-to-2026-12-29\.csv/);
  assert.equal(await res.text(), 'day,app,version,country,users,new_installs,first_day_this_month\r\n2026-12-28,tv,2.6.0,DE,2,0,1\r\n');
});
