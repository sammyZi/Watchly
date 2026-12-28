// How many devices use Watchly, by app, version and country. Each app says hello once a day; this adds
// one to a total. There is no row per device: no id, no address and nothing about what is watched is kept.
//
//   POST /ping   {"app":"phone","v":"2.5.0","month":true,"first":false}
//   GET  /stats  the totals, behind the STATS_KEY password (any user name)
//   GET  /stats/cache  what the title cache holds, behind the same one: cachepage.js

const APPS = { phone: 'Android phone', tv: 'Android TV', lg: 'LG TV', samsung: 'Samsung TV', windows: 'Windows', mac: 'Mac', linux: 'Linux' };

const ADD = `INSERT INTO counts (day, app, version, country, devices, month, new) VALUES (?1, ?2, ?3, ?4, 1, ?5, ?6)
ON CONFLICT DO UPDATE SET devices = devices + 1, month = month + ?5, new = new + ?6`;

// ponytail: anyone can post a made-up ping, as with any open-source app's counter. Add a rate limit if the numbers ever look wrong.
export async function ping(req, env) {
  if (req.method !== 'POST' || !(Number(req.headers.get('content-length') ?? NaN) <= 500)) return new Response('Bad ping', { status: 400 });
  const { app, v, month, first } = await req.json().catch(() => null) ?? {};
  if (!Object.hasOwn(APPS, app) || typeof v !== 'string' || !/^\d{1,3}(\.\d{1,3}){1,2}$/.test(v)) return new Response('Bad ping', { status: 400 });
  // Cloudflare's own guess from the connection, used here and dropped: two letters are all that is stored.
  const country = /^[A-Z][A-Z0-9]$/.test(req.cf?.country ?? '') ? req.cf.country : 'XX';
  await env.DB.prepare(ADD).bind(today(), app, v, country, month === true ? 1 : 0, first === true ? 1 : 0).run();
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

export async function stats(req, env) {
  const no = await locked(req, env);
  if (no) return no;

  const params = new URL(req.url).searchParams;
  const only = Object.fromEntries(['app', 'version', 'country'].map((k) => [k, params.get(k) ?? '']));
  const picked = "(?1 = '' OR app = ?1) AND (?2 = '' OR version = ?2) AND (?3 = '' OR country = ?3)";
  const ask = (sql) => env.DB.prepare(sql).bind(only.app, only.version, only.country);
  const day = today(), month = day.slice(0, 7);
  const [days, months, now] = (await env.DB.batch([
    ask(`SELECT day, SUM(devices) devices, SUM(new) new FROM counts WHERE day > date('${day}', '-30 days') AND ${picked} GROUP BY day`),
    ask(`SELECT substr(day, 1, 7) name, SUM(month) month, SUM(new) new FROM counts WHERE ${picked} GROUP BY name ORDER BY name DESC`),
    ask(`SELECT app, version, country, SUM(CASE WHEN day = '${day}' THEN devices ELSE 0 END) today, SUM(month) month, SUM(new) new
         FROM counts WHERE day >= '${month}-01' AND ${picked} GROUP BY app, version, country`),
  ])).map((r) => r.results);
  return html(page(day, only, days, months, now));
}

/** Only the pages' own script runs: it alone has the word made up for this answer. */
export function html(text) {
  const word = crypto.randomUUID();
  return new Response(text.replace('<script>', `<script nonce="${word}">`), { headers: { 'content-type': 'text/html; charset=utf-8', 'cache-control': 'no-store', 'content-security-policy': `default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; connect-src 'self'; script-src 'nonce-${word}'`, 'referrer-policy': 'no-referrer',
  } });
}

/** A filter, search or page changes what is shown where it is, without the page loading anew and jumping to its top. Without it the links still work. */
const SCRIPT = `let last = 0;
async function go(to, push, top) {
  // By path: with the password in the address bar, a whole address is refused.
  const { pathname, search } = new URL(to, location.href), url = pathname + search;
  const mine = ++last, main = document.querySelector('main');
  main.classList.add('busy');
  try {
    const res = await fetch(location.origin + url), next = new DOMParser().parseFromString(await res.text(), 'text/html');
    if (mine !== last) return;
    if (!res.ok || !next.querySelector('main')) throw 0;
    if (push) history.pushState(null, '', url);
    main.replaceWith(next.querySelector('main'));
    document.title = next.title;
    if (top) scrollTo(0, 0);
    else document.querySelector('main .on:not(nav a)')?.focus({ preventScroll: true });
  } catch { if (mine === last) location.href = url; }
}
addEventListener('click', (e) => {
  const a = e.target.closest('a');
  if (!a || a.origin !== location.origin || e.button || e.ctrlKey || e.metaKey || e.shiftKey) return;
  e.preventDefault();
  go(a.href, true, a.closest('nav'));
});
addEventListener('submit', (e) => { e.preventDefault(); go(location.pathname + '?' + new URLSearchParams(new FormData(e.target)), true); });
addEventListener('popstate', () => go(location.href));`;

/** UTC, as the apps count their days. */
const today = () => new Date().toISOString().slice(0, 10);
const sha = async (s) => [...new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(s)))].join();
const atobSafe = (s) => { try { return atob(s); } catch { return ''; } };
export const sum = (rows, key) => rows.reduce((n, r) => n + r[key], 0);
export const esc = (s) => String(s).replace(/[&<>"]/g, (c) => `&#${c.charCodeAt(0)};`);
export const num = (n) => n.toLocaleString('en');

function countryName(code) {
  if (code === 'XX' || code === 'T1') return code === 'T1' ? 'Tor network' : 'Unknown';
  try { return new Intl.DisplayNames('en', { type: 'region' }).of(code); } catch { return code; }
}
const NAMES = { app: (k) => APPS[k] ?? k, version: (k) => k, country: countryName };

const card = (n, words) => `<div class=c><b>${num(n)}</b>${words}</div>`;

/** The top of both pages, with [here] the one of the two that is open. */
export const head = (title, here) => `<!doctype html><html lang=en><meta charset=utf-8><meta name=viewport content="width=device-width,initial-scale=1"><title>${title}</title>
<style>*{box-sizing:border-box}body{margin:0 auto;max-width:1000px;padding:24px 18px 60px;background:#0a0a0a;color:#fff;font:15px/1.5 system-ui,sans-serif}h1{font-size:24px;margin:0}h2{font-size:16px;margin:0 0 8px}p{color:#b3b3b3;margin:4px 0 18px}a{color:#fff}
.cards,.grid{display:grid;gap:12px;grid-template-columns:repeat(auto-fit,minmax(150px,1fr))}.grid{grid-template-columns:repeat(auto-fit,minmax(290px,1fr));margin-top:12px}.c,section{background:#181818;border-radius:16px;padding:16px;color:#b3b3b3}.c b{display:block;color:#fff;font-size:30px;line-height:1.2}section h2{color:#fff}
.bars{display:flex;align-items:flex-end;gap:3px;height:130px}.bars i{flex:1;min-height:2px;border-radius:3px 3px 0 0;background:#e50914}.ends{display:flex;justify-content:space-between;font-size:13px;margin-top:6px}
table{width:100%;border-collapse:collapse}th,td{text-align:right;padding:6px 0 6px 10px;border-top:1px solid #333;color:#fff;font-variant-numeric:tabular-nums}th{color:#b3b3b3;font-weight:400;font-size:13px;border:0}th:first-child,td:first-child{text-align:left;padding-left:0}.chip{display:inline-block;margin:0 8px 14px 0;padding:6px 14px;border-radius:99px;background:#e50914;text-decoration:none}
nav{display:flex;gap:8px;margin:0 0 18px}nav a{padding:6px 16px;border-radius:99px;background:#181818;color:#b3b3b3;text-decoration:none}nav .on{background:#fff;color:#000}
main.busy{opacity:.55;transition:opacity .2s .15s}</style><script>${SCRIPT}</script>
<main><nav>${[['users', '/stats', 'Users'], ['cache', '/stats/cache', 'Title cache']].map(([id, to, words]) => `<a href="${to}"${id === here ? ' class=on' : ''}>${words}</a>`).join('')}</nav>
`;

function page(day, only, days, months, now) {
  const link = (change) => '/stats?' + new URLSearchParams(Object.entries({ ...only, ...change }).filter(([, v]) => v));
  const byDay = Object.fromEntries(days.map((d) => [d.day, d]));
  const last30 = Array.from({ length: 30 }, (_, i) => new Date(Date.parse(day) - (29 - i) * 864e5).toISOString().slice(0, 10)).map((d) => byDay[d] ?? { day: d, devices: 0, new: 0 });
  const top = Math.max(1, ...last30.map((d) => d.devices));

  const table = (title, key) => {
    const groups = Object.values(now.reduce((all, r) => {
      const g = all['=' + r[key]] ??= { name: r[key], today: 0, month: 0, new: 0 };
      g.today += r.today; g.month += r.month; g.new += r.new;
      return all;
    }, {})).sort((a, b) => b.month - a.month);
    return `<section><h2>${title}</h2><table><tr><th><th>Today<th>Monthly unique<th>New</tr>${groups.map((g) =>
      `<tr><td><a href="${esc(link({ [key]: g.name }))}">${esc(NAMES[key](g.name))}</a><td>${num(g.today)}<td>${num(g.month)}<td>${num(g.new)}</tr>`).join('') || '<tr><td colspan=4>Nothing yet</tr>'}</table></section>`;
  };
  const chips = Object.entries(only).filter(([, v]) => v).map(([k, v]) => `<a class=chip href="${esc(link({ [k]: '' }))}">${esc(NAMES[k](v))} ×</a>`).join('');

  return `${head('Watchly stats', 'users')}<h1>Watchly stats</h1><p>A user is one device, counted once a day and once a month. Days are UTC. Choose a name to see only that.</p>${chips}
<div class=cards>${card(last30[29].devices, 'today so far')}${card(last30[28].devices, 'yesterday')}${card(sum(now, 'month'), 'unique users this month')}${card(sum(now, 'new'), 'new installs this month')}</div>
<div class=grid style="grid-template-columns:1fr"><section><h2>Devices a day, last 30 days</h2><div class=bars>${last30.map((d) => `<i style="height:${(d.devices / top * 100).toFixed(1)}%" title="${d.day}: ${num(d.devices)} devices, ${num(d.new)} new"></i>`).join('')}</div><div class=ends><span>${last30[0].day}</span><span>most: ${num(Math.max(...last30.map((d) => d.devices)))}</span><span>today</span></div></section></div>
<div class=grid>${table('Countries', 'country')}${table('Apps', 'app')}${table('Versions', 'version')}
<section><h2>Months</h2><table><tr><th>Month<th>Unique users<th>New</tr>${months.map((m) => `<tr><td>${m.name}<td>${num(m.month)}<td>${num(m.new)}</tr>`).join('') || '<tr><td colspan=3>Nothing yet</tr>'}</table></section></div></main></html>`;
}
