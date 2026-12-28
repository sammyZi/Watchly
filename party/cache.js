// What a title's page shows, asked for here before the services it comes from (Spare.kt): nearer, and there for phones
// that can't reach them. Some mobile networks, several in India, cut off TMDB by name (no cast, directors or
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
const UNSEEN = 30 * DAY;
/** Calibration knobs, for the free plan's 2 MB a row and 500 MB in all: a day's growth has to fit above the second. */
const MOST_CHARS = 1_500_000;
const MOST_BYTES = 350_000_000;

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
  if (PICTURES.some((p) => p.test(path))) return picture(path);
  const key = keyOf(path, params);
  // Marked, so the app knows it is this one path and not all of us that is of no use.
  if (!key) return new Response('Not kept here', { status: 400, headers: { [MARK]: '1' } });
  // The app's own TMDB key goes along and is never written down.
  const from = params.has('api_key') ? key + (key.includes('?') ? '&' : '?') + 'api_key=' + params.get('api_key') : key;
  // Nor is what someone typed into Search.
  if (/\/[^/]*search=/.test(path)) return req.headers.has(WAIT) ? answer(await ask(from).catch(() => null)) : missing();

  const slot = 'https://near.watchly/' + key;
  const near = await caches.default.match(slot).catch(() => null);
  if (near) return near;

  const now = Date.now();
  const kept = await env.TITLES.prepare('SELECT body, at, seen FROM titles WHERE path = ?1').bind(key).first().catch(() => null);
  if (kept) {
    const res = json(kept.body);
    if (now - kept.at >= FRESH) ctx.waitUntil(renew(env, key, from));
    else ctx.waitUntil(caches.default.put(slot, res.clone()).catch(() => {}));
    // Once a day, not each time: a write each would use up the free plan's.
    if (now - kept.seen > DAY) ctx.waitUntil(env.TITLES.prepare('UPDATE titles SET seen = ?2 WHERE path = ?1').bind(key, now).run().catch(() => {}));
    return res;
  }
  // ponytail: two phones after the same new title fetch it twice. A lock would cost every miss a write.
  if (req.headers.has(WAIT)) return renew(env, key, from, ctx);
  ctx.waitUntil(renew(env, key, from));
  return missing();
}

/** Fetched and written down, behind the answer when there is a [ctx] to do that in. */
async function renew(env, key, from, ctx) {
  const res = await ask(from).catch(() => null);
  if (!res?.ok) return answer(res);
  const body = await res.text();
  // A page of an error dressed as a 200 would be everyone's.
  if (!isJson(body)) return answer(null);
  if (body.length <= MOST_CHARS) {
    const written = env.TITLES.prepare(`INSERT INTO titles (path, body, size, at, seen) VALUES (?1, ?2, length(CAST(?2 AS BLOB)), ?3, ?3)
      ON CONFLICT (path) DO UPDATE SET body = excluded.body, size = excluded.size, at = excluded.at`).bind(key, body, Date.now()).run().catch(() => {});
    if (ctx) ctx.waitUntil(written);
    else await written;
  }
  return json(body);
}

/** Daily: out goes what nobody has asked for in 30 days, and the longest unasked for past [MOST_BYTES]. */
export async function sweep(env, now = Date.now(), most = MOST_BYTES) {
  await env.TITLES.prepare('DELETE FROM titles WHERE seen < ?1').bind(now - UNSEEN).run();
  await env.TITLES.prepare('DELETE FROM titles WHERE path IN (SELECT path FROM (SELECT path, SUM(size) OVER (ORDER BY seen DESC, path) total FROM titles) WHERE total > ?1)').bind(most).run();
}

/** Wikimedia's policy wants a name and where to find the people behind it. */
const WIKI = 'Watchly/2 (https://github.com/sammyZi/Watchly)';
/** Given up on before the phone gives up on us (10 s): a slow service is then not taken for us being down. */
const ask = (path, cf) => fetch('https://' + path, { headers: { 'user-agent': /^[^/]*\.wiki[pm]edia\.org\//.test(path) ? WIKI : 'WatchlyTV/2' }, cf, signal: AbortSignal.timeout(8000) });

async function picture(path) {
  const res = await ask(path, { cacheEverything: true, cacheTtlByStatus: { '200-299': 30 * DAY / 1000, 404: 3600 } }).catch(() => null);
  if (res?.ok && !/^image\/(webp|jpeg|png)/.test(res.headers.get('content-type') ?? '')) return answer(null);
  return answer(res, 'max-age=2592000');
}

/** By its ends: reading a long series' megabyte through would take most of the 10 ms a request gets. */
const isJson = (s) => /^\s*[{[]/.test(s.slice(0, 20)) && /[}\]]\s*$/.test(s.slice(-20));
const json = (body) => answer(new Response(body, { headers: { 'content-type': 'application/json' } }));

/** [MARK] tells the app this is from here, a "there is none" (404) too, and not a page about the day's requests being used up. */
const MARK = 'x-watchly-cache', WAIT = 'x-watchly-wait';
const missing = () => new Response(null, { status: 204, headers: { [MARK]: '1', 'cache-control': 'no-store' } });
function answer(res, keep = 'max-age=' + NEAR) {
  if (!res?.ok && res?.status !== 404) return new Response('The service did not answer', { status: 502, headers: { [MARK]: '1' } });
  const headers = { [MARK]: '1', 'x-content-type-options': 'nosniff', 'content-type': res.ok ? res.headers.get('content-type') ?? 'application/json' : 'text/plain' };
  return new Response(res.ok ? res.body : null, { status: res.status, headers: { ...headers, 'cache-control': res.ok ? 'public, ' + keep : 'no-store' } });
}
