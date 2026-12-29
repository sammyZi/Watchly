// What a title's page shows, for the apps whose network won't have the services it comes from (Spare.kt); the rest ask
// those themselves, so a day's requests go to the few who need them. Some mobile networks, several in India, cut off TMDB by name (no cast, directors or
// networks), and the others limit by IP address, which on mobile data is a whole carrier's.
//
//   GET /cache/<host>/<path>
//
// What is kept is answered at once: from Cloudflare's cache near the phone, or the TITLES database. Past half a day old
// it is still answered at once, and fetched again behind it. What isn't kept is a 204 straight away, so the phone asks
// the service itself, while a copy is fetched here for the next one; a phone that can't sends x-watchly-wait, and is
// given it once it is here. Details nobody has asked for in 30 days are deleted (sweep, daily). Pictures are only in
// Cloudflare's cache, which drops the unasked for by itself: a few thousand would fill the free database. Who asked is
// never written down.

const DAY = 864e5;
const FRESH = DAY / 2;
/** Seconds an answer stays in Cloudflare's cache near the phones, sparing the database. */
const NEAR = 3600;
export const UNSEEN = 30 * DAY;
/** Calibration knobs, for the free plan's 2 MB a row and 500 MB in all: a day's growth has to fit above the second. */
const MOST_CHARS = 1_500_000;
export const MOST_BYTES = 350_000_000;
/** Of the free plan's 100,000 requests a day, the cache's: the rest are the watch parties' and the daily count's. */
export const SHARE = 60_000;
/** How often the day's totals are written down, at most: a write each request would use up the free plan's. */
const TALLY_MS = 10_000;

// Only what the apps ask for: this is no open proxy.
const PLAIN = [
  /^(v3-cinemeta\.strem\.io\/(meta|catalog)|cinemeta-catalogs\.strem\.io\/top\/catalog|anime-kitsu\.strem\.fun\/(meta|catalog))\/(movie|series)\/[\w%=&.,:!'()*~\/-]{1,200}\.json$/,
  /^api\.tiffara\.com\/titles\/tt\d{1,10}\/parentsGuide$/,
  /^api\.tvmaze\.com\/shows\/\d{1,8}\/episodes$/,
];
const TMDB = /^api\.tmdb\.org\/3\/(find\/tt\d{1,10}|(movie|tv)\/\d{1,9}(\/(external_ids|images|season\/\d{1,5}))?|(person|collection)\/\d{1,9}|discover\/(movie|tv)|trending\/(movie|tv)\/week)$/;
const PICTURES = [
  /^images\.metahub\.space\/(poster|background|logo)\/(small|medium|large)\/tt\d{1,10}\/img$/,
  /^episodes\.metahub\.space\/tt\d{1,10}\/\d{1,5}\/\d{1,5}\/w\d{2,4}\.jpg$/,
  /^image\.tmdb\.org\/t\/p\/(w\d{2,4}|h\d{2,4}|original)\/\w{1,60}\.(jpg|png|webp)$/,
  /^static\.tvmaze\.com\/uploads\/images\/\w{1,30}\/\d{1,6}\/\d{1,9}\.(jpg|png)$/,
  /^(upload|thumb)\.wikimedia\.org\/wikipedia\/(commons|en)\/thumb\/[^?#\s]{1,500}$/,
];

/** What an answer is, for the cache's page. The first that fits. */
export const KINDS = [
  ['Titles', /\/meta\//],
  ['Cast, studios and reviews', /^api\.tmdb\.org\/3\/(movie|tv)\/\d+(\?|$)/],
  ['Actors and directors', /\/3\/person\//],
  ['Networks and studios', /\/3\/discover\//],
  ['Episodes', /\/season\/|\/episodes$|\/lookup\/shows/],
  ['Film collections', /\/3\/collection\//],
  ['Shelves', /\/catalog\/|\/trending\//],
  ["Parents' guides", /\/parentsGuide$/],
  ['Cast photo links', /^en\.wikipedia/],
  ['IMDb number matches', /^/],
];

/** The address without the app's TMDB key or its order of words, which is what an answer is kept under; null for one not taken. */
function keyOf(path, params) {
  const word = (k, pattern) => pattern.test(params.get(k) ?? '');
  const only = (...names) => [...params.keys()].every((k) => names.includes(k));
  if (TMDB.test(path)) {
    if (!word('api_key', /^[0-9a-f]{32}$/)) return null;
    const rest = [...params].filter(([k]) => k !== 'api_key').sort(([a], [b]) => (a < b ? -1 : 1));
    if (rest.length > 12 || !rest.every(([k, v]) => /^[a-z_.]{1,40}$/.test(k) && /^[\w.,|-]{1,120}$/.test(v))) return null;
    return path + (rest.length ? '?' + new URLSearchParams(rest) : '');
  }
  if (path === 'api.tvmaze.com/lookup/shows') return only('imdb') && word('imdb', /^tt\d{1,10}$/) ? `${path}?imdb=${params.get('imdb')}` : null;
  if (path === 'en.wikipedia.org/w/api.php') {
    const asks = only('action', 'format', 'redirects', 'prop', 'pithumbsize', 'titles') && word('action', /^query$/) && word('prop', /^pageimages\|description$/) && word('titles', /^[^|]{1,100}$/);
    return asks ? path + '?' + params : null;
  }
  return PLAIN.some((p) => p.test(path)) && !params.size ? path : null;
}

export async function cached(req, env, ctx) {
  const url = new URL(req.url), params = url.searchParams;
  const path = url.pathname.slice('/cache/'.length);
  if (req.method !== 'GET') return new Response('GET only', { status: 405 });
  // Unmarked and by Cloudflare's own number for a day used up: the apps send us no more look-ups until midnight, UTC
  // (Spare.kt). Watch parties have a connection of their own there and go on.
  if (spent.day === today() && spent.asks >= (env.SHARE ?? SHARE)) return new Response('error code: 1027', { status: 429 });
  if (PICTURES.some((p) => p.test(path))) return picture(path, env, ctx);
  const key = keyOf(path, params);
  // Marked, so the app knows it is this one path and not all of us that is of no use.
  if (!key) return new Response('Not kept here', { status: 400, headers: { [MARK]: '1' } });
  // The app's own TMDB key goes along and is never written down.
  const from = params.has('api_key') ? key + (key.includes('?') ? '&' : '?') + 'api_key=' + params.get('api_key') : key;
  const wait = req.headers.has(WAIT);
  // Nor is what someone typed into Search.
  if (/\/[^/]*search=/.test(path)) return wait ? renew(env, ctx, null, from) : missing();

  const slot = 'https://near.watchly/' + key;
  const near = await caches.default.match(slot).catch(() => null);
  if (near) {
    count(env, ctx, { looks: 1, hits: 1, sent: Number(near.headers.get(SIZE)) });
    return near;
  }

  const now = Date.now();
  const kept = await env.TITLES.prepare('SELECT body, size, at, seen FROM titles WHERE path = ?1').bind(key).first().catch(() => null);
  if (kept) {
    const res = json(kept.body, kept.size);
    if (now - kept.at >= FRESH) ctx.waitUntil(renew(env, ctx, key, from));
    else ctx.waitUntil(caches.default.put(slot, res.clone()).catch(() => {}));
    // Once a day, not each time: a write each would use up the free plan's.
    if (now - kept.seen > DAY) ctx.waitUntil(env.TITLES.prepare('UPDATE titles SET seen = ?2 WHERE path = ?1').bind(key, now).run().catch(() => {}));
    count(env, ctx, { looks: 1, hits: 1, sent: kept.size });
    return res;
  }
  count(env, ctx, { looks: 1 });
  // ponytail: two phones after the same new title fetch it twice. A lock would cost every miss a write.
  const fetched = renew(env, ctx, key, from);
  if (!wait) {
    ctx.waitUntil(fetched);
    return missing();
  }
  const res = await fetched;
  count(env, ctx, { sent: Number(res.headers.get(SIZE)) });
  return res;
}

/** Fetched, and written down behind the answer; only passed on without a [key]. */
async function renew(env, ctx, key, from) {
  const host = from.split('/')[0];
  const res = await ask(from).catch(() => null);
  if (!res?.ok) {
    if (res?.status !== 404) count(env, ctx, { log: `${host} ${res ? 'answered ' + res.status : 'did not answer'}` });
    return answer(res);
  }
  const body = await res.text().catch(() => '');
  // A page of an error dressed as a 200 would be everyone's.
  if (!isJson(body)) {
    count(env, ctx, { log: `${host} answered with something else` });
    return answer(null);
  }
  const size = new TextEncoder().encode(body).length;
  count(env, ctx, { got: size });
  if (key && body.length <= MOST_CHARS) {
    const kind = KINDS.find(([, p]) => p.test(key))[0];
    ctx.waitUntil(env.TITLES.prepare(`INSERT INTO titles (path, kind, name, size, at, seen, body) VALUES (?1, ?2,
      coalesce(json_extract(?3, '$.meta.name'), json_extract(?3, '$.title'), json_extract(?3, '$.name'), json_extract(?3, '$.movie_results[0].title'), json_extract(?3, '$.tv_results[0].name')), ?4, ?5, ?5, ?3)
      ON CONFLICT (path) DO UPDATE SET body = excluded.body, name = excluded.name, size = excluded.size, at = excluded.at`)
      .bind(key, kind, body, size, Date.now()).run().catch(() => count(env, ctx, { log: 'An answer could not be stored' })));
  }
  return json(body, size);
}

const today = () => new Date().toISOString().slice(0, 10);
/** The cache's requests of the day, by every server, as of this one's last writing down. */
let spent = {};
/** This server's totals since they were last written down, and when that is due. */
let tally = null;
/** Adds [what] to the day's totals: once the requests of the next few seconds are in, in one write. Never in the way of an answer. */
function count(env, ctx, { log, ...what }) {
  tally ??= { due: 0, sums: { looks: 0, hits: 0, pictures: 0, got: 0, sent: 0 }, log: {} };
  for (const k in what) tally.sums[k] += what[k] || 0;
  if (log) tally.log[log] = (tally.log[log] ?? 0) + 1;
  // Overdue: the request that was to write them was cut short.
  if (Date.now() < tally.due) return;
  const wait = env.TALLY_MS ?? TALLY_MS;
  tally.due = Date.now() + wait * 2 + 1;
  ctx.waitUntil(new Promise((done) => setTimeout(done, wait)).then(async () => {
    if (!tally) return;
    const { sums, log } = tally, day = today();
    tally = null;
    const { asks } = await env.TITLES.prepare(`INSERT INTO traffic (day, looks, hits, pictures, got, sent) VALUES (?1, ?2, ?3, ?4, ?5, ?6)
      ON CONFLICT DO UPDATE SET looks = looks + ?2, hits = hits + ?3, pictures = pictures + ?4, got = got + ?5, sent = sent + ?6 RETURNING looks + pictures asks`)
      .bind(day, sums.looks, sums.hits, sums.pictures, sums.got, sums.sent).first();
    spent = { day, asks };
    if (asks >= (env.SHARE ?? SHARE)) await note(env, day, "The cache's share of the day's requests was used up", 1);
    for (const what in log) await note(env, day, what, log[what]);
  }).catch(() => {}));
}
const note = (env, day, what, times) => env.TITLES.prepare('INSERT INTO log VALUES (?1, ?2, ?3) ON CONFLICT DO UPDATE SET times = times + ?3').bind(day, what, times).run();

/**
 * Twice an hour: the home screens' rows are fetched anew, and the details of titles new in them, so that they are here
 * before anyone opens one. The rows are those the apps have asked for; not the pages further down a list, which are
 * thousands of titles. A few at a time: the free plan gives a run 10 ms of work and 50 requests.
 * ponytail: no cast or directors of theirs, which come as someone opens the title. TMDB wants a key, and none is kept here.
 */
export async function stock(env, ctx, now = Date.now()) {
  const rows = "(path GLOB 'cinemeta-catalogs.strem.io/top/catalog/*' OR path GLOB 'anime-kitsu.strem.fun/catalog/*') AND path NOT LIKE '%skip=%'";
  const { results: old } = await env.TITLES.prepare(`SELECT path FROM titles WHERE ${rows} AND at < ?1 ORDER BY at LIMIT 3`).bind(now - FRESH).all();
  const { results: missing } = await env.TITLES.prepare(`WITH listed AS (SELECT DISTINCT 'v3-cinemeta.strem.io/meta/' || json_extract(m.value, '$.type') || '/' || coalesce(json_extract(m.value, '$.imdb_id'), json_extract(m.value, '$.id')) || '.json' path
      FROM (SELECT body FROM titles WHERE ${rows}) s, json_each(s.body, '$.metas') m)
    SELECT path FROM listed WHERE path GLOB '*/tt*' AND NOT EXISTS (SELECT 1 FROM titles t WHERE t.path = listed.path) LIMIT ?1`).bind(10).all();
  for (const { path } of [...old, ...missing]) if (keyOf(path, new URLSearchParams())) await renew(env, ctx, path, path);
}

/** Daily: out goes what nobody has asked for in 30 days, and the longest unasked for past [MOST_BYTES]. */
export async function sweep(env, now = Date.now(), most = MOST_BYTES) {
  const old = await env.TITLES.prepare('DELETE FROM titles WHERE seen < ?1').bind(now - UNSEEN).run();
  const over = await env.TITLES.prepare('DELETE FROM titles WHERE path IN (SELECT path FROM (SELECT path, SUM(size) OVER (ORDER BY seen DESC, path) total FROM titles) WHERE total > ?1)').bind(most).run();
  const day = (t) => new Date(t).toISOString().slice(0, 10);
  await env.TITLES.prepare('DELETE FROM log WHERE day < ?1').bind(day(now - UNSEEN)).run();
  for (const [res, why] of [[old, 'unused for 30 days'], [over, 'to make room']]) if (res.meta.changes) await note(env, day(now), 'Cleaned up: answers ' + why, res.meta.changes);
}

/** Wikimedia's policy wants a name and where to find the people behind it. */
const WIKI = 'Watchly/2 (https://github.com/sammyZi/Watchly)';
/** Given up on before the phone gives up on us (10 s): a slow service is then not taken for us being down. */
const ask = (path, cf) => fetch('https://' + path, { headers: { 'user-agent': /^[^/]*\.wiki[pm]edia\.org\//.test(path) ? WIKI : 'WatchlyTV/2' }, cf, signal: AbortSignal.timeout(8000) });

async function picture(path, env, ctx) {
  const res = await ask(path, { cacheEverything: true, cacheTtlByStatus: { '200-299': 30 * DAY / 1000, 404: 3600 } }).catch(() => null);
  if (res?.ok && !/^image\/(webp|jpeg|png)/.test(res.headers.get('content-type') ?? '')) return answer(null);
  const size = res?.ok ? Number(res.headers.get('content-length')) : 0;
  count(env, ctx, { pictures: res?.ok ? 1 : 0, sent: size, got: res?.headers.get('cf-cache-status') === 'HIT' ? 0 : size });
  return answer(res, 'max-age=2592000');
}

/** By its ends: reading a long series' megabyte through would take most of the 10 ms a request gets. */
const isJson = (s) => /^\s*[{[]/.test(s.slice(0, 20)) && /[}\]]\s*$/.test(s.slice(-20));
const json = (body, size) => answer(new Response(body, { headers: { 'content-type': 'application/json', [SIZE]: String(size) } }));

/** [MARK] tells the app this is from here, a "there is none" (404) too, and not a page about the day's requests being used up. */
const MARK = 'x-watchly-cache', WAIT = 'x-watchly-wait', SIZE = 'x-watchly-size';
const missing = () => new Response(null, { status: 204, headers: { [MARK]: '1', 'cache-control': 'no-store' } });
function answer(res, keep = 'max-age=' + NEAR) {
  if (!res?.ok && res?.status !== 404) return new Response('The service did not answer', { status: 502, headers: { [MARK]: '1' } });
  const headers = { [MARK]: '1', [SIZE]: res.headers.get(SIZE) ?? '0', 'x-content-type-options': 'nosniff', 'content-type': res.ok ? res.headers.get('content-type') ?? 'application/json' : 'text/plain' };
  return new Response(res.ok ? res.body : null, { status: res.status, headers: { ...headers, 'cache-control': res.ok ? 'public, ' + keep : 'no-store' } });
}
