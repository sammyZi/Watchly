// /stats/cache: what the title cache (cache.js) holds, how much of the free plan it uses, and what went wrong.
// Behind the same password as /stats. Nothing here says who asked for anything: that is never written down.

import { KINDS, MOST_BYTES, SHARE, UNSEEN } from './cache.js';
import { esc, head, html, locked, num, sum } from './count.js';

const DAY = 864e5, PAGE = 50;
/** The free plan's: a database's size, and requests a day. */
const PLAN_BYTES = 500_000_000, PLAN_ASKS = 100_000;

export async function cachePage(req, env) {
  const no = await locked(req, env);
  if (no) return no;
  const params = new URL(req.url).searchParams;
  const kind = params.get('kind') ?? KINDS[0][0], q = (params.get('q') ?? '').slice(0, 80);
  const page = Math.min(Math.max(parseInt(params.get('page')) || 1, 1), 1000);
  // None of these reads the answers themselves: they are megabytes, and the columns before them say it all.
  const which = "FROM titles WHERE (?1 = 'All' OR kind = ?1) AND (?2 = '' OR instr(lower(coalesce(name, '') || ' ' || path), lower(?2)) > 0)";
  const ask = (sql, ...a) => env.TITLES.prepare(sql).bind(...a);
  let all;
  try {
    all = await env.TITLES.batch([
      ask('SELECT kind, COUNT(*) n, SUM(size) size, MIN(seen) oldest FROM titles GROUP BY kind'),
      ask('SELECT * FROM traffic WHERE day > ?1 ORDER BY day DESC', new Date(Date.now() - 30 * DAY).toISOString().slice(0, 10)),
      ask('SELECT * FROM log ORDER BY day DESC, times DESC LIMIT 100'),
      ask(`SELECT COUNT(*) n ${which}`, kind, q),
      ask(`SELECT path, kind, name, size, at, seen ${which} ORDER BY at DESC, path LIMIT ${PAGE} OFFSET ?3`, kind, q, (page - 1) * PAGE),
    ]);
  } catch {
    return html(`${head('Watchly title cache', 'cache')}<h1>Title cache</h1><p>The database did not answer. The apps go on without it, asking the services themselves.</p></main></html>`);
  }
  const [kinds, days, log, [{ n: found }], rows] = all.map((r) => r.results);
  return html(draw({ kinds, days, log, found, rows, kind, q, page, disk: all[0].meta?.size_after }));
}

const bytes = (n) => n >= 1e9 ? (n / 1e9).toFixed(2) + ' GB' : n >= 1e6 ? (n / 1e6).toFixed(1) + ' MB' : n >= 1e3 ? Math.round(n / 1e3) + ' KB' : num(n ?? 0) + ' B';
const date = (ms) => new Date(ms).toISOString().slice(0, 10);
const ago = (ms) => { const m = Math.max(0, Math.round((Date.now() - ms) / 6e4)); return m < 60 ? m + ' min ago' : m < 1440 ? Math.round(m / 60) + ' h ago' : Math.round(m / 1440) + ' d ago'; };
const share = (part, whole) => whole ? Math.round(part / whole * 100) + '%' : '–';

const plain = (s) => { try { return decodeURIComponent(s); } catch { return s; } };

/** What a row is called: the answer's own name, or what its address says it is of. */
function called({ name, path }) {
  if (name) return name;
  const url = new URL('https://' + path), p = url.searchParams;
  if (p.has('titles')) return p.get('titles');
  const of = [...p].filter(([k]) => /^with_|^page$|_date\.|^external/.test(k)).map(([k, v]) => `${k.replace(/^with_/, '').replace(/_/g, ' ')} ${v}`).join(', ');
  return plain(url.pathname.replace(/^\/3\//, '').replace(/^\//, '').replace(/\.json$/, '')) + (of ? ': ' + of : '');
}

function draw({ kinds, days, log, found, rows, kind, q, page, disk }) {
  const stored = sum(kinds, 'size'), answers = sum(kinds, 'n'), titles = kinds.find((k) => k.kind === KINDS[0][0])?.n ?? 0;
  const now = days.find((d) => d.day === date(Date.now())) ?? { looks: 0, hits: 0, pictures: 0, got: 0, sent: 0 };
  const card = (n, words) => `<div class=c><b>${n}</b>${words}</div>`;
  const link = (change) => esc('/stats/cache?' + new URLSearchParams(Object.entries({ kind, q, ...change }).filter(([, v]) => v)));
  const bar = (part, whole) => `<div class=bar><i style="width:${Math.min(100, part / whole * 100).toFixed(1)}%"></i></div>`;
  const table = (title, heads, lines, note = '') => `<section class=t><h2>${title}</h2>${note}<table><tr>${heads.map((h) => '<th>' + h).join('')}</tr>${lines.map((l) => `<tr>${l.map((c) => '<td>' + c).join('')}</tr>`).join('') || `<tr><td colspan=${heads.length}>Nothing yet</tr>`}</table></section>`;
  const pages = Math.max(1, Math.ceil(found / PAGE)), used = disk ?? stored;
  const oldest = Math.min(...kinds.map((k) => k.oldest));

  return `${head('Watchly title cache', 'cache')}<style>.bar{height:10px;border-radius:9px;background:#333;margin:10px 0 6px;overflow:hidden}.bar i{display:block;height:100%;background:#e50914}.t{margin-top:12px;overflow-x:auto}.t p{margin:0 0 10px}small{display:block;color:#b3b3b3;overflow-wrap:anywhere}.kinds{display:flex;flex-wrap:wrap;gap:8px;margin:12px 0}.kinds a{margin:0;background:#2b2b2b;border:1px solid #444;font-size:14px}.kinds a:hover{background:#3a3a3a}.kinds .on,.kinds .on:hover{background:#e50914;border-color:#e50914}form{display:flex;gap:8px;margin:6px 0 4px}input{flex:1;min-width:0;padding:10px 14px;border:1px solid #333;border-radius:12px;background:#0a0a0a;color:#fff;font:inherit}button{padding:10px 18px;border:0;border-radius:12px;background:#fff;color:#000;font:inherit}.t td:not(:first-child),.t th{white-space:nowrap}.w td:first-child{min-width:170px}</style>
<h1>Title cache</h1><p>Details the apps look up here before asking the services. Days are UTC. Who asked is never recorded.</p>
<div class=cards>${card(num(titles), 'titles stored')}${card(num(answers), 'answers stored in all')}${card(bytes(now.got), 'in today, from the services')}${card(bytes(now.sent), 'out today, to the apps')}${card(num(now.looks), 'look-ups today')}${card(share(now.hits, now.looks), 'of them already stored')}</div>
<div class=grid><section><h2>Storage</h2>${bar(used, PLAN_BYTES)}${bytes(used)} of ${bytes(PLAN_BYTES)} used (${bytes(stored)} of it answers). Past ${bytes(MOST_BYTES)} of answers, the longest unused go.</section>
<section><h2>Requests today</h2>${bar(now.looks + now.pictures, SHARE)}${num(now.looks + now.pictures)} of the cache's own ${num(SHARE)} a day. The other ${num(PLAN_ASKS - SHARE)} are kept for watch parties and the user count: at its limit the cache rests until midnight UTC, and the apps ask the services themselves.</section>
<section><h2>How long it stays</h2>Fetched again after 12 hours, when next asked for. Deleted once nobody has asked for it in ${UNSEEN / DAY} days.${answers ? ` The next could go on ${date(oldest + UNSEEN)}.` : ''}</section></div>
${table('What is stored', ['Kind', 'Answers', 'Size', 'Share'], [...kinds].sort((a, b) => b.size - a.size).map((k) => [`<a href="${link({ kind: k.kind, q: '' })}">${esc(k.kind)}</a>`, num(k.n), bytes(k.size), share(k.size, stored)]))}
<section class="t w"><h2>Stored now: ${esc(kind)} (${num(found)})</h2><form><input type=hidden name=kind value="${esc(kind)}"><input name=q value="${esc(q)}" placeholder="Search by name or IMDb number" aria-label="Search what is stored"><button>Search</button></form>
<div class=kinds>${['All', ...KINDS.map(([k]) => k)].map((k) => `<a class="chip${k === kind ? ' on' : ''}" href="${link({ kind: k })}">${esc(k)}</a>`).join('')}</div>
<table><tr><th>Name<th>Size<th>Saved<th>Last asked for<th>Deleted on, if unused</tr>${rows.map((r) => `<tr><td>${esc(called(r))}<small>${esc(r.path.split('?')[0])}</small><td>${bytes(r.size)}<td>${ago(r.at)}<td>${date(r.seen)}<td>${date(r.seen + UNSEEN)}</tr>`).join('') || '<tr><td colspan=5>Nothing here</tr>'}</table>
<div class=ends><span>${page > 1 ? `<a href="${link({ page: page - 1 })}">Newer</a>` : ''}</span><span>Page ${num(page)} of ${num(pages)}</span><span>${page < pages ? `<a href="${link({ page: page + 1 })}">Older</a>` : ''}</span></div></section>
${table('Each day', ['Day', 'Look-ups', 'Already stored', 'Pictures', 'Data in', 'Data out'], days.map((d) => [d.day, num(d.looks), share(d.hits, d.looks), num(d.pictures), bytes(d.got), bytes(d.sent)]), '<p>Data out is before packing: less than that travels.</p>')}
${table('Log', ['Day', 'What happened', 'Times'], log.map((l) => [l.day, esc(l.what), num(l.times)]), '<p>Services that failed, and the daily clean-ups. Kept for 30 days.</p>')}</main></html>`;
}
