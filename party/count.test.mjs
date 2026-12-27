// node --test party/count.test.mjs
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { DatabaseSync } from 'node:sqlite';
import { readFileSync } from 'node:fs';
import { ping, stats } from './count.js';

/** Just enough of Cloudflare's D1 over Node's own SQLite. */
function d1() {
  const db = new DatabaseSync(':memory:');
  db.exec(readFileSync(new URL('./migrations/0001_counts.sql', import.meta.url), 'utf8'));
  const prepare = (sql) => ({ bind: (...a) => ({ run: async () => db.prepare(sql).run(...a), all: async () => ({ results: db.prepare(sql).all(...a) }) }) });
  return { prepare, batch: (all) => Promise.all(all.map((s) => s.all())), rows: () => db.prepare('SELECT * FROM counts').all() };
}
const hello = (body, country) => {
  const text = typeof body === 'string' ? body : JSON.stringify(body);
  return Object.assign(new Request('https://x/ping', { method: 'POST', body: text, headers: { 'content-length': String(text.length) } }), { cf: { country } });
};
const look = (key, query = '') => new Request('https://x/stats' + query, { headers: key ? { authorization: 'Basic ' + btoa('me:' + key) } : {} });

test('pings add up, and nothing else is kept', async () => {
  const env = { DB: d1() };
  await ping(hello({ app: 'phone', v: '2.6.0', month: true, first: true }, 'IN'), env);
  await ping(hello({ app: 'phone', v: '2.6.0', month: false, first: false }, 'IN'), env);
  await ping(hello({ app: 'tv', v: '2.6.0', month: true, first: false }, undefined), env);
  const rows = env.DB.rows();
  assert.deepEqual(rows.map((r) => [r.app, r.country, r.devices, r.month, r.new]), [['phone', 'IN', 2, 1, 1], ['tv', 'XX', 1, 1, 0]]);
  assert.deepEqual(Object.keys(rows[0]), ['day', 'app', 'version', 'country', 'devices', 'month', 'new']);
});

test('anything else is refused', async () => {
  const env = { DB: d1() };
  for (const bad of ['', 'null', '[]', '{', { app: 'constructor', v: '1.0.0' }, { app: 'phone', v: '<b>' }, { app: 'phone' }, { app: 'phone', v: '1.0.0', x: 'x'.repeat(600) }])
    assert.equal((await ping(hello(bad, 'IN'), env)).status, 400, JSON.stringify(bad));
  assert.equal((await ping(new Request('https://x/ping'), env)).status, 400);
  assert.equal(env.DB.rows().length, 0);
});

test('the page needs the password, and filters', async () => {
  const env = { DB: d1() };
  assert.equal((await stats(look('anything'), env)).status, 503);
  env.STATS_KEY = 'a:long one';
  for (const wrong of [undefined, 'no', 'a']) assert.equal((await stats(look(wrong), env)).status, 401);
  assert.match(await (await stats(look('a:long one'), env)).text(), /Nothing yet/);
  await ping(hello({ app: 'phone', v: '2.6.0', month: true, first: true }, 'IN'), env);
  await ping(hello({ app: 'windows', v: '2.6.0', month: true, first: true }, 'DE'), env);
  for (const app of ['lg', 'samsung']) assert.equal((await ping(hello({ app, v: '2.6.0' }, 'DE'), env)).headers.get('access-control-allow-origin'), '*');
  const all = await (await stats(look('a:long one'), env)).text();
  assert.match(all, /India/); assert.match(all, /Germany/); assert.match(all, /<b>2<\/b>unique users this month/);
  const one = await (await stats(look('a:long one', '?country=IN'), env)).text();
  assert.match(one, /<b>1<\/b>unique users this month/); assert.doesNotMatch(one, /Germany/);
  await ping(hello({ app: 'mac', v: '2.6.0', month: true, first: true }, 'JP'), env);
  const mac = await (await stats(look('a:long one', '?app=mac'), env)).text();
  assert.match(mac, /<b>1<\/b>unique users this month/); assert.match(mac, /Japan/);
  const odd = await (await stats(look('a:long one', '?version=' + encodeURIComponent('"><script>')), env)).text();
  assert.doesNotMatch(odd, /<script>/);
});

test('a device that comes back is one unique user of the month', async () => {
  const env = { DB: d1(), STATS_KEY: 'k' };
  const today = new Date().toISOString().slice(0, 10), add = (month, first) => ping(hello({ app: 'phone', v: '2.6.0', month, first }, 'IN'), env);
  await add(true, true); await add(false, false); await add(false, false); await add(true, false);
  const html = await (await stats(look('k'), env)).text();
  assert.match(html, /<b>2<\/b>unique users this month/);
  assert.ok(html.includes(`<tr><th>Month<th>Unique users<th>New</tr><tr><td>${today.slice(0, 7)}<td>2<td>1</tr>`));
  assert.match(html, /India<\/a><td>4<td>2<td>1/);
});
