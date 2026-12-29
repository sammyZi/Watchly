// How many devices use Watchly, by app, version and country. Each app says hello once a day; this adds
// one to a total for the day and one for the hour. There is no row per device: no id, no address and
// nothing about what is watched is kept.
//
//   POST /ping   {"app":"phone","v":"2.5.0","month":true,"first":false}
//   GET  /stats  the totals, behind the STATS_KEY password (any user name): statspage.js
//   GET  /stats/cache  what the title cache holds, behind the same one: cachepage.js

export const APPS = { phone: 'Android phone', tv: 'Android TV', lg: 'LG TV', samsung: 'Samsung TV', windows: 'Windows', mac: 'Mac', linux: 'Linux' };

const ADD = `INSERT INTO counts (day, app, version, country, devices, month, new) VALUES (?1, ?2, ?3, ?4, 1, ?5, ?6)
ON CONFLICT DO UPDATE SET devices = devices + 1, month = month + ?5, new = new + ?6`;
const ADD_HOUR = `INSERT INTO hours (day, hour, app, version, country, devices, new) VALUES (?1, ?2, ?3, ?4, ?5, 1, ?6)
ON CONFLICT DO UPDATE SET devices = devices + 1, new = new + ?6`;

// ponytail: anyone can post a made-up ping, as with any open-source app's counter. Add a rate limit if the numbers ever look wrong.
export async function ping(req, env) {
  if (req.method !== 'POST' || !(Number(req.headers.get('content-length') ?? NaN) <= 500)) return new Response('Bad ping', { status: 400 });
  const { app, v, month, first } = await req.json().catch(() => null) ?? {};
  if (!Object.hasOwn(APPS, app) || typeof v !== 'string' || !/^\d{1,3}(\.\d{1,3}){1,2}$/.test(v)) return new Response('Bad ping', { status: 400 });
  // Cloudflare's own guess from the connection, used here and dropped: two letters are all that is stored.
  const country = /^[A-Z][A-Z0-9]$/.test(req.cf?.country ?? '') ? req.cf.country : 'XX';
  const now = new Date().toISOString(), day = now.slice(0, 10), isNew = first === true ? 1 : 0;
  // Together, so the hours always add up to the day.
  await env.DB.batch([
    env.DB.prepare(ADD).bind(day, app, v, country, month === true ? 1 : 0, isNew),
    env.DB.prepare(ADD_HOUR).bind(day, Number(now.slice(11, 13)), app, v, country, isNew),
  ]);
  // The LG and Samsung apps are web pages: without this they can't tell that the ping arrived.
  return Response.json({ ok: true }, { headers: { 'access-control-allow-origin': '*' } });
}

/** What to answer someone without the password; null for someone with it. */
export async function locked(req, env) {
  if (!env.STATS_KEY) return new Response('Set the password first: npx wrangler secret put STATS_KEY', { status: 503 });
  const given = atobSafe(req.headers.get('authorization')?.match(/^Basic (.+)$/)?.[1] ?? '').split(':').slice(1).join(':');
  // Hashes, so how long the comparison takes says nothing about the password.
  if (await sha(given) !== await sha(env.STATS_KEY)) return new Response('Password needed', { status: 401, headers: { 'www-authenticate': 'Basic realm="Watchly stats"' } });
  return null;
}

const sha = async (s) => [...new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(s)))].join();
const atobSafe = (s) => { try { return atob(s); } catch { return ''; } };
