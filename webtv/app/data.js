// What the Android TV app knows, for the web: Cinemeta's lists, addons, sources, history, My List,
// profiles, settings, the Stremio account and new-episode alerts. Same endpoints, same rules.
'use strict';
const CINEMETA = 'https://v3-cinemeta.strem.io';
const TOP = 'https://cinemeta-catalogs.strem.io/top/catalog';
const ANIME = 'https://anime-kitsu.strem.fun/catalog/series/kitsu-anime-trending.json';
const ANIME_TOP = 'https://anime-kitsu.strem.fun/catalog/series/kitsu-anime-rating';
const ANIME_POPULAR = 'https://anime-kitsu.strem.fun/catalog/series/kitsu-anime-popular';
const IMG = 'https://images.metahub.space';
const SUBTITLES_DEFAULT = 'https://opensubtitles-v3.strem.io';
const STREMIO_API = 'https://api.strem.io/api/';
const ANIME_GENRE = 'Anime';
// Home's first shelf: TMDB's trending this week, not Cinemeta's all-time popular (Meta.kt's TRENDING_SHELF).
const TRENDING = 'tmdb:trending', TRENDING_TV = 'tmdb:trending:tv';
const GENRES = [ANIME_GENRE, 'Action', 'Adventure', 'Animation', 'Comedy', 'Crime', 'Documentary', 'Drama', 'Family', 'Fantasy',
  'History', 'Horror', 'Mystery', 'Romance', 'Sci-Fi', 'Sport', 'Thriller', 'War', 'Western'];
const SHELVES = [
  ['Trending Movies', 'movie'], ['Popular Series', 'series'], ['Anime', 'series', ANIME_GENRE], ['Sci-Fi', 'movie', 'Sci-Fi'],
  ['Thrillers', 'movie', 'Thriller'], ['Horror', 'movie', 'Horror'], ['Mystery', 'movie', 'Mystery'], ['Action', 'movie', 'Action'],
  ['Comedy', 'movie', 'Comedy'], ['Crime', 'movie', 'Crime'], ['Animation', 'movie', 'Animation'], ['Fantasy', 'movie', 'Fantasy'],
  ['Adventure', 'movie', 'Adventure'], ['Documentaries', 'movie', 'Documentary'], ['Drama Series', 'series', 'Drama'], ['Crime Series', 'series', 'Crime']
];
const KIDS_SHELVES = [['Family films', 'movie', 'Family'], ['Family series', 'series', 'Family'], ['Animation', 'movie', 'Animation']];
const ACCENTS = [['White', '#F5F5F5'], ['Crimson', ''], ['Ocean', '#1E88E5'], ['Violet', '#9C3FB8'], ['Emerald', '#43A047'], ['Amber', '#FF8F00'], ['Rose', '#E8336B']];
const LANGS = [['eng', 'English'], ['spa', 'Spanish'], ['por', 'Portuguese'], ['fre', 'French'], ['ger', 'German'], ['ita', 'Italian'], ['dut', 'Dutch'],
  ['rus', 'Russian'], ['pol', 'Polish'], ['tur', 'Turkish'], ['ara', 'Arabic'], ['heb', 'Hebrew'], ['hin', 'Hindi'], ['tam', 'Tamil'], ['tel', 'Telugu'],
  ['ind', 'Indonesian'], ['may', 'Malay'], ['tha', 'Thai'], ['vie', 'Vietnamese'], ['jpn', 'Japanese'], ['kor', 'Korean'], ['chi', 'Chinese'],
  ['gre', 'Greek'], ['rum', 'Romanian'], ['hun', 'Hungarian'], ['cze', 'Czech'], ['swe', 'Swedish'], ['nor', 'Norwegian'], ['dan', 'Danish'],
  ['fin', 'Finnish'], ['ukr', 'Ukrainian'], ['bul', 'Bulgarian'], ['hrv', 'Croatian'], ['srp', 'Serbian'], ['per', 'Persian'], ['ben', 'Bengali']];
const LANG_ALIASES = { pob: 'por', ptb: 'por', fra: 'fre', deu: 'ger', nld: 'dut', zho: 'chi', ell: 'gre', ron: 'rum', ces: 'cze', fas: 'per', msa: 'may', en: 'eng', es: 'spa', pt: 'por', fr: 'fre', de: 'ger', it: 'ita', ru: 'rus', ja: 'jpn', ko: 'kor', zh: 'chi', ar: 'ara', hi: 'hin', tr: 'tur', pl: 'pol', nl: 'dut',
  he: 'heb', el: 'gre', ro: 'rum', hu: 'hun', cs: 'cze', uk: 'ukr', bg: 'bul', hr: 'hrv', sr: 'srp', fa: 'per', vi: 'vie', th: 'tha', id: 'ind', ms: 'may', sv: 'swe', no: 'nor', da: 'dan', fi: 'fin', ta: 'tam', te: 'tel', bn: 'ben',
  scr: 'hrv', scc: 'srp', bs: 'bos' }; // the old codes of two, still in some files' tracks
function langCode(c) { c = String(c || '').toLowerCase(); return LANG_ALIASES[c] || c; }
function langName(c) { c = langCode(c); const l = LANGS.filter(x => x[0] === c)[0]; return l ? l[1] : c ? c.toUpperCase() : 'Unknown'; }
// Seen through, as in every app: what is left are the end credits.
const WATCHED_AT = 0.8;
const SUB_SIZES = { small: 20, normal: 26, large: 32, huge: 40 };
const SUB_EDGES = { outline: 'Outline', shadow: 'Shadow', none: 'No outline' };
const SUB_RAISES = { 0: 'Bottom', 6: 'A little higher', 12: 'Higher', 20: 'Highest' };
const SUB_FONTS = { '': 'Standard', serif: 'Serif' };

/* ---------- Art ---------- */
function isImdb(id) { return /^tt\d+/.test(id || ''); }
function posterOf(m) { return m.poster || (isImdb(m.id) ? IMG + '/poster/medium/' + m.id + '/img' : ''); }
function wideOf(m) { return m.background || (isImdb(m.id) ? IMG + '/background/medium/' + m.id + '/img' : '') || m.poster || ''; }
// A card's art at card size: metahub's medium is 1920x1080 (8 MB decoded) where a card shows 420px, and Home
// holds hundreds of cards — that sank a TV. Small is 480x270; TMDB's original or w1280 becomes w500.
function cardArt(url) {
  return String(url || '').replace(/(metahub\.space\/background\/)(medium|large)\//, '$1small/').replace(/(image\.tmdb\.org\/t\/p\/)(original|w1280|w780)\//, '$1w500/');
}
function logoOf(m) { return m.logo || (isImdb(m.id) ? IMG + '/logo/medium/' + m.id + '/img' : ''); }

/* ---------- Network with a memory: what came last time shows at once, offline included ---------- */
let online = true;
const memo = {}, askedAt = {};
// An addon's list can be of what came out in the last hour: kept as long as the rest, it looked as if it never changed (Meta.kt's RENEW_AFTER).
const RENEW = 20 * 60e3;
// [renew]: asked for again once it is that old; the rest after a day, in an app left open for days (Meta.kt).
function cached(url, ms, renew) {
  if (memo[url] && Date.now() - askedAt[url] < (renew || 864e5)) return memo[url];
  askedAt[url] = Date.now();
  const p = TV.getJSON(url, ms || 15000).then(r => {
    online = p.here = true;
    // Once a day each: written again at every start, they were megabytes for the TV to store before anything else.
    if (Date.now() - store.at('c.' + url) > (renew || 864e5)) store.set('c.' + url, { at: Date.now(), r: slim(r) });
    return r;
  }, e => {
    delete memo[url];
    const old = store.get('c.' + url, null);
    if (old) { online = false; return old.r; }
    throw e;
  });
  memo[url] = p;
  return p;
}
// A list as it is kept: without what no card shows. Every episode of its fifty series was four fifths of one.
const NOT_KEPT = ['videos', 'links', 'trailers', 'trailerStreams', 'popularities', 'affiliates', 'aliases'];
function slim(r) {
  if (!r || !Array.isArray(r.metas)) return r;
  return Object.assign({}, r, { metas: r.metas.map(m => {
    if (!m) return m;
    const out = Object.assign({}, m);
    NOT_KEPT.forEach(k => { delete out[k]; });
    return out;
  }) });
}
function peek(url) { const o = store.get('c.' + url, null); return o ? o.r : null; }
function metasOf(r) { return ((r && r.metas) || []).filter(m => m && m.id && m.name); }

/* ---------- Addons (the Stremio addon protocol) ---------- */
function addonBase(raw) {
  let s = String(raw || '').trim();
  if (/^stremio:\/\//i.test(s)) s = 'https://' + s.slice(10);
  if (s.indexOf('://') < 0) s = 'https://' + s;
  if (!/^https?:\/\//i.test(s)) return null;
  s = s.split('#')[0].replace(/\/+$/, '').replace(/\/manifest\.json$/, '').replace(/\/+$/, '');
  try { return new URL(s).host ? s : null; } catch (e) { return null; }
}
function host(url) { try { return new URL(url).host; } catch (e) { return '?'; } }
function toAddon(url, m, on) {
  if (!m || !m.name) return null;
  const types = m.types || [], prefixes = m.idPrefixes || null;
  const resources = (m.resources || []).map(r => typeof r === 'string' ? { name: r, types, idPrefixes: prefixes } : r && r.name ? { name: r.name, types: r.types || types, idPrefixes: r.idPrefixes || prefixes } : null).filter(Boolean);
  const catalogs = (m.catalogs || []).filter(c => c && c.type && c.id).map(c => {
    const extra = c.extra || [];
    return {
      type: c.type, id: c.id, name: c.name || c.id,
      required: extra.some(x => x.isRequired && x.name !== 'skip') || (c.extraRequired || []).length > 0,
      search: extra.some(x => x.name === 'search') || (c.extraSupported || []).indexOf('search') >= 0
    };
  });
  if (!resources.length && !catalogs.length) return null;
  // setup: its own page to set it up on, as it is now. It can carry the viewer's key, as url can.
  const hints = m.behaviorHints || {};
  return { url, name: m.name, on: on !== false, manifest: m, resources, catalogs, setup: hints.configurable || hints.configurationRequired ? url + '/configure' : null };
}
let addons = store.get('addons', []).map(a => toAddon(a.url, a.manifest, a.on)).filter(Boolean);
function saveAddons() { store.set('addons', addons.map(a => ({ url: a.url, on: a.on, manifest: a.manifest }))); }
function serving(resource, type, id) {
  return addons.filter(a => a.on && a.resources.some(r => r.name === resource && r.types.indexOf(type) >= 0 && (!r.idPrefixes || r.idPrefixes.some(p => id.indexOf(p) === 0))));
}
let settingUp = null; // the addon whose setup page was shown last, by its link
function addAddon(raw) {
  const base = addonBase(raw);
  if (!base) return Promise.reject(new Error('That isn’t an addon link'));
  return TV.getJSON(base + '/manifest.json', 15000).then(m => {
    const a = toAddon(base, m);
    if (!a) throw new Error('That link isn’t an addon');
    // Bare (no settings in its path) and it says it can't work so: nothing it could do here yet.
    if ((m.behaviorHints || {}).configurationRequired && new URL(base).pathname === '/') {
      throw Object.assign(new Error(a.name + ' has to be set up on its own page first. Add the link it gives you there.'), { setup: a.setup });
    }
    let at = addons.findIndex(x => x.url === base);
    // Back from its setup page with a new link: in the old one's place, not a second copy beside it.
    if (at < 0) {
      at = addons.findIndex(x => x.url === settingUp && host(x.url) === host(base) && x.manifest.id === m.id);
      if (at >= 0) settingUp = null; // kept until then: the phone may send its whole list, others first
    }
    if (at >= 0) { a.on = addons[at].on; addons[at] = a; } else addons.push(a);
    saveAddons();
    stremioAddonsLater();
    return a;
  }, e => { throw new Error(host(base) + ': ' + e.message); });
}
function addonOffers(a) {
  return a.resources.map(r => r.name === 'stream' ? 'streams' : r.name).concat(a.catalogs.length ? ['catalogs'] : []).filter((x, j, all) => all.indexOf(x) === j).join(', ');
}
// Once per TV: OpenSubtitles through Stremio's addon, so subtitles work from the start.
if (!store.get('seeded', false)) addAddon(SUBTITLES_DEFAULT).then(() => store.set('seeded', true), () => {});
function addonShelves() {
  const out = [];
  addons.forEach(a => {
    if (!a.on || /cinemeta/.test(a.url)) return;
    a.catalogs.forEach(c => { if (!c.required) out.push({ key: 'addon:' + a.url + ':' + c.type + ':' + c.id, title: c.name + ' · ' + (c.type === 'movie' ? 'Movies' : c.type === 'series' ? 'Series' : c.type), url: a.url + '/catalog/' + c.type + '/' + enc(c.id) + '.json' }); });
  });
  return out;
}

/* ---------- Catalogues ---------- */
function shelfUrl(type, genre) {
  if (genre === ANIME_GENRE) return ANIME;
  return TOP + '/' + type + '/top' + (genre ? '/genre=' + enc(genre) : '') + '.json';
}
// Meta.kt toTitles: Cinemeta's and Kitsu's lists are kept by IMDb id only, so an anime opens as Cinemeta's
// series, seasons and all, with no Kitsu addon; one IMDb id once (Kitsu lists each season apart). Addons' own lists keep their ids.
function ofAddon(url) { return !!(url.indexOf(TOP) && url.indexOf(CINEMETA) && url.indexOf('https://anime-kitsu.strem.fun/')); }
function byImdb(url, metas) {
  if (ofAddon(url)) return metas;
  const seen = {};
  return metas.map(m => m.imdb_id && m.imdb_id !== m.id ? Object.assign({}, m, { id: m.imdb_id }) : m)
    .filter(m => isImdb(m.id) && m.poster && !seen[m.id] && (seen[m.id] = 1));
}
function catalog(url) {
  // No key, no answer: Cinemeta's popular list stands in, as on Android.
  if (/^tmdb:/.test(url)) return tmdbTrending(url).catch(() => (store.get('k.' + url.slice(5), null) || { v: [] }).v).then(l => l.length ? kidsOnly(l) : catalog(shelfUrl(url === TRENDING ? 'movie' : 'series')));
  if (/^server:/.test(url)) return serverCatalog(url).then(kidsOnly);
  return cached(url, 0, ofAddon(url) && RENEW).then(r => kidsOnly(byImdb(url, metasOf(r))));
}
function peekCatalog(url) {
  if (/^tmdb:/.test(url)) { const o = store.get('k.' + url.slice(5), null); return o ? kidsOnly(o.v) : null; }
  if (/^server:/.test(url)) return kidsOnly(peekServer(url) || []);
  const r = peek(url);
  return r ? kidsOnly(byImdb(url, metasOf(r))) : null;
}
// IMDb's best: read well down the popular list and rank that, as the TV app does.
function topRated(type, genre, all) {
  const pages = genre === ANIME_GENRE && type === 'series' ? [0, 1, 2, 3, 4].map(i => ANIME_TOP + '/skip=' + i * 20 + '.json')
    : [0, 1, 2, 3].map(i => TOP + '/' + type + '/top/' + (genre ? 'genre=' + enc(genre === ANIME_GENRE ? 'Animation' : genre) + '&' : '') + 'skip=' + i * 50 + '.json');
  return Promise.all(pages.map(u => cached(u).then(r => byImdb(u, metasOf(r)), () => []))).then(lists => {
    const seen = {};
    return [].concat.apply([], lists).filter(m => !seen[m.id] && (seen[m.id] = 1) && Number(m.imdbRating) > 0)
      .sort((a, b) => Number(b.imdbRating) - Number(a.imdbRating)).slice(0, all ? 200 : 15);
  }).then(kidsOnly);
}
function searchAll(q) {
  const lists = [cached(CINEMETA + '/catalog/movie/top/search=' + enc(q) + '.json'), cached(CINEMETA + '/catalog/series/top/search=' + enc(q) + '.json')];
  addons.forEach(a => {
    if (!a.on || /cinemeta/.test(a.url)) return;
    a.catalogs.forEach(c => { if (c.search) lists.push(cached(a.url + '/catalog/' + c.type + '/' + enc(c.id) + '/search=' + enc(q) + '.json')); });
  });
  // Meta.kt's rankSearch: an exact name first, the popular over the obscure, films and series alternating.
  return Promise.all(lists.map(p => p.then(metasOf, () => [])).concat([popularIds('movie'), popularIds('series')])).then(all => {
    const n = all.length;
    return kidsOnly(rankSearch(q, all[0], all[1], [].concat.apply([], all.slice(2, n - 2)), all[n - 2], all[n - 1]).slice(0, 60));
  });
}
// [old]: a page's, given the copy kept here from another day at once, however old, while the title is asked for again.
// One kept today is the answer. Without it (Upcoming) the title is asked for, once a day while the app is open.
function getMeta(type, id, old) {
  const tries = [];
  if (isImdb(id)) tries.push(CINEMETA);
  serving('meta', type, id).forEach(a => { if (!/cinemeta/.test(a.url)) tries.push(a.url); });
  // Saved before the Anime row went by IMDb id: Kitsu's own addon still knows it.
  if (/^kitsu:/.test(id)) tries.push('https://anime-kitsu.strem.fun');
  const urls = tries.map(base => base + '/meta/' + type + '/' + enc(id) + '.json'), typed = m => { m.type = m.type || type; seasonsFromOne(m.videos || []); return m; };
  if (old && !urls.some(u => memo[u] && memo[u].here && Date.now() - askedAt[u] < 864e5)) {
    const u = urls.filter(x => (peek(x) || {}).meta)[0], m = u && peek(u).meta;
    // A series kept from before its first episode is another page than the one it has now.
    if (m && (type !== 'series' || episodesOf(m).length)) {
      if (Date.now() - store.at('c.' + u) < 864e5) return Promise.resolve(typed(m));
      Promise.resolve(typed(m)).then(old);
    }
  }
  return urls.reduce((p, u) => p.then(m => m || cached(u).then(r => r.meta, () => null)), Promise.resolve(null))
    // Cinemeta lists some series it has nothing for (Air Crash Investigation is "{}"): then TMDB's, and what was found stays.
    .then(m => type !== 'series' || !isImdb(id) || (m && episodesOf(m).length) ? m
      : tmdbSeries(id).then(t => t ? Object.assign(t, m, { videos: t.videos }) : m, () => m))
    .then(m => { if (!m) throw new Error('No details for this title'); return typed(m); });
}
function episodesOf(m) {
  return (m.videos || []).filter(v => v.season != null && v.episode != null)
    .sort((a, b) => (a.season || 999) - (b.season || 999) || a.episode - b.episode);
}
// Cinemeta numbers some shows' seasons by year (Megastructures' 2004, MythBusters' 2003), where releases and addons count
// from 1: no source was ever found for them. Put right as a title comes in, in place; an addon's own ids are its own.
function seasonsFromOne(videos) {
  const years = videos.map(v => v.season).filter((s, i, all) => s > 0 && all.indexOf(s) === i).sort((a, b) => a - b);
  if (!years.length || years[0] < 1900 || !videos.every(v => /^tt\d+:\d+:\d+$/.test(v.id))) return;
  videos.forEach(v => { if (v.season) { v.season = years.indexOf(v.season) + 1; v.id = v.id.split(':')[0] + ':' + v.season + ':' + v.episode; } });
}

// Search.kt's parseEpisode: the episode a file is, by its own name before its folder's; null when neither says.
function epOfName(name) {
  const s = String(name || '');
  return PICK.parseEpisode(s.split(/[\\/]/).pop()) || PICK.parseEpisode(s);
}

/* ---------- Kids: family titles only ---------- */
let familyIds = null;
function kidsOn() { return !!(pstore.who && pstore.who.kids); }
function kidsOnly(list) {
  if (!kidsOn()) return list;
  // Not all that is animated (Kids.kt): much of it is for grown-ups.
  return list.filter(m => (m.genres || m.genre || []).indexOf('Family') >= 0 || (familyIds && familyIds[m.id]));
}
function loadFamily() {
  if (familyIds) return Promise.resolve();
  return Promise.all(['movie', 'series'].map(t => cached(shelfUrl(t, 'Family')).then(metasOf, () => []))).then(l => {
    familyIds = {};
    [].concat.apply([], l).forEach(m => { familyIds[m.id] = 1; });
  });
}

/* ---------- Sources: an addon's streams read as releases ---------- */
const SEEDS = /\u{1F464}\s*(\d+)/u, SIZE = /\u{1F4BE}\s*([\d.]+)\s*(TB|GB|MB|KB)/iu;
const UNIT = { tb: 1099511627776, gb: 1073741824, mb: 1048576, kb: 1024 };
function quality(s) {
  if (/2160p|\buhd\b|\b4k\b/i.test(s)) return '4K';
  if (/1080p/i.test(s)) return '1080p';
  if (/720p/i.test(s)) return '720p';
  if (/\bcam\b|\bhdts\b|\btelesync\b/i.test(s)) return 'CAM';
  return null;
}
function scopeOf(s) {
  if (/\bs\d{1,2}\s?e\d{1,2}\s*[-–]\s*e?\d{1,2}\b/i.test(s)) return 'Season pack';
  // "Show S2 [29]" is one episode of an anime, not the pack its season suggests.
  if (/\bs\d{1,2}\s?e\d{1,4}(?:v\d)?\b|\b\d{1,2}x\d{2}\b/i.test(s) || PICK.parseAbsolute(s) != null) return 'Episode';
  const span = /\bs(\d{1,2})\s*[-–]\s*s?(\d{1,2})\b/i.exec(s);
  if (/\bseasons?\s*\d{1,2}\s*[-–]\s*\d{1,2}\b|\ball seasons\b|\bcomplete series\b/i.test(s) || (span && Number(span[1]) !== Number(span[2]))) return 'Complete series';
  return /\bs\d{1,2}\b|\bseason\s*\d{1,2}\b/i.test(s) ? 'Season pack' : 'Episode';
}
function health(seeds) { return seeds >= 100 ? ['Fast', 'good'] : seeds >= 20 ? ['Good', 'good'] : seeds >= 1 ? ['Weak', 'warn'] : ['No seeds', 'danger']; }
function toHits(streams, type, addon) {
  return (streams || []).map(s => {
    if (!s) return null;
    const hash = /^[0-9a-f]{40}$/i.test(s.infoHash || '') ? s.infoHash.toLowerCase() : null;
    const url = s.url && /^https?:/i.test(s.url) ? s.url : null;
    const outside = s.ytId ? 'https://www.youtube.com/watch?v=' + s.ytId : s.externalUrl;
    if (!hash && !url && !outside) return null;
    const hints = s.behaviorHints || {};
    const text = s.title || s.description || '';
    const label = String(s.name || '').replace(/\n/g, ' ').trim();
    const first = text.split('\n')[0].trim();
    const name = hints.filename || first || label;
    if (!name) return null;
    const release = first && first !== name && scopeOf(first) !== 'Episode' ? first : name;
    const sm = SIZE.exec(text), seeds = SEEDS.exec(text);
    return {
      id: hash || url || outside, name, release, label, stream: s, addon: addon.name, type,
      size: hints.videoSize || (sm ? Math.round(parseFloat(sm[1]) * UNIT[sm[2].toLowerCase()]) : 0),
      seeders: seeds ? Number(seeds[1]) : 0,
      quality: quality(name) || quality(label + ' ' + text),
      scope: scopeOf(release), direct: !hash && !!url, external: !hash && !url, text: label + ' ' + text,
      group: hints.bingeGroup || null // the addon's mark for releases that follow on, episode to episode
    };
  }).filter(Boolean);
}
// Best first, as Play takes the first, and each release once however many addons have it (Search.kt's merge, rank and
// rankEpisode): links, which play at once, then the most seeds, other apps' last. For an episode this season's pack goes
// before the loose ones, and what holds more, is another season's or has no seeds after them.
function rankHits(hits, type, season) {
  const best = {}, ids = [];
  hits.forEach(x => {
    const seen = best[x.id];
    if (!seen) ids.push(x.id);
    best[x.id] = seen ? Object.assign({}, x.seeders > seen.seeders ? x : seen, { seeders: Math.max(x.seeders, seen.seeders), size: Math.max(x.size, seen.size) }) : x;
  });
  const place = x => {
    if (x.direct) return 0;
    if (type !== 'series') return 1;
    if (x.seeders < 1 || x.scope === 'Complete series') return 3;
    const said = x.scope === 'Season pack' ? PICK.seasonsIn(x.release) : null;
    return !said ? 2 : said.length > 1 || (said.length && season != null && said[0] !== season) ? 3 : 1;
  };
  // [i]: as they came, among equals. A sort before Chrome 70 doesn't keep that.
  return ids.map((id, i) => ({ x: best[id], i, at: place(best[id]) }))
    .sort((a, b) => (a.at - b.at) || (a.x.external - b.x.external) || (b.x.seeders - a.x.seeders) || (a.i - b.i)).map(o => o.x);
}
/* Which sources are offered, and which of them the next episode plays (SourceRules.kt), for every list and Play button alike. */
// What Settings can switch off: CAM is one filmed in a cinema, however sharp it says it is; Other says nothing we know.
const GRADES = ['4K', '1080p', '720p', 'Other', 'CAM'];
const SIZE_CAPS = [0, 2, 5, 10, 20, 40]; // GB; 0 is any size
const CAMERA = /(?:^|[^a-z0-9])(?:h[dq]-?cam(?:-?rip)?|cam-?rip|hd-?t[sc]|telesync|telecine)(?![a-z0-9])/i;
// "Cam" is a film too: the bare word counts only after the year.
function isCamera(name) { return CAMERA.test(name) || /(?:^|\D)(?:19|20)\d\d(?:\D|\D.*[^a-z0-9])cam(?![a-z0-9])/i.test(name); }
function gradeOf(x) {
  if (x.quality === 'CAM' || isCamera(x.name) || isCamera(x.release || '')) return 'CAM';
  return GRADES.indexOf(x.quality) >= 0 ? x.quality : 'Other';
}
// The viewer's own files, on their media server, always show, and so does one whose size nobody gave.
function allowed(x, hidden, maxGb) { return !!x.own || (hidden.indexOf(gradeOf(x)) < 0 && (!maxGb || !x.size || x.size <= maxGb * UNIT.gb)); }
// The last search found sources, and the filters hid every one: "No sources" would send the viewer looking for a fault.
let filtersHidAll = false;
function noSourcesFor(what) {
  return filtersHidAll ? 'Every source for ' + what + ' is hidden by your source filters. Change them in Settings → Streaming.' : 'No sources found for ' + what + '.';
}
const SPOKEN = LANGS.map(l => [l[0], new RegExp('\\b(' + l[1] + '|' + l[1].slice(0, 3) + ')\\b', 'i')]);
function spokenIn(name) { return SPOKEN.filter(l => l[1].test(name)).map(l => l[0]).join(); }
const ALIVE = 5; // fewer seeds than this may not keep up: a likeness is no reason to play one
// [hits] with the one most like [last], what the series was last played from, put first: that torrent itself, the addon's
// own next in line, else the same quality and language. The rest keep their order, and all do with nothing alike.
function likeLast(hits, last) {
  if (!last || hits.length < 2) return hits;
  const spoken = spokenIn(last.name || '');
  const likeness = x => x.id === last.id ? 100 : last.group && x.group === last.group ? 50 : (last.quality && x.quality === last.quality ? 4 : 0) + (spokenIn(x.name) === spoken ? 2 : 0);
  let best = null, most = -1;
  hits.forEach(x => {
    if (x.external || !(x.direct || x.seeders >= ALIVE)) return;
    const n = likeness(x);
    if (n > most) { best = x; most = n; }
  });
  return !best || best === hits[0] ? hits : [best].concat(hits.filter(x => x !== best));
}
// Everything found for [videoId] as it is offered: ranked, by the viewer's filters, the one like the last episode's first.
function offered(hits, type, videoId) {
  const ep = /^tt\d+:(\d+):\d+$/.exec(videoId), s = settings();
  const was = type === 'series' ? entries().filter(e => e.stream && videoId.indexOf(e.id + ':') === 0)[0] : null;
  return likeLast(rankHits(hits, type, ep ? Number(ep[1]) : null).filter(x => allowed(x, s.hiddenGrades, s.maxSourceGb)), was && toHits([was.stream], type, { name: '' })[0]);
}
// [hits] with the seeders the trackers count right now, where more than the addon said: its count is from whenever it found
// the release, and the public trackers miss a release's own. As they were with no answer, or extra trackers switched off.
function liveSeeds(hits) {
  const ids = hits.filter(x => /^[0-9a-f]{40}$/.test(x.id)).map(x => x.id).slice(0, 70);
  if (!ids.length || !settings().addTrackers) return Promise.resolve(hits);
  return TV.service().then(b => TV.getJSON(b + '/swarm?hashes=' + ids.join(','), 8000)).then(n => hits.map(x => n[x.id] > x.seeders ? Object.assign({}, x, { seeders: n[x.id] }) : x), () => hits);
}
// By a number, the biggest first, or with [up] the smallest: one without it is last either way, and equals stay as they came.
function byNumber(list, of, up) {
  return list.map((x, i) => ({ x, i, n: of(x) || (up ? Infinity : -Infinity) }))
    .sort((a, b) => (a.n === b.n ? 0 : (a.n < b.n) === !!up ? -1 : 1) || a.i - b.i).map(o => o.x);
}
// How a title's sources are listed (TitleParts.kt's HitOrder): as Play ranks them, or by size or seeders.
const HIT_ORDERS = { best: 'Best match', biggest: 'Biggest', smallest: 'Smallest', seeders: 'Most seeders' };
function orderHits(hits, order) {
  return order === 'best' ? hits : byNumber(hits, x => order === 'seeders' ? x.seeders : x.size, order === 'smallest');
}
// How titles are listed (Meta.kt's Sort).
const TITLE_ORDERS = { popular: 'Popular', rated: 'Top rated', newest: 'Newest', name: 'A–Z' };
function orderTitles(list, order) {
  if (order === 'rated') return byNumber(list, m => Number(m.imdbRating));
  if (order === 'newest') return byNumber(list, m => parseInt(m.releaseInfo || m.year, 10));
  if (order !== 'name') return list;
  return list.map((x, i) => ({ x, i, n: String(x.name).toLowerCase() })).sort((a, b) => (a.n < b.n ? -1 : a.n > b.n ? 1 : a.i - b.i)).map(o => o.x);
}
// How long Play waits for the slower addons once one has answered (Search.kt). Calibration knob.
const PLAY_GRACE_MS = 1000;
// What finds streams besides addons (servers.js): each takes (type, videoId) and gives functions, one to a source,
// that answer a Promise of hits.
const sourceFinders = [];
function toAsk(type, videoId) {
  return serving('stream', type, videoId).map(a => () => TV.getJSON(a.url + '/stream/' + type + '/' + enc(videoId) + '.json', 30000).then(r => toHits(r.streams, type, a)))
    .concat([].concat.apply([], sourceFinders.map(f => f(type, videoId))));
}
// Its answer once every addon has; .soon is the same as soon as it is good enough to play from (Search.kt's quickest).
function findSources(type, videoId, onSome) {
  const from = toAsk(type, videoId), ranked = () => offered(all, type, videoId);
  let all = [], enough, timer = 0;
  const answer = () => {
    const hits = ranked();
    filtersHidAll = !hits.length && all.length > 0;
    return { hits, addons: from.length };
  };
  const soon = new Promise(r => { enough = r; });
  const whole = Promise.all(from.map(ask => ask().then(hits => {
    all = all.concat(hits);
    if (onSome) onSome(ranked());
    if (!timer && all.some(x => !x.external)) timer = setTimeout(enough, PLAY_GRACE_MS);
  }, () => {}))).then(() => { clearTimeout(timer); enough(); return answer(); });
  whole.soon = soon.then(answer);
  return whole;
}
// The next episode's release: from the torrent playing if it holds it (its peers are here already, as Android's
// playSibling), else the one most like it, else the best.
function nextHit(hits, now) {
  const can = hits.filter(x => !x.external);
  return can.filter(x => x.id === now.id)[0] || likeLast(can, now)[0] || null;
}
function langMatch(hit, code) {
  if (!code) return true;
  const name = langName(code);
  return new RegExp('\\b(' + name + '|' + code + '|' + name.slice(0, 3) + ')\\b', 'i').test(hit.text + ' ' + hit.name);
}

/* ---------- Profiles and settings ---------- */
const GUEST = { id: 'guest', name: 'Guest', colour: '#7a7a7a', guest: true };
function profiles() { return store.get('profiles', []); }
function saveProfiles(list) { store.set('profiles', list); }
// Gone with everything of theirs, the accounts they were signed in to with it.
function removeProfile(id) {
  saveProfiles(profiles().filter(p => p.id !== id));
  const own = [];
  for (let i = 0; i < localStorage.length; i++) { const k = localStorage.key(i); if (k.indexOf('watchly.p.' + id + '.') === 0) own.push(k); }
  own.forEach(k => localStorage.removeItem(k));
}
function updateProfile(id, patch) {
  const list = profiles().map(p => p.id === id ? Object.assign({}, p, patch) : p);
  saveProfiles(list);
  if (pstore.who && pstore.who.id === id) pstore.who = list.filter(p => p.id === id)[0];
}
// Four digits sets a lock, anything else clears it. A lock, not security. [hint]: the owner's own words, there for anyone who meets the PIN.
function setPin(id, pin, hint) {
  const on = /^\d{4}$/.test(pin);
  updateProfile(id, { pin: on ? pin : undefined, hint: on && String(hint || '').trim() || undefined });
}
// Whose PIN Guest, a new profile and changing an unlocked one ask for (Store.kt's guard): with a kids profile here each was
// a way out of it. Null, and nothing is asked, where there is no kids profile or no grown-up set a PIN.
function pinGuard() { const l = profiles(); return (l.some(p => p.kids) && l.filter(p => !p.kids && p.pin)[0]) || null; }
// How long the [wrong]th wrong PIN in a row shuts the box: not at all for four, then 30 seconds, doubling up to 15 minutes.
function pinWait(wrong) { return wrong < 5 ? 0 : Math.min(30e3 * Math.pow(2, Math.min(wrong - 5, 5)), 900e3); }
function pinTries(id) { return store.get('p.' + id + '.pinTries', { wrong: 0, until: 0 }); }
// Milliseconds until it may be tried again; never more than the whole wait, or a TV's clock set back would shut the box for days.
function pinWaitLeft(id) { const t = pinTries(id); return Math.max(0, Math.min(t.until - Date.now(), pinWait(t.wrong))); }
// Whether [pin] opens it. Kept on the TV, so closing the app is no way round the wait.
// ponytail: by the TV's clock, which can be set forward.
function tryPin(id, pin) {
  if (pinWaitLeft(id) > 0) return false;
  const p = profiles().filter(x => x.id === id)[0], right = !!p && p.pin === pin;
  const wrong = right ? 0 : pinTries(id).wrong + 1;
  store.set('p.' + id + '.pinTries', right ? null : { wrong, until: Date.now() + pinWait(wrong) });
  return right;
}
const DEFAULT_SETTINGS = {
  // subLang2: for a film without the first. raise: how far up from its usual place, in hundredths of the picture's height.
  // font: '' or 'serif'; edge: a key of SUB_EDGES.
  genres: [], accent: '', audioLang: '', subLang: '', subLang2: '', subtitles: { size: 'normal', yellow: false, box: false, edge: 'outline', raise: 0, font: '' },
  hideSounds: false, stillWatching: false, contentWarnings: true, hideSpoilers: false, localDetails: true, tintPages: false,
  hiddenGrades: [], maxSourceGb: 0, hideWatched: false,
  homeOrder: [], homeHidden: [], episodeAlerts: true, prepareMb: 1, addTrackers: true, cacheCapMb: 0,
  playerScale: 'fit', cinematic: true, artTint: true, autoSkipIntro: false, warmUp: true,
  partyOn: true, partyName: '', partyAsks: 'ask', partyWaitSec: 0, partyShowChat: true, partyShowReactions: true, partySmooth: true
};
function settings() {
  const s = pstore.get('settings', {});
  const out = {};
  for (const k in DEFAULT_SETTINGS) out[k] = s[k] !== undefined ? s[k] : DEFAULT_SETTINGS[k];
  out.subtitles = Object.assign({}, DEFAULT_SETTINGS.subtitles, out.subtitles); // one saved before it had an edge or a font
  return out;
}
// Hide spoilers: an episode not begun yet keeps its picture, name and story to itself.
const STARTED = 0.02;
function spoils(videoId) { return settings().hideSpoilers && ratioOf(videoId) < STARTED; }
function setSettings(patch) {
  const s = settings();
  for (const k in patch) s[k] = patch[k];
  pstore.set('settings', s);
  applyAccent();
  return s;
}
// Pages, cards and lines, and how much of the accent each takes when pages are tinted (Theme.kt's Ink); the CSS name of each.
const INKS = [['bg', 10, 0.06], ['surface', 24, 0.10], ['surface2', 38, 0.14], ['stroke', 51, 0.18]];
function applyAccent() {
  const s = settings(), c = s.accent || '#E50914';
  const root = document.documentElement.style;
  root.setProperty('--accent', c);
  const n = parseInt(c.slice(1), 16), r = n >> 16 & 255, g = n >> 8 & 255, b = n & 255;
  root.setProperty('--accent-deep', 'rgb(' + Math.round(r * .55) + ',' + Math.round(g * .55) + ',' + Math.round(b * .55) + ')');
  root.setProperty('--accent-light', 'rgb(' + Math.round(r + (255 - r) * .5) + ',' + Math.round(g + (200 - g) * .5) + ',' + Math.round(b * .5 + 40) + ')');
  const light = (r * 299 + g * 587 + b * 114) / 1000 > 160;
  root.setProperty('--on-accent', light ? '#141414' : '#FFFFFF');
  INKS.forEach(k => {
    const mixed = [r, g, b].map(x => Math.round(k[1] + (x - k[1]) * (s.tintPages ? k[2] : 0))).join(',');
    root.setProperty('--' + k[0], 'rgb(' + mixed + ')');
    root.setProperty('--' + k[0] + '-rgb', mixed); // for a see-through one: rgba(var(--bg-rgb),.85)
  });
}

/* ---------- TMDB: suggestions (keys.js comes from the .env files at build time; none leaves this out) ---------- */
const KEY = window.KEYS || {};
// First the name fewer networks block, and the one Spare has a copy of.
const TMDB_APIS = ['https://api.tmdb.org/3', 'https://api.themoviedb.org/3'];
let tmdbOther = false; // the first didn't answer and the other did: that one from then on
function tmdb(path) {
  if (!KEY.TMDB_KEY) return Promise.reject(new Error('No TMDB key'));
  const q = path + (path.indexOf('?') >= 0 ? '&' : '?') + 'api_key=' + KEY.TMDB_KEY;
  const other = () => TV.getJSON(TMDB_APIS[1] + q, 15000).then(r => { tmdbOther = true; return r; });
  if (tmdbOther) return other();
  return TV.getJSON(TMDB_APIS[0] + q, 6000).catch(e => { if (/^HTTP/.test(e.message)) throw e; return other(); });
}
// What [make] answers, kept here for [ms]. Past that [old] is given it at once, however old, while it is asked for again;
// it stands in too when that fails.
function kept(key, ms, make, old) {
  const k = 'k.' + key, o = store.get(k, null);
  if (o && Date.now() - o.at < ms) return Promise.resolve(o.v);
  if (o && old) Promise.resolve(o.v).then(old);
  return make().then(v => { store.set(k, { at: Date.now(), v }); return v; }, e => { if (o) return o.v; throw e; });
}
const WEEK = 7 * 864e5;
function tmdbSimilar(imdb, type) {
  const tv = type === 'series';
  return kept('similar:' + imdb, WEEK, () => tmdb('/find/' + imdb + '?external_source=imdb_id').then(f => {
    const hit = ((tv ? f.tv_results : f.movie_results) || [])[0];
    if (!hit) return [];
    return tmdb('/' + (tv ? 'tv/' : 'movie/') + hit.id + '/recommendations').then(r => (r.results || []).map(c => ({ id: c.id, kind: tv ? 'tv' : 'movie', title: c.title || c.name })));
  }));
}
// TMDB's week, as titles by their IMDb id: ids[i] is results[i]'s, and one without is left out. No rating: TMDB's isn't IMDb's.
function trendingOf(results, ids, type) {
  return results.map((r, i) => ids[i] && r.poster_path ? { id: ids[i], type, name: r.title || r.name, description: r.overview || '',
    releaseInfo: String(r.release_date || r.first_air_date || '').slice(0, 4), poster: tmdbImage('w342', r.poster_path), background: tmdbImage('w1280', r.backdrop_path) } : null).filter(m => m && m.name);
}
function tmdbTrending(shelf) {
  const kind = shelf === TRENDING_TV ? 'tv' : 'movie';
  return kept(shelf.slice(5), 864e5, () => tmdb('/trending/' + kind + '/week').then(j => {
    const all = (j.results || []).filter(r => !r.adult);
    return Promise.all(all.map(r => tmdbImdb({ kind, id: r.id }).catch(() => null))).then(ids => trendingOf(all, ids, kind === 'tv' ? 'series' : 'movie'));
  }).then(l => { if (!l.length) throw new Error('No trending'); return l; }));
}
function tmdbImdb(card) { return kept('imdbof:' + card.kind + card.id, 30 * 864e5, () => tmdb('/' + card.kind + '/' + card.id + '/external_ids').then(r => r.imdb_id || null)); }

// ForYou.kt's planForYou: a card suggested by several of the viewer's titles leads, however far down each had it;
// a newer title counts for more. What the picks took, the rows don't repeat.
function planForYou(seeds) {
  const score = {}, votes = {}, because = {}, cards = {};
  seeds.forEach((sd, s) => sd[1].forEach((c, rank) => {
    const k = c.kind + c.id, part = (1 - rank / sd[1].length) / (1 + s * 0.25);
    cards[k] = c;
    score[k] = (score[k] || 0) + part;
    votes[k] = (votes[k] || 0) + 1;
    if (!because[k] || part > because[k][1]) because[k] = [sd[0], part];
  }));
  const picks = Object.keys(score).sort((a, b) => (votes[b] - votes[a]) || (score[b] - score[a])).slice(0, 20);
  const used = {};
  picks.forEach(k => { used[k] = 1; });
  const rails = [];
  seeds.forEach(sd => {
    const fresh = sd[1].filter(c => !used[c.kind + c.id]).slice(0, 10);
    if (fresh.length < 4) return;
    fresh.forEach(c => { used[c.kind + c.id] = 1; });
    rails.push([sd[0], fresh]);
  });
  return { picks: picks.map(k => [cards[k], because[k][0]]), rails };
}
// [[imdb, type]], newest first → { picks: [[meta, because]], rails: [[name, metas]] }. Below IMDb 6 isn't a suggestion.
function forYou(seeds) {
  return kept('foryou:' + seeds.map(s => s[0]).join(','), 864e5, () => Promise.all(seeds.map(s => Promise.all([
    getMeta(s[1], s[0]).then(m => m.name, () => null), tmdbSimilar(s[0], s[1]).catch(() => [])
  ]))).then(asked => {
    const plan = planForYou(asked.filter(a => a[0] && a[1].length));
    const all = {};
    plan.picks.forEach(p => { all[p[0].kind + p[0].id] = p[0]; });
    plan.rails.forEach(r => r[1].forEach(c => { all[c.kind + c.id] = c; }));
    const keys = Object.keys(all), found = {};
    let at = 0;
    // Eight at a time: a 2 GB television and a burst of parallel fetches do not mix.
    const worker = () => at >= keys.length ? Promise.resolve() : (k => tmdbImdb(all[k]).then(id => id && getMeta(all[k].kind === 'tv' ? 'series' : 'movie', id)
      .then(m => { if (!m.imdbRating || Number(m.imdbRating) >= 6) found[k] = { id: m.id, type: m.type, name: m.name, imdbRating: m.imdbRating, releaseInfo: m.releaseInfo, genres: m.genres, description: m.description, poster: m.poster, background: m.background, logo: m.logo }; }))
      .catch(() => {}).then(worker))(keys[at++]);
    return Promise.all([0, 1, 2, 3, 4, 5, 6, 7].map(worker)).then(() => ({
      picks: plan.picks.filter(p => found[p[0].kind + p[0].id]).map(p => [found[p[0].kind + p[0].id], p[1]]),
      rails: plan.rails.map(r => [r[0], r[1].map(c => found[c.kind + c.id]).filter(Boolean)])
    }));
  }));
}
// Meta.watchedGenres: the genres most watched, each with the kind it was mostly seen as.
function watchedGenres(seen) {
  return Promise.all(seen.map(s => getMeta(s[1], s[0]).catch(() => null))).then(ms => {
    const tally = {};
    ms.filter(Boolean).forEach(m => (m.genres || m.genre || []).forEach(g => { const t = tally[g] || (tally[g] = [0, 0]); t[0]++; if (m.type === 'movie') t[1]++; }));
    return Object.keys(tally).sort((a, b) => tally[b][0] - tally[a][0]).slice(0, 3).map(g => [g, tally[g][1] * 2 >= tally[g][0] ? 'movie' : 'series']);
  });
}

/* ---------- Colours from artwork (Theme.kt's toneOf and pageTones) ---------- */
// The picture's colour: the most vivid hue's average, by twelve hue buckets — not the plain average, which turns
// most posters to mud. Greys count only when nothing is vivid, and then the picture's grey is its colour.
function toneOf(px) {
  const n = px.length / 4;
  if (!n) return null;
  const weight = new Array(12).fill(0), sum = weight.map(() => [0, 0, 0]), grey = [0, 0, 0];
  for (let i = 0; i < px.length; i += 4) {
    const r = px[i] / 255, g = px[i + 1] / 255, b = px[i + 2] / 255;
    const max = Math.max(r, g, b), min = Math.min(r, g, b);
    grey[0] += r; grey[1] += g; grey[2] += b;
    const s = max === 0 ? 0 : (max - min) / max;
    if (s < 0.2 || max < 0.15) continue;
    const d = max - min;
    let hue = max === r ? 60 * (((g - b) / d) % 6) : max === g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
    if (hue < 0) hue += 360;
    const k = Math.min(11, Math.floor(hue / 30)), w = s * max;
    weight[k] += w;
    sum[k][0] += r * w; sum[k][1] += g * w; sum[k][2] += b * w;
  }
  let best = 0;
  weight.forEach((w, i) => { if (w > weight[best]) best = i; });
  const rgb = weight[best] >= n * 0.1 * 0.3 ? sum[best].map(x => x / weight[best]) : grey.map(x => x / n);
  return rgb.map(x => Math.max(0, Math.min(255, Math.round(x * 255))));
}
function hsvRgb(h, s, v) {
  const f = n => { const k = (n + h / 60) % 6; return Math.round((v - v * s * Math.max(0, Math.min(k, 4 - k, 1))) * 255); };
  return [f(5), f(3), f(1)];
}
// Dark: a deep shade of it behind the art and the buttons, deepening — but only so far — to the foot.
function pageTones(rgb) {
  const r = rgb[0] / 255, g = rgb[1] / 255, b = rgb[2] / 255;
  const max = Math.max(r, g, b), min = Math.min(r, g, b), d = max - min;
  let h = d === 0 ? 0 : max === r ? 60 * (((g - b) / d) % 6) : max === g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
  if (h < 0) h += 360;
  const s = Math.min(0.65, max === 0 ? 0 : d / max);
  return [hsvRgb(h, s * 0.9, 0.25), hsvRgb(h, s * 0.85, 0.16)];
}
const tones = {};
function artTone(url) {
  if (!url) return Promise.resolve(null);
  if (url in tones) return Promise.resolve(tones[url]);
  return new Promise(done => {
    const img = new Image();
    img.crossOrigin = 'anonymous';
    img.onload = () => {
      try {
        const c = document.createElement('canvas');
        c.width = 40; c.height = Math.max(1, Math.round(40 * img.height / img.width));
        const x = c.getContext('2d');
        x.drawImage(img, 0, 0, c.width, c.height);
        tones[url] = toneOf(x.getImageData(0, 0, c.width, c.height).data);
      } catch (e) { tones[url] = null; } // a picture served without CORS can't be read: no tint
      done(tones[url]);
    };
    img.onerror = () => done(null);
    img.src = url;
  });
}
// "Cinematic" (TitleParts.kt's CinematicBackdrop): the picture tiny and blurred, washed with the page's colour, to lie
// stretched behind the page; and the same again to lie over the full picture, clear where that shows and closing in to
// its left and foot. Drawn once: a blur of the screen itself would be made again at every step of the remote.
function cineWash(url) {
  return new Promise(done => {
    const img = new Image(), W = 96, H = 54;
    const layer = () => { const c = h('canvas.cinewash', { width: W, height: H }); return { c, x: c.getContext('2d') }; };
    const fade = (x, x1, y1, stops) => { const g = x.createLinearGradient(x1 ? W * 0.2 : 0, 0, x1, y1); stops.forEach(s => g.addColorStop(s[0], s[1])); x.fillStyle = g; x.fillRect(0, 0, W, H); };
    img.onload = () => {
      const back = layer(), front = layer(), hole = layer(), by = Math.max((W + 20) / img.width, (H + 20) / img.height), w = img.width * by, t = img.height * by;
      const page = a => 'rgba(' + (getComputedStyle(document.documentElement).getPropertyValue('--bg-rgb').trim() || '10,10,10') + ',' + a + ')';
      back.x.filter = 'blur(5px)';
      back.x.drawImage(img, (W - w) / 2, (H - t) / 2, w, t); // past the edges, which a blur fades
      back.x.filter = 'none';
      fade(back.x, 0, H, [[0, page(0.34)], [0.55, page(0.48)], [1, page(0.64)]]);
      // The picture stands over the right 80% and the top 82% (.bgart).
      fade(hole.x, W * 0.64, 0, [[0, 'transparent'], [0.25, 'rgba(0,0,0,.15)'], [1, '#000']]);
      hole.x.globalCompositeOperation = 'destination-in';
      fade(hole.x, 0, H * 0.82, [[0, '#000'], [0.45, '#000'], [1, 'transparent']]);
      front.x.drawImage(back.c, 0, 0);
      front.x.globalCompositeOperation = 'destination-out';
      front.x.drawImage(hole.c, 0, 0);
      done([back.c, front.c]);
    };
    img.onerror = () => done(null);
    img.src = url;
  });
}

/* ---------- When a film may start, and the ring while it doesn't (Store.kt's startBufferMs, Theme.kt's startShare) ---------- */
const START_BUFFER_MS = 3000, START_COVERS_MS = 10000;
// How much film to have in hand before playing, with [have] ms of it in after a wait of [waited] ms: one coming in slower
// than it plays runs dry however it starts, so it gets what it will be short of; a faster one starts at the least.
function startBufferMs(have, waited) { return Math.max(START_BUFFER_MS, (1 - (waited <= 0 ? 1 : have / waited)) * START_COVERS_MS); }
// How far along a start is, of 100: [part] of what opens the file is half the wait, then [fill] of what it takes to play.
// Never 100: that is the picture itself.
function startShare(starting, part, fill) { return Math.min(99, Math.floor(starting ? 50 + 50 * fill : 50 * Math.min(1, part))); }

/* ---------- History: resume spots, keyed by video id ("tt1" a film, "tt1:1:2" an episode) ---------- */
function history() { return pstore.get('history', {}); }
function saveSpot(ctx, t, d) {
  if (!d || t < 5) return;
  // What the picture moved on since the last save of this play is what was watched: a pause adds nothing, and a jump, or
  // the first save of a resume, is not watching, so only a step of up to 30 s counts (Watch.kt's savePosition).
  const step = t - ctx.credited;
  if (step > 0 && step <= 30) logWatched(ctx.meta, step);
  ctx.credited = t;
  const all = history();
  const m = ctx.meta;
  const release = ctx.hit ? ctx.hit.name : '', size = ctx.hit ? ctx.hit.size : 0, seeders = ctx.hit ? ctx.hit.seeders : 0;
  // Each release it was played from keeps its own spot: Continue Watching asks which (ReleasesSheet).
  const releases = Object.assign({}, (all[ctx.videoId] || {}).releases);
  if (ctx.stream) releases[ctx.hit ? ctx.hit.id : release] = { stream: ctx.stream, release, size, seeders, t, d, at: Date.now() };
  const keys = Object.keys(releases).sort((a, b) => releases[b].at - releases[a].at);
  keys.slice(6).forEach(k => { delete releases[k]; });
  all[ctx.videoId] = {
    id: m.id, type: m.type, name: m.name, poster: posterOf(m), background: wideOf(m), logo: m.logo || '',
    videoId: ctx.videoId, season: ctx.season, episode: ctx.episode, epTitle: ctx.epTitle || '', still: ctx.still || '',
    t, d, at: Date.now(), stream: ctx.stream, release, size, seeders, releases,
    // Subtitles found online, there again on Resume: links, not texts, and the last few, as a TV gives the app about 5 MB.
    subs: ctx.subs && ctx.subs.length ? ctx.subs.filter(s => s.url.length < 1000).slice(-3) : undefined
  };
  Object.keys(all).sort((a, b) => all[b].at - all[a].at).slice(400).forEach(k => { delete all[k]; });
  pstore.set('history', all);
  if (t / d >= WATCHED_AT && !ctx.told) { ctx.told = true; syncAll('watched', [partsOf(ctx.videoId, m.type)], m); if (m.type === 'movie' && inList(m.id)) toggleList(m); } // a film seen through is off My List, here and on the accounts
}
function spotOf(videoId) { return history()[videoId] || null; }
function ratioOf(videoId) {
  const e = spotOf(videoId);
  if (marks()[videoId] || syncedEp(videoId)) return 1;
  return e ? e.t / e.d : 0;
}
function marks() { return pstore.get('marks', {}); }
function setMarked(title, ids, on) {
  const m = marks();
  ids.forEach(id => { if (on) m[id] = Date.now(); else delete m[id]; });
  pstore.set('marks', m);
  if (!on) {
    // This TV's own plays of them: back to the start, so nothing here says they were seen (Marks.kt's setAll).
    const all = history();
    ids.forEach(id => { const e = all[id]; if (e) [e].concat(Object.values(e.releases || {})).forEach(x => { x.t = 0; }); });
    pstore.set('history', all);
  }
  syncAll(on ? 'watched' : 'unwatched', ids.map(id => partsOf(id)), title);
}
function entries() { const all = history(); return Object.keys(all).map(k => all[k]).sort((a, b) => b.at - a.at); }
// One card per title: its latest spot.
function latestPerTitle() { const seen = {}; return entries().filter(e => !seen[e.id] && (seen[e.id] = 1)); }
// Worth going back to: past the watched mark too, up to the very end, as on Android TV.
function inProgress(e) { return e.t > 30 && e.t / e.d < 0.95; }
function continueWatching() { return latestPerTitle().filter(e => inProgress(e) && !finishedSince(e)).slice(0, 20); }
// Home's row keys in the profile's order (Store.kt's arrangeRows). One the saved order doesn't know — a new addon's, or
// Continue Watching from before it was always in the list — goes in just after the row it follows in Home's own order:
// at the end, under two dozen others, nobody found it.
function arrangeRows(keys, order) {
  const out = order.filter((k, i) => keys.indexOf(k) >= 0 && order.indexOf(k) === i);
  keys.forEach((k, i) => {
    if (out.indexOf(k) >= 0) return;
    const before = keys.slice(0, i).filter(x => out.indexOf(x) >= 0).pop();
    out.splice(before === undefined ? 0 : out.indexOf(before) + 1, 0, k);
  });
  return out;
}
// Whether a row of Home's is off (Store.kt's hides): [hidden] has the ones switched over from how they start, and these two start off.
function hidesRow(hidden, k) { return (hidden.indexOf(k) >= 0) !== (k === 'networks' || k === 'studios'); }
function resumeStamp(e) { return [e.season != null ? epCode(e.season, e.episode) : null, leftLabel(e.d - e.t)].filter(Boolean).join('  ·  '); }
// Days in a row watched, up to today — or yesterday, with today still to come. [days] by toDateString().
function streakOf(days, d) {
  let n = 0;
  if (!days[d.toDateString()]) d.setDate(d.getDate() - 1);
  for (; days[d.toDateString()]; d.setDate(d.getDate() - 1)) n++;
  return n;
}
function clearHistory() { pstore.set('history', {}); }
function dropTitle(id) { const all = history(); Object.keys(all).forEach(k => { if (all[k].id === id) delete all[k]; }); pstore.set('history', all); }

/* ---------- Your stats (Stats.kt): seconds watched, by day and title ---------- */
// History keeps where each title was left, which says little of hours: the log is written as a film plays, { base, days:
// { '2026-12-29': { tt1: 3600 } }, titles: { tt1: { n: name, k: 'tv' or 'movie' } } }, as the phone's backup has it. [base]
// is the rough total from before it began. A year and a bit of days is kept: some 40 KB.
const KEEP_DAYS = 400;
function localDay(ms) { const d = new Date(ms); return d.getFullYear() + '-' + pad2(d.getMonth() + 1) + '-' + pad2(d.getDate()); }
function watchLog() { return pstore.get('watch-log', null) || { base: 0, days: {}, titles: {} }; }
function logWatched(m, seconds) {
  const log = watchLog(), day = localDay(Date.now()), titles = {};
  if (!log.base && !Object.keys(log.days).length) log.base = Math.round(entries().reduce((n, e) => n + e.t, 0));
  const today = log.days[day] = log.days[day] || {};
  today[m.id] = Math.round((today[m.id] || 0) + seconds);
  log.titles[m.id] = { n: m.name || '', k: m.type === 'series' ? 'tv' : 'movie' };
  Object.keys(log.days).sort().slice(0, -KEEP_DAYS).forEach(d => { delete log.days[d]; });
  Object.keys(log.days).forEach(d => Object.keys(log.days[d]).forEach(id => { titles[id] = log.titles[id]; }));
  log.titles = titles;
  pstore.set('watch-log', log);
}
// The accounts keep what was watched, not for how long: a typical film and a typical episode. Calibration knobs.
const FILM_SECONDS = 110 * 60, EPISODE_SECONDS = 42 * 60;
// [log] with what the accounts ([far], sync.js's watchedEverywhere) say was watched added, on the day it was finished, or to
// all time only when they don't say; { log, estimated }. What this TV timed or [played] is left as it was, so nothing counts twice.
function withAccounts(log, far, played) {
  const out = { base: log.base, days: {}, titles: Object.assign({}, log.titles) };
  let estimated = 0;
  Object.keys(log.days).forEach(d => { out.days[d] = Object.assign({}, log.days[d]); });
  const credit = (id, k, seconds) => {
    if (!seconds || log.titles[id] || played[id]) return;
    out.titles[id] = { n: far.names[id] || '', k };
    estimated += seconds;
    if (!far.finishedAt[id]) { out.base += seconds; return; }
    const day = localDay(far.finishedAt[id]), on = out.days[day] = out.days[day] || {};
    on[id] = (on[id] || 0) + seconds;
  };
  Object.keys(far.films).forEach(id => credit(id, 'movie', FILM_SECONDS));
  Object.keys(far.episodes).forEach(id => credit(id, 'tv', Object.keys(far.episodes[id]).length * EPISODE_SECONDS));
  return { log: out, estimated };
}
const WEEKDAYS = ['Sundays', 'Mondays', 'Tuesdays', 'Wednesdays', 'Thursdays', 'Fridays', 'Saturdays'];
// The page's numbers from a log: [byMonth] this year's, January first; [top] this year's five most watched, [[id, seconds]].
function watchStats(log, now) {
  const year = new Date(now).getFullYear(), byMonth = new Array(12).fill(0), weekday = new Array(7).fill(0), titles = {}, active = {}, days = [];
  let allTime = log.base;
  Object.keys(log.days).sort().forEach(k => {
    const on = log.days[k], total = Object.keys(on).reduce((n, id) => n + on[id], 0), p = k.split('-'), at = new Date(p[0], p[1] - 1, p[2]);
    if (!(total > 0)) return;
    allTime += total;
    active[at.toDateString()] = 1;
    days.push(Date.UTC(p[0], p[1] - 1, p[2]) / 864e5);
    weekday[at.getDay()] += total;
    if (at.getFullYear() !== year) return;
    byMonth[at.getMonth()] += total;
    Object.keys(on).forEach(id => { titles[id] = (titles[id] || 0) + on[id]; });
  });
  let run = 0, longest = 0;
  days.forEach((d, i) => { run = d === days[i - 1] + 1 ? run + 1 : 1; longest = Math.max(longest, run); });
  const ids = Object.keys(titles).filter(id => log.titles[id]).sort((a, b) => titles[b] - titles[a]), most = Math.max.apply(null, weekday);
  return { allTime, thisYear: byMonth.reduce((a, b) => a + b), thisMonth: byMonth[new Date(now).getMonth()], byMonth, titles, top: ids.slice(0, 5).map(id => [id, titles[id]]),
    activeDays: days.length, streak: streakOf(active, new Date(now)), longest, busiest: most > 0 ? WEEKDAYS[weekday.indexOf(most)] : null,
    shows: ids.filter(id => log.titles[id].k === 'tv').length, films: ids.filter(id => log.titles[id].k !== 'tv').length };
}
// This year's seconds by genre, the five most watched: from its twelve most watched titles, each a look-up, and each counted
// in its first three genres.
function genreStats(log, titles) {
  const ids = Object.keys(titles).filter(isImdb).sort((a, b) => titles[b] - titles[a]).slice(0, 12), by = {};
  return Promise.all(ids.map(id => getMeta((log.titles[id] || {}).k === 'tv' ? 'series' : 'movie', id).catch(() => ({})))).then(ms => {
    ms.forEach((m, i) => genresIn(m).slice(0, 3).forEach(g => { by[g] = (by[g] || 0) + titles[ids[i]]; }));
    return Object.keys(by).sort((a, b) => by[b] - by[a]).slice(0, 5).map(g => [g, by[g]]);
  });
}
// "132h 40m", "3h 05m", "42m".
function hoursOf(seconds) { const m = Math.floor(seconds / 60); return m >= 60 ? Math.floor(m / 60) + 'h ' + pad2(m % 60) + 'm' : m + 'm'; }

/* ---------- My List ---------- */
function myList() { return pstore.get('list', []); }
// Whether a film was watched, here or on an account. What is kept is read once for all that are asked about: a library runs to hundreds.
function filmsSeen() {
  const all = history(), ticked = marks();
  return id => !!(ticked[id] || syncedFilm(id) || (all[id] && all[id].t / all[id].d >= WATCHED_AT));
}
// As it is shown: with the accounts' own, each title once, and no film already watched (Store.kt's myList).
// [from]: this TV's or one account's alone; the trackers have what was watched, not a list.
function shownList(from) {
  const mine = !from || from === HERE ? myList() : [], seen = filmsSeen();
  const theirs = !from ? syncedList() : from === 'Stremio' ? stremioLib.list : from === 'Nuvio' ? nuvioLib.list : [];
  return mine.concat(kidsOnly(theirs).filter(x => !mine.some(y => y.id === x.id))).filter(m => !(m.type === 'movie' && seen(m.id)));
}
// Of a list, what a kids profile's Home may show, by each title's own genres: the profile may have been a grown-up's before.
function kidsList(list) {
  return Promise.all(list.slice(0, 40).map(m => getMeta(m.type === 'series' ? 'series' : 'movie', m.id, () => {}).catch(() => m).then(full => kidsOnly([full]).length ? m : null)))
    .then(l => l.filter(Boolean));
}
/* ---------- The rail's "Can't decide?" (PressMe.kt): a title at random, of what is asked for ---------- */
// The genres the anime catalogue has too, by the same names.
const PRESS_ANIME = ['Action', 'Adventure', 'Comedy', 'Crime', 'Drama', 'Family', 'Fantasy', 'Horror', 'Mystery', 'Romance', 'Sci-Fi', 'Thriller'];
function pressGenres(kind) { return kind === 'anime' ? PRESS_ANIME : GENRES.filter(g => g !== ANIME_GENRE); }
const pressAsked = { kind: 'movie', genres: [], least: 0, decade: null }; // all of the genres in the one title; none is every one
const pressShown = []; // every one suggested since the app was opened: skipped, it is not suggested again
function pressFits(m, least, decade) {
  const y = parseInt(m.releaseInfo || m.year, 10);
  return (!least || Number(m.imdbRating) >= least) && (decade == null || (y < 1990 ? 0 : Math.floor(y / 10) * 10) === decade);
}
// One at random that is not shown yet, and it is from then on. All of them shown: from the start, but not the last again.
function pressPick(from, shown) {
  const fresh = () => from.filter(x => shown.indexOf(x.id) < 0);
  if (from.length && !fresh().length) shown.splice(0, shown.length - 1);
  const others = fresh(), l = others.length ? others : from, one = l[Math.floor(Math.random() * l.length)] || null;
  if (one) shown.push(one.id);
  return one;
}
// { found } or { note } from pressMe: a few hundred of the most popular, less what was played here or watched elsewhere.
// Twice as far down for several genres: few have them all at once.
function pressPool(kind, genre) {
  const named = genre ? 'genre=' + enc(genre) + '&' : '', pages = [];
  if (kind === 'anime') for (let i = 0; i < 10; i++) pages.push(ANIME_POPULAR + '/' + named + 'skip=' + i * 20 + '.json');
  else for (let i = 0; i < (pressAsked.genres.length > 1 ? 12 : 6); i++) pages.push(TOP + '/' + kind + '/top/' + named + 'skip=' + i * 50 + '.json');
  return Promise.all(pages.map(u => cached(u).then(r => byImdb(u, metasOf(r)), () => []))).then(lists => [].concat.apply([], lists));
}
const genresIn = m => m.genres || m.genre || [];
// One genre is its list's own word for it; of several, the title has to name every one.
function pressHasAll(m, genres) { return genres.length < 2 || genres.every(g => genresIn(m).indexOf(g) >= 0); }
function pressMe() {
  const kind = pressAsked.kind, asked = pressAsked.genres.join(), all = pressAsked.genres;
  // One with all the genres is in the list of each: the others' are only looked through once the first has no more.
  const order = pressAsked.genres.map(g => [Math.random(), g]).sort((a, b) => a[0] - b[0]).map(x => x[1]);
  const look = (before, genres) => pressPool(kind, genres[0]).then(more => {
    if (kind !== pressAsked.kind || asked !== pressAsked.genres.join()) return pressMe(); // another picked meanwhile: that one is wanted now
    const out = {}, ticked = marks();
    latestPerTitle().forEach(e => { out[e.id] = 1; });
    const pool = before.concat(more), left = pool.filter(m => !out[m.id] && (out[m.id] = 1) && !ticked[m.id] && !syncedFilm(m.id) && pressFits(m, pressAsked.least, pressAsked.decade) && pressHasAll(m, all));
    if (genres.length > 1 && !left.some(m => pressShown.indexOf(m.id) < 0)) return look(pool, genres.slice(1));
    const found = pressPick(left, pressShown);
    // The genres asked for first: the page names three of what can be six.
    if (found) return { found: Object.assign({}, found, { genres: all.filter(g => genresIn(found).indexOf(g) >= 0).concat(genresIn(found).filter(g => all.indexOf(g) < 0)) }) };
    return { note: pool.length ? 'Nothing matches the filters' : 'Check the connection and try again.' };
  });
  return look([], order);
}
function inList(id) { return myList().some(x => x.id === id) || syncedList().some(x => x.id === id); }
function toggleList(m) {
  let l = myList();
  const was = inList(m.id);
  if (was) l = l.filter(x => x.id !== m.id);
  else l.unshift(savedRow(m));
  pstore.set('list', l);
  syncAll('list', m, !was);
  return !was;
}
function savedRow(m) { return { id: m.id, type: m.type, name: m.name, poster: posterOf(m), background: wideOf(m), year: m.releaseInfo || m.year || '', at: Date.now() }; }
// What is liked: a list of its own (Store.kt's "favorite"), kept here only. No account has one like it.
function liked() { return pstore.get('liked', []); }
function isLiked(id) { return liked().some(x => x.id === id); }
function toggleLiked(m) {
  const l = liked(), was = isLiked(m.id);
  pstore.set('liked', was ? l.filter(x => x.id !== m.id) : [savedRow(m)].concat(l));
  return !was;
}

/* ---------- Recent searches ---------- */
function searches() { return pstore.get('searches', []); }
function rememberSearch(q) {
  q = q.trim();
  if (q.length < 2) return searches();
  const l = [q].concat(searches().filter(x => x.toLowerCase() !== q.toLowerCase())).slice(0, 6);
  pstore.set('searches', l);
  return l;
}

/* ---------- What an account hasn't been told yet (Outbox.kt) ---------- */
// Per profile, and kept on the TV: a title taken off My List with no network was never sent, and the next load put it back.
// Sent in order, one at a time, by send(row, who) → a Promise: two of Stremio's at once lost one of them.
function kvOf(who, k) { return who.guest ? guestMemory[k] : store.get('p.' + who.id + '.' + k, null); }
function kvSet(who, k, v) { if (who.guest) guestMemory[k] = v; else store.set('p.' + who.id + '.' + k, v); }
function outbox(key, send) {
  let busy = null, of = null, refusals = 0;
  const keep = (who, l) => kvSet(who, key, l.length ? l : null);
  const box = {
    rows: who => kvOf(who, key) || [],
    clear(who) { keep(who, []); },
    add(who, some) { keep(who, box.rows(who).concat(some)); box.flush(who).catch(() => {}); },
    // Fails when the service can't be reached or is busy: the rest waits for the next time. One at it already takes the
    // new rows along: with no answer coming, each would wait out its own half minute.
    flush(who) {
      if (busy && of === who) return busy;
      const mine = (busy || Promise.resolve()).catch(() => {}).then(() => next(who)), done = () => { if (busy === mine) busy = null; };
      busy = mine; of = who;
      mine.then(done, done);
      return mine;
    }
  };
  function next(who) {
    const row = box.rows(who)[0];
    if (!row) return null;
    return send(row, who).catch(e => {
      // A change it can't take must not hold back the others for good: refused, or five times an error of its own.
      const code = e.status || e.code || 0, refused = code >= 400 && code < 500 && [401, 408, 429].indexOf(code) < 0;
      if (!refused && (code < 500 || ++refusals < 5)) throw e;
    }).then(() => {
      refusals = 0;
      const now = box.rows(who);
      if (JSON.stringify(now[0]) === JSON.stringify(row)) keep(who, now.slice(1)); // cleared meanwhile, by a sign-out: nothing to drop
      return next(who);
    });
  }
  return box;
}

/* ---------- Which episodes were watched, as Stremio keeps them (StremioWatched.kt) ---------- */
// An item's state.watched, "tt2934286:1:5:5:eJyTZwAAAEAAIA==": the last one watched, its place among the series' videos
// (from 1), and a bit for each video, in zlib. Its own apps read and write it, so this is theirs to the letter.
// What zlib made ([src], bytes), undone: a TV's browser has nothing for it before Chrome 80.
function unzlib(src) {
  if ((src[0] & 15) !== 8 || (src[0] * 256 + src[1]) % 31 || src[1] & 32) throw new Error('Not zlib');
  const out = [];
  let at = 2, held = 0, bit = 0, last;
  const bits = n => {
    for (; bit < n; bit += 8) { if (at >= src.length) throw new Error('Cut short'); held |= src[at++] << bit; }
    const v = held & ((1 << n) - 1);
    held >>>= n; bit -= n;
    return v;
  };
  // Codes by how many there are of each length, and what each stands for, in order.
  const codes = lens => {
    const count = Array(16).fill(0), of = [];
    lens.forEach(l => { if (l) count[l]++; });
    for (let l = 1; l < 16; l++) lens.forEach((x, i) => { if (x === l) of.push(i); });
    return () => {
      for (let l = 1, code = 0, first = 0, skip = 0; l < 16; l++) {
        code |= bits(1);
        if (code - first < count[l]) return of[skip + code - first];
        skip += count[l]; first = (first + count[l]) << 1; code <<= 1;
      }
      throw new Error('No such code');
    };
  };
  const run = (n, v) => Array(n).fill(v);
  do {
    last = bits(1);
    const kind = bits(2);
    if (kind === 3) throw new Error('No such block');
    if (!kind) { // as it is
      held = bit = 0;
      const n = src[at] | src[at + 1] << 8;
      if (!(at + 4 + n <= src.length)) throw new Error('Cut short');
      for (let i = 0; i < n; i++) out.push(src[at + 4 + i]);
      at += 4 + n;
      continue;
    }
    let lens = run(144, 8).concat(run(112, 9), run(24, 7), run(8, 8)), nlen = 288, far = run(30, 5);
    if (kind === 2) {
      nlen = bits(5) + 257;
      const nfar = bits(5) + 1, n = bits(4) + 4, small = run(19, 0);
      for (let i = 0; i < n; i++) small[[16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15][i]] = bits(3);
      const next = codes(small);
      for (lens = []; lens.length < nlen + nfar;) {
        const s = next();
        lens = lens.concat(s < 16 ? [s] : s === 16 ? run(3 + bits(2), lens[lens.length - 1]) : run(s === 17 ? 3 + bits(3) : 11 + bits(7), 0));
      }
      far = lens.slice(nlen);
    }
    const sym = codes(lens.slice(0, nlen)), dist = codes(far);
    for (let s; (s = sym()) !== 256;) {
      if (s < 256) { out.push(s); continue; }
      // Lengths and distances go up by steps that double: every 4 codes, and every 2.
      const l = s - 257, n = l < 8 ? l + 3 : l === 28 ? 258 : ((4 + l % 4) << (l >> 2) - 1) + 3 + bits((l >> 2) - 1);
      const d = dist(), back = d < 4 ? d + 1 : ((2 + d % 2) << (d >> 1) - 1) + 1 + bits((d >> 1) - 1);
      if (back > out.length || out.length > 65536) throw new Error('Not right');
      for (let i = 0; i < n; i++) out.push(out[out.length - back]);
    }
  } while (!last);
  return out;
}
// Bytes as zlib that leaves them as they are: a few dozen, with nothing worth making smaller.
function zlib(bytes) {
  let a = 1, b = 0;
  bytes.forEach(x => { a = (a + x) % 65521; b = (b + a) % 65521; });
  const n = bytes.length;
  return [0x78, 1, 1, n & 255, n >> 8, ~n & 255, ~n >> 8 & 255].concat(bytes, [b >> 8, b & 255, a >> 8, a & 255]);
}
// Cinemeta's videos in the order of the bits, [id, "season:episode"]: by season, the specials (0) first. The ids are as
// they came; seasons numbered by year count from 1, as everywhere here.
function stremioVideos(videos) {
  const seen = {}, all = (videos || []).filter(v => v && v.id && v.season >= 0 && v.episode >= 0 && v.season != null && v.episode != null && !seen[v.id] && (seen[v.id] = 1))
    .map((v, i) => ({ v, i })).sort((a, b) => a.v.season - b.v.season || a.v.episode - b.v.episode || (String(a.v.released || '') < String(b.v.released || '') ? -1 : String(a.v.released || '') > String(b.v.released || '') ? 1 : a.i - b.i)).map(x => x.v);
  const years = all.map(v => Number(v.season)).filter((s, i, l) => s > 0 && l.indexOf(s) === i), byYear = years.length && years[0] >= 1900;
  return all.map(v => [v.id, (byYear && v.season > 0 ? years.indexOf(Number(v.season)) + 1 : Number(v.season)) + ':' + Number(v.episode)]);
}
// [field] as one flag a video; null when it can't be read, or is about a video that isn't in [videos].
function watchedBits(field, videos) {
  if (!field) return videos.map(() => false);
  const p = String(field).split(':'), packed = p.pop(), length = Number(p.pop()), anchor = p.join(':');
  if (anchor === 'undefined') return videos.map(() => false); // how Stremio writes that there are no videos
  const at = videos.map(v => v[0]).indexOf(anchor);
  if (at < 0 || !(length > 0)) return null;
  try {
    const bytes = unzlib(Array.prototype.map.call(atob(packed), c => c.charCodeAt(0)));
    // Videos added before the anchor since it was written move every bit along.
    return videos.map((v, i) => { const was = i + length - 1 - at; return was >= 0 && !!(bytes[was >> 3] >> (was & 7) & 1); });
  } catch (e) { return null; }
}
// The episodes [field] has as watched, "season:episode"; null when [videos] don't fit it.
function watchedEps(field, videos) { const b = watchedBits(field, videos); return b && videos.filter((v, i) => b[i]).map(v => v[1]); }
// [field] with [eps] watched, or not ([on]), and every other episode as it was; null when it can't be told: it is left alone then.
function withWatched(field, videos, eps, on) {
  const b = videos.length ? watchedBits(field, videos) : null;
  if (!b) return null;
  videos.forEach((v, i) => { if (eps.indexOf(v[1]) >= 0) b[i] = on; });
  const bytes = Array((b.length + 7) >> 3).fill(0), last = Math.max(0, b.lastIndexOf(true));
  b.forEach((set, i) => { if (set) bytes[i >> 3] |= 1 << (i & 7); });
  return videos[last][0] + ':' + (last + 1) + ':' + btoa(String.fromCharCode.apply(null, zlib(bytes)));
}
// A series' videos that fit [field] and have [eps] → a Promise; null when they can't be had. A copy up to a week old does
// while it fits; else it is asked for again, an hour apart. Only the ids are kept: a library is hundreds of series.
function videosFor(id, field, eps) {
  const k = 'c.videos:' + id, had = store.get(k, null), age = had ? Date.now() - had.at : Infinity;
  const fits = l => !!watchedBits(field, l) && (eps || []).every(e => l.some(v => v[1] === e));
  if (had && (age < 36e5 || (age < 7 * 864e5 && fits(had.r)))) return Promise.resolve(had.r);
  return TV.getJSON(CINEMETA + '/meta/series/' + id + '.json', 15000).then(r => {
    const l = stremioVideos(r && r.meta && r.meta.videos);
    store.set(k, { at: Date.now(), r: l });
    return l;
  }).catch(() => had && had.r);
}

/* ---------- Stremio: link sign-in, addons, library both ways ---------- */
// episodes: the one last played, when it was finished, and the others of its item's `watched` (stremioEpisodes).
const stremioLib = { list: [], paused: [], films: {}, episodes: {}, finishedAt: {} };
function stremioAccount() { return pstore.get('stremio', null); }
function stremioCall(method, body, acct) {
  acct = acct || stremioAccount();
  if (!acct) return Promise.reject(new Error('Not signed in'));
  body.authKey = acct.authKey;
  body.type = body.type || method.charAt(0).toUpperCase() + method.slice(1);
  return TV.postJSON(STREMIO_API + method, body, 30000).then(r => {
    if (!r.error) return r.result;
    // 1: a session it no longer knows. Any other error may pass, so the change that met it waits and is sent again.
    const ended = Number(r.error.code) === 1;
    if (ended) stremioEnded(acct.authKey);
    throw Object.assign(new Error(r.error.message || 'Stremio refused'), { status: ended ? 401 : 500 });
  });
}
// Signed out here too, whichever profile it was: it went on saying "Signed in" while nothing reached the account.
function stremioEnded(key) {
  [pstore.who, GUEST].concat(profiles()).forEach(p => {
    if (!p || (kvOf(p, 'stremio') || {}).authKey !== key) return;
    if (p.guest) guestMemory.stremio = null; else store.set('p.' + p.id + '.stremio', null);
    stremioBox.clear(p);
    if (pstore.who && pstore.who.id === p.id) stremioLoad(); // what was shown of it goes
  });
}
function stremioLoad() {
  stremioLib.list = []; stremioLib.paused = []; stremioLib.films = {}; stremioLib.episodes = {}; stremioLib.finishedAt = {};
  if (!stremioAccount()) { pstore.set('stremio-told', null); return Promise.resolve(); } // the next account wasn't
  const owner = pstore.who;
  // What waits goes first, or what comes back undoes what was changed here with no network.
  return stremioBox.flush(owner).then(() => owner === pstore.who ? stremioCall('datastoreGet', { collection: 'libraryItem', all: true, ids: [] }) : null).then(items => owner === pstore.who && Array.isArray(items) ? stremioCatchUp(items) : null).then(items => {
    if (owner !== pstore.who || !stremioAccount()) return; // another profile's by now, or signed out
    (items || []).forEach(it => {
      if (!it || !it._id || it.type === 'other') return;
      const st = it.state || {};
      const p = it.type !== 'movie' && /:(\d+):(\d+)$/.exec(st.video_id || ''), ep = p ? { season: Number(p[1]), episode: Number(p[2]) } : null;
      const m = { id: it._id, type: it.type, name: it.name, poster: it.poster, background: it.background, year: it.year || '', at: Date.parse(st.lastWatched || it._mtime) || 0, last: ep };
      if (!it.removed && !it.temp) stremioLib.list.push(m);
      if ((st.timesWatched > 0 || st.flaggedWatched) && !(st.timeOffset > 0 && st.duration > 0)) {
        stremioLib.finishedAt[m.id] = m.at;
        if (ep) addEp(stremioLib, m.id, ep.season, ep.episode);
      }
      if (st.timeOffset > 0 && st.duration > 0 && st.timeOffset / st.duration < WATCHED_AT) {
        m.progress = st.timeOffset / st.duration * 100;
        m.t = st.timeOffset / 1000;
        m.ep = ep;
        m.mtime = m.at; // when it was left: _mtime moves with every change, being put in the library too
        stremioLib.paused.push(m);
      }
      if (it.type === 'movie' && (st.timesWatched > 0 || st.flaggedWatched)) stremioLib.films[it._id] = 1;
    });
    stremioLib.paused.sort((a, b) => b.mtime - a.mtime);
    stremioLib.list.sort((a, b) => b.at - a.at); // newest first, as on Android
    takeNewerSpots(stremioLib.paused);
    stremioMore = stremioEpisodes((items || []).filter(it => it && it.type === 'series' && isImdb(it._id)), owner).catch(() => {});
  }).catch(() => {});
}
// Done when the episodes of the last load are in: they come after it, as each series' list of videos may have to be asked for.
let stremioMore = Promise.resolve();
const stremioRead = {}; // each series' `watched` as last read, and the episodes in it: most are the same at the next load
// Every episode watched there, of each of [series], into stremioLib; and up the other way, those watched here that the account
// was never told of. It was only sent the last one, so a series gone on with on another device had its earlier episodes
// unwatched there. Through the box, so none of these writes undoes another change. A few series at a time.
function stremioEpisodes(series, owner) {
  const there = {}, mine = () => owner === pstore.who && !!stremioAccount();
  const took = (id, eps) => { there[id] = eps; eps.forEach(k => { const p = k.split(':'); addEp(stremioLib, id, p[0], p[1]); }); };
  const ask = series.filter(it => {
    const field = (it.state || {}).watched, had = stremioRead[it._id];
    if (!field) return false;
    if (had && had.field === field) { took(it._id, had.eps); return false; }
    return true;
  });
  const lane = () => {
    const it = mine() && ask.shift();
    return it ? videosFor(it._id, it.state.watched).then(l => {
      const eps = l && watchedEps(it.state.watched, l);
      if (!eps || !mine()) return;
      stremioRead[it._id] = { field: it.state.watched, eps };
      took(it._id, eps);
    }).then(lane) : Promise.resolve();
  };
  return Promise.all([lane(), lane(), lane(), lane()]).then(() => {
    if (!mine()) return;
    const told = kvOf(owner, 'stremio-told') || {}, here = {}, rows = [], known = {};
    Object.keys(marks()).concat(entries().filter(e => e.d && e.t / e.d >= WATCHED_AT).map(e => e.videoId)).forEach(v => {
      const p = partsOf(v), k = p.ep && p.ep.season + ':' + p.ep.episode;
      if (k && (told[p.imdb] || []).indexOf(k) < 0) (here[p.imdb] = here[p.imdb] || {})[k] = 1;
    });
    series.forEach(it => {
      const has = there[it._id] || [], fresh = Object.keys(here[it._id] || {}), eps = fresh.filter(k => has.indexOf(k) < 0);
      if (fresh.length > eps.length) known[it._id] = fresh.filter(k => has.indexOf(k) >= 0);
      if (eps.length) rows.push({ m: { id: it._id, type: 'series', name: it.name }, at: Date.now(), eps, on: true });
    });
    stremioTold(owner, known, true);
    // Not one whose list of videos can't be had, or hasn't got them: its item would be written again, for nothing, at every load.
    const fields = {};
    series.forEach(it => { fields[it._id] = (it.state || {}).watched; });
    return Promise.all(rows.map(r => videosFor(r.m.id, fields[r.m.id], r.eps).then(l => l && watchedBits(fields[r.m.id], l) && l.some(v => r.eps.indexOf(v[1]) >= 0) ? r : null)))
      .then(l => { l = l.filter(Boolean); if (l.length && mine()) stremioBox.add(owner, l); });
  });
}
// Per profile: the episodes watched here that the account was told of ({ id: ["1:2"] }), so one unticked on another device isn't ticked again.
function stremioTold(who, eps, on) {
  const ids = Object.keys(eps), all = kvOf(who, 'stremio-told') || {};
  if (!ids.length) return;
  ids.forEach(id => { all[id] = (all[id] || []).filter(k => eps[id].indexOf(k) < 0).concat(on ? eps[id] : []); });
  kvSet(who, 'stremio-told', all);
}
// What this TV has that the account hasn't, from before signing in or with no network, in one write (Stremio.kt's backlog and
// withMyList): each title's latest play, unless it was watched there since; and My List, each title once, so that one taken out
// there on purpose stays out. → a Promise of the account's [items], those among them.
function stremioCatchUp(items) {
  const owner = pstore.who, theirs = {}, up = {}, sent = pstore.get('stremio-list-sent', []), listed = myList().filter(m => isImdb(m.id) && sent.indexOf(m.id) < 0);
  items.forEach(it => { if (it && it._id) theirs[it._id] = it; });
  latestPerTitle().forEach(e => {
    const old = theirs[e.id], s = (old && old.state) || {}, r = e.d ? e.t / e.d : 0, done = r >= WATCHED_AT, ep = e.season != null;
    if (!isImdb(e.id) || r < 0.02 || (e.type !== 'movie' && !ep) || (Date.parse(s.lastWatched || '') || 0) >= e.at) return;
    // Told as it passed the mark; the play went on after that, so its own time is later.
    if (done && (s.timesWatched > 0 || s.flaggedWatched) && !(s.timeOffset > 0) && (!ep || s.video_id === e.videoId)) return;
    up[e.id] = stremioItem(old, e, st => Object.assign(st, { lastWatched: new Date(e.at).toISOString() }, ep ? { video_id: e.videoId } : null,
      done ? { timesWatched: (st.timesWatched || 0) + 1, flaggedWatched: 1, timeOffset: 0 } : { timeOffset: Math.round(e.t * 1000), duration: Math.round(e.d * 1000) }));
  });
  listed.forEach(m => { const now = up[m.id] || theirs[m.id]; if (!now || now.removed || now.temp) up[m.id] = stremioItem(now, m, null, true); });
  const changes = Object.keys(up).map(id => up[id]);
  return (changes.length ? stremioCall('datastorePut', { collection: 'libraryItem', changes }) : Promise.resolve()).then(() => {
    if (listed.length && owner === pstore.who) pstore.set('stremio-list-sent', sent.concat(listed.map(m => m.id)));
    return Object.values(Object.assign(theirs, up));
  }, () => items); // the next time, then
}
// Stremio.kt's libraryItem: the item as stored with [change] made to its state, or a new one with every field there and
// typed, as Stremio's own apps need. A new one is temp (in Continue Watching only) unless [keep] says it is in the library.
function stremioItem(old, m, change, keep) {
  const now = new Date().toISOString();
  const o = Object.assign({}, old || { _id: m.id, name: m.name, type: m.type, poster: posterOf(m) || null, posterShape: 'poster', removed: false, temp: true, _ctime: now,
    behaviorHints: { defaultVideoId: null, featuredVideoId: null, hasScheduledVideos: false } }, { _mtime: now });
  o.state = Object.assign({ timeWatched: 0, timeOffset: 0, overallTimeWatched: 0, timesWatched: 0, flaggedWatched: 0, duration: 0, lastWatched: null, video_id: null, watched: null, noNotif: false }, o.state);
  if (change) change(o.state);
  if (keep != null) { o.removed = !keep; o.temp = false; }
  return o;
}
// How long a change can have waited to be sent and still be the last word: clocks differ from device to device.
const STREMIO_LATE_MS = 5 * 60e3;
// The item [old] with one change made here ([row], as stremioUpdate queues it). One that waited for the network leaves
// the state alone if the title was watched since, on another device; not its episodes' own ticks (row.eps, to row.on), which
// say nothing of each other. Those need the series' [videos].
function stremioChanged(old, row, now, videos) {
  const since = now - row.at > STREMIO_LATE_MS && (Date.parse((old && old.state && old.state.lastWatched) || '') || 0) > row.at;
  return stremioItem(old, row.m, s => {
    const watched = videos && row.eps && withWatched(s.watched, videos, row.eps, !!row.on);
    if (watched) s.watched = watched;
    if (since || (row.only && row.only.indexOf(s.video_id) < 0)) return;
    Object.assign(s, row.state);
    if (row.played) s.timesWatched = (s.timesWatched || 0) + 1;
  }, row.keep);
}
// Read, changed and written back. A read that failed writes nothing, as a new item would take the title's progress away.
const stremioBox = outbox('stremio-queue', (row, who) => {
  const acct = kvOf(who, 'stremio'); // the one it was made for: the profile in use may be another by now
  if (!acct) return Promise.reject(new Error('Not signed in'));
  return stremioCall('datastoreGet', { collection: 'libraryItem', ids: [row.m.id], all: false }, acct).then(items => {
    if (!Array.isArray(items)) throw Object.assign(new Error('Stremio sent no items'), { status: 500 });
    const old = items.filter(x => x && x._id === row.m.id)[0], eps = row.eps || [];
    // Cinemeta not answering doesn't hold the change back: what was watched goes up at the next load (stremioEpisodes).
    return (eps.length ? videosFor(row.m.id, old && old.state && old.state.watched, eps) : Promise.resolve(null)).then(videos =>
      stremioCall('datastorePut', { collection: 'libraryItem', changes: [stremioChanged(old, row, Date.now(), videos)] }, acct).then(() => {
        if (eps.length && (!row.on || (videos && videos.length))) stremioTold(who, { [row.m.id]: eps }, row.on);
      }));
  });
});
// o: { keep: in the library or out of it; state: put into its state, only while its last played is one of [only], if given;
// played: once more; eps, on: these episodes watched, or not }.
function stremioUpdate(m, o) {
  stremioBox.add(pstore.who, [Object.assign({ m: { id: m.id, name: m.name, type: m.type, poster: posterOf(m) }, at: Date.now() }, o)]);
}
function stremioImportAddons() {
  return stremioCall('addonCollectionGet', { update: true }).then(r => {
    let added = 0;
    ((r && r.addons) || []).forEach(x => {
      const id = x.manifest && x.manifest.id;
      if ((x.flags && x.flags.protected) || id === 'com.linvo.cinemeta' || id === 'org.stremio.local' || /^https?:\/\/(127\.0\.0\.1|localhost)/.test(x.transportUrl || '')) return;
      const base = addonBase(x.transportUrl);
      const a = base && toAddon(base, x.manifest);
      if (!a || addons.some(y => y.url === base)) return;
      addons.push(a);
      added++;
    });
    saveAddons();
    return added;
  });
}
// The account's addons as they are, and after them this TV's that it hasn't got.
function stremioPushAddons(acct) {
  acct = acct || stremioAccount();
  return stremioCall('addonCollectionGet', { update: true }, acct).then(r => {
    if (!r || !Array.isArray(r.addons)) throw new Error('Stremio sent no addons'); // set without them, they'd be gone
    const has = r.addons.map(x => addonBase(x.transportUrl));
    const mine = addons.filter(a => has.indexOf(a.url) < 0).map(a => ({ transportUrl: a.url + '/manifest.json', transportName: 'http', manifest: a.manifest, flags: { official: false, protected: false } }));
    return (mine.length ? stremioCall('addonCollectionSet', { addons: r.addons.concat(mine) }, acct) : Promise.resolve()).then(() => addons.length);
  });
}

// One added here goes to the account by itself (Stremio.kt's addonsChanged), a moment later: a burst of them is one write.
let addonsT = 0;
function stremioAddonsLater() {
  const acct = stremioAccount(); // the profile's that added it, whoever is watching by then
  if (!acct) return;
  clearTimeout(addonsT);
  addonsT = setTimeout(() => stremioPushAddons(acct).catch(() => {}), 1500); // no network: with the next one, or the button
}

/* ---------- Inbox: new episodes of what you follow ---------- */
function inbox() { return pstore.get('inbox', []); }
function unread() { const at = pstore.get('readAt', 0); return AniList.unread + inbox().filter(n => n.at > at).length; }
// The episodes out by now, oldest first. Specials (season 0) are not new ones, and Cinemeta lists episodes ahead of their date.
function airedOf(m, now) {
  const day = v => String(v.released || v.firstAired || '').slice(0, 10);
  return episodesOf(m).filter(v => v.season > 0 && Date.parse(day(v)) <= now)
    .sort((a, b) => day(a) < day(b) ? -1 : day(a) > day(b) ? 1 : a.season - b.season || a.episode - b.episode);
}
// How often the TV looks for them while the app is open, as on Android (Notifications.kt).
const ALERTS_MS = 12 * 36e5;
let alertsAt = 0;
// Every profile's followed series (Library.kt's NewEpisodes.alerts), told into its own notifications: those with more
// episodes out than it was last told of. One met for the first time only sets its count, so it never floods.
// onNew(what to say) for the profile in use. The titles come one after another, from the copy kept a day.
function episodeAlerts(onNew) {
  const now = Date.now();
  if (now - alertsAt < ALERTS_MS) return Promise.resolve();
  alertsAt = now;
  let said = false;
  return profiles().filter(p => !p.kids && (kvOf(p, 'settings') || {}).episodeAlerts !== false).reduce((before, p) => {
    const key = k => 'p.' + p.id + '.' + k, all = kvOf(p, 'history') || {}, seen = {};
    const ids = Object.keys(all).map(k => all[k]).sort((a, b) => b.at - a.at).concat(kvOf(p, 'list') || [], kvOf(p, 'liked') || [])
      .filter(x => x.type === 'series' && isImdb(x.id) && !seen[x.id] && (seen[x.id] = 1)).slice(0, 25).map(x => x.id);
    return ids.reduce((done, id) => done.then(() => getMeta('series', id, () => {})).then(m => {
      const counts = kvOf(p, 'alerted-counts') || {}, aired = airedOf(m, now), more = aired.length - counts[id];
      if (!episodesOf(m).length || more <= 0) return;
      counts[id] = aired.length;
      store.set(key('alerted-counts'), counts);
      if (!more) return; // met for the first time
      const v = aired.pop(), name = v.name || v.title || '', note = 'ep:' + id + ':' + v.season + ':' + v.episode, list = kvOf(p, 'inbox') || [];
      if (list.some(n => n.id === note)) return;
      store.set(key('inbox'), [{ id: note, title: m.name, text: 'New episode: ' + (more > 1 ? more + ' new episodes, the latest is ' : '') + epCode(v.season, v.episode) + (name.trim() && !/^Episode/.test(name) ? ' · ' + name : ''),
        at: now, link: { id, type: 'series' }, poster: posterOf(m) }].concat(list).slice(0, 100));
      if (!said && pstore.who && pstore.who.id === p.id) { said = true; onNew('New episode of ' + m.name); }
    }).catch(() => {}), before);
  }, Promise.resolve());
}

/* ---------- Legal ---------- */
let legal = null;
function loadLegal() { return legal ? Promise.resolve(legal) : fetch('data/legal.json').then(r => r.json()).then(j => (legal = j)); }
// A legal page's sections. TMDB's terms ask for its logo, as it is, beside the words.
function legalText(j, key) {
  return [h('div.t-meta.faint', { text: j.updated, style: 'margin-bottom:14rem' })].concat(j[key].map(s => h('button.f.sec', { style: 'display:block;text-align:left' }, [
    h('div.t-label', { text: s.heading }),
    s.heading === 'Credits' ? h('img', { src: 'img/tmdb.svg', alt: 'TMDB', style: 'display:block;width:150rem;height:19.5rem;margin:8rem 0 4rem' }) : null,
    h('div.t-body', { text: s.text })])));
}

/* ---------- The daily count (DailyCount.kt) ---------- */
// Once a day the TV says which app and version it is to the project's own server (party/count.js), which adds one to a
// total. No id goes with it, and nothing about what is watched. Off in Settings → Privacy policy.
let counting = false;
function dailyCount() {
  const app = { webos: 'lg', tizen: 'samsung' }[TV.platform];
  if (!app || !KEY.PARTY_URL || !KEY.VERSION || counting || store.get('count-off', false)) return;
  if (!legal || store.get('agreed', null) !== legal.updated) return; // not before the terms are accepted
  const today = new Date().toISOString().slice(0, 10);
  const last = store.get('count-last', null); // '': used before there was a count, so not a new device
  if (last === today) return;
  counting = true;
  // Sent as plain text, which a web page may post without asking the server first.
  fetch(KEY.PARTY_URL.replace(/\/+$/, '') + '/ping', { method: 'POST', body: JSON.stringify({ app, v: KEY.VERSION, month: (last || '').slice(0, 7) !== today.slice(0, 7), first: last === null }) })
    .then(r => { if (r.ok) store.set('count-last', today); }, () => { /* offline: the next time the app is opened */ })
    .then(() => { counting = false; });
}

/* ---------- A new version (Updates.kt) ---------- */
// A TV can't put it in by itself: it is said once, then waits in Settings with a code to scan.
const DOWNLOADS = 'https://sammyzi.github.io/Watchly/#download';
let newVersion = null, versionAsked = 0;
function isNewer(latest, current) { // number by number: 2.10 is newer than 2.9
  const a = String(latest).replace(/^v/, '').split('.'), b = String(current).replace(/^v/, '').split('.');
  for (let i = 0; i < Math.max(a.length, b.length); i++) {
    const d = (parseInt(a[i], 10) || 0) - (parseInt(b[i], 10) || 0);
    if (d) return d > 0;
  }
  return false;
}
/** GitHub's latest release, when it is newer and has this TV's file; null when there is none. */
function findUpdate() {
  versionAsked = Date.now();
  const file = { webos: 'Watchly-lg-', tizen: 'Watchly-samsung-' }[TV.platform];  // "Beta-" may come first
  if (!file || !KEY.VERSION) return Promise.resolve(null);
  return TV.getJSON('https://api.github.com/repos/sammyZi/Watchly/releases/latest').then(r => {
    const has = (r.assets || []).some(a => a.name.indexOf(file) >= 0);
    return (newVersion = has && isNewer(r.tag_name, KEY.VERSION) ? r.tag_name.replace(/^v/, '') : null);
  });
}
/** When the app is opened or come back to, quietly: a TV can keep it open for days. */
function checkUpdate(say) {
  if (Date.now() - versionAsked < 6 * 3600000) return;
  const known = newVersion;
  findUpdate().then(v => { if (v && v !== known) say('Version ' + v + ' is ready — see Settings'); }, () => { versionAsked = 0; });
}

/* ---------- Continue Watching: the releases a spot was played from (ReleasesSheet) ---------- */
function releasesOf(e) {
  const r = e.releases || {};
  return Object.keys(r).map(k => Object.assign({ key: k }, r[k])).sort((a, b) => b.at - a.at);
}

/* ---------- Upcoming (Library.kt's Upcoming): followed series' next episodes, saved films not out yet ---------- */
const UPCOMING_DAYS = 60;
function dayOf(ms) { return new Date(ms).toISOString().slice(0, 10); }
// "Thu 20 Nov" for a yyyy-mm-dd day, in the app's language; today and tomorrow by name.
function upcomingLabel(date, now) {
  now = now || Date.now();
  if (date === dayOf(now)) return 'Today';
  if (date === dayOf(now + 864e5)) return 'Tomorrow';
  const d = new Date(date + 'T00:00:00Z'), loc = languageTag();
  try { return d.toLocaleDateString(loc, { weekday: 'short', timeZone: 'UTC' }) + ' ' + d.getUTCDate() + ' ' + d.toLocaleDateString(loc, { month: 'short', timeZone: 'UTC' }); } catch (e) { return date; }
}
// Every date from [today] to [until], soonest first; specials (season 0) left out.
function datesOf(metas, today, until) {
  const out = [];
  metas.forEach(m => {
    if (m.type === 'series') (m.videos || []).forEach(v => {
      const d = String(v.released || v.firstAired || '').slice(0, 10);
      if (v.season > 0 && d >= today && d <= until) out.push({ meta: m, date: d, ep: v });
    });
    else { const d = String(m.released || '').slice(0, 10); if (d && d >= today && d <= until) out.push({ meta: m, date: d, ep: null }); }
  });
  return out.sort((a, b) => a.date < b.date ? -1 : a.date > b.date ? 1 : a.meta.name < b.meta.name ? -1 : a.meta.name > b.meta.name ? 1 : ((a.ep && a.ep.season) - (b.ep && b.ep.season)) || ((a.ep && a.ep.episode) - (b.ep && b.ep.episode)));
}
// Of them, each title once, at its soonest.
function upcomingOf(metas, today, until) {
  const seen = {};
  return datesOf(metas, today, until).filter(c => !seen[c.meta.id] && (seen[c.meta.id] = 1));
}
// The calendar's months, "2026-01": the one [n] on, and the six weeks its page shows, from the first [firstDay] (0 is Sunday) at or before the 1st.
function monthAfter(month, n) { return new Date(Date.UTC(Number(month.slice(0, 4)), Number(month.slice(5)) - 1 + n, 1)).toISOString().slice(0, 7); }
function monthPage(month, firstDay) {
  const first = Date.parse(month + '-01T00:00:00Z'), back = (new Date(first).getUTCDay() - firstDay + 7) % 7, out = [];
  for (let i = 0; i < 42; i++) out.push(dayOf(first + (i - back) * 864e5));
  return out;
}
// "S2 E5 · The Long Night", or "Film" for a release.
function upcomingWhat(c) {
  if (!c.ep) return 'Film';
  const n = c.ep.name || c.ep.title || '';
  return 'S' + c.ep.season + ' E' + c.ep.episode + (n && !/^Episode/.test(n) ? ' · ' + n : '');
}
// What this profile follows: the series it plays, newest first, and what it saved or liked, films apart.
function followed() {
  const shows = [], films = [];
  latestPerTitle().forEach(e => { if (e.type === 'series' && isImdb(e.id) && shows.indexOf(e.id) < 0) shows.push(e.id); });
  myList().concat(liked(), syncedList()).forEach(x => {
    if (!isImdb(x.id)) return;
    if (x.type === 'series') { if (shows.indexOf(x.id) < 0) shows.push(x.id); } else if (films.indexOf(x.id) < 0) films.push(x.id);
  });
  return { shows, films };
}
function followedMetas() {
  const f = followed();
  return Promise.all(f.shows.slice(0, 40).map(id => getMeta('series', id).catch(() => null)).concat(f.films.slice(0, 40).map(id => getMeta('movie', id).catch(() => null))))
    .then(ms => kidsOnly(ms.filter(Boolean)));
}
function upcoming() {
  const now = Date.now();
  return followedMetas().then(ms => upcomingOf(ms, dayOf(now), dayOf(now + UPCOMING_DAYS * 864e5)));
}

/* ---------- New Episodes (Library.kt's NewEpisodes): followed series with more episodes out than when their page was last opened ---------- */
function airedCounts() { return pstore.get('aired-counts', {}); }
// [{meta, count, aired}]. A series met for the first time only sets its count: it never says all of them are new.
function newEpisodes() {
  const who = pstore.who, now = Date.now();
  return Promise.all(followed().shows.slice(0, 25).map(id => getMeta('series', id).catch(() => null))).then(ms => {
    if (pstore.who !== who) return []; // another profile's by now
    const counts = airedCounts(), fresh = [];
    let met = false;
    kidsOnly(ms.filter(Boolean)).forEach(m => {
      if (!episodesOf(m).length) return;
      const aired = airedOf(m, now).length;
      if (counts[m.id] == null) { counts[m.id] = aired; met = true; } else if (aired > counts[m.id]) fresh.push({ meta: m, count: aired - counts[m.id], aired });
    });
    if (met) pstore.set('aired-counts', counts);
    return fresh;
  });
}
// Its page was opened: what is out by now is no longer new.
function markSeen(m) {
  if (!episodesOf(m).length) return;
  const counts = airedCounts(), aired = airedOf(m, Date.now()).length;
  if (counts[m.id] === aired) return;
  counts[m.id] = aired;
  pstore.set('aired-counts', counts);
}

/* ---------- TMDB for a title's page (TmdbTitle.kt): cast, who made it, recommendations, stills, people ---------- */
const TMDB_IMG = 'https://image.tmdb.org/t/p/';
const NOT_SHOWS = [10767, 10763]; // talk shows and news: an actor's every guest spot
function tmdbImage(size, path) { return path ? TMDB_IMG + size + path : ''; }
// A card for a TMDB title: what it's known by there; its IMDb id is asked for only when it's opened.
function tmdbCard(o, kind) {
  const poster = tmdbImage('w342', o.poster_path), name = o.title || o.name;
  if (!poster || !name) return null;
  return { tmdb: o.id, kind, name, poster, year: String(o.release_date || o.first_air_date || '').slice(0, 4),
    rating: o.vote_average > 0 && o.vote_count >= 50 ? o.vote_average.toFixed(1) : '' };
}
function tmdbIdOf(imdb, tv) {
  return kept('tmdbid:' + imdb, 30 * 864e5, () => tmdb('/find/' + imdb + '?external_source=imdb_id').then(f => { const hit = ((tv ? f.tv_results : f.movie_results) || [])[0]; return hit ? hit.id : null; }));
}
// A series as Cinemeta would have sent it (TmdbTitle.kt's fillSeries), its episodes under the ids addons know them by; null when
// TMDB doesn't know it. No rating: the pages' is IMDb's.
function tmdbSeries(imdb) {
  return kept('series:' + imdb, 864e5, () => tmdbIdOf(imdb, true).then(id => id && tmdb('/tv/' + id).then(show => {
    const seasons = (show.seasons || []).map(s => 'season/' + s.season_number), asks = [];
    while (seasons.length) asks.push(seasons.splice(0, 20)); // TMDB adds at most twenty to one answer
    return Promise.all(asks.map(some => tmdb('/tv/' + id + '?append_to_response=' + some.join(',')).then(got => some.map(s => (got[s] || {}).episodes || [])))).then(lists => {
      const eps = [].concat.apply([], [].concat.apply([], lists)), timed = eps.filter(e => e.runtime > 0)[0];
      return { id: imdb, type: 'series', name: show.name, description: show.overview || '', poster: tmdbImage('w500', show.poster_path), background: tmdbImage('w1280', show.backdrop_path),
        releaseInfo: String(show.first_air_date || '').slice(0, 4), genres: (show.genres || []).map(g => g.name), runtime: timed ? timed.runtime + ' min' : '',
        videos: eps.map(e => ({ id: imdb + ':' + e.season_number + ':' + e.episode_number, season: e.season_number, episode: e.episode_number, name: e.name, overview: e.overview || '',
          thumbnail: tmdbImage('w300', e.still_path), released: e.air_date ? e.air_date + 'T00:00:00.000Z' : undefined })) };
    });
  })));
}
const tmdbTitles = {}; // being asked for
function tmdbTitle(imdb, type, old) {
  const tv = type === 'series';
  if (!KEY.TMDB_KEY || !isImdb(imdb)) return Promise.resolve(null);
  if (tmdbTitles[imdb]) return tmdbTitles[imdb];
  const over = r => { delete tmdbTitles[imdb]; return r; };
  tmdbTitles[imdb] = kept('title:' + imdb, 864e5, () => tmdbIdOf(imdb, tv).then(id => id && tmdb(tv ? '/tv/' + id + '?append_to_response=credits,content_ratings,recommendations,reviews,videos' : '/movie/' + id + '?append_to_response=credits,release_dates,recommendations,reviews,videos').then(o => {
    const us = l => (l || []).filter(x => x.iso_3166_1 === 'US')[0];
    const cert = tv ? (us(o.content_ratings && o.content_ratings.results) || {}).rating
      : ((us(o.release_dates && o.release_dates.results) || {}).release_dates || []).map(x => x.certification).filter(Boolean)[0];
    const cast = ((o.credits && o.credits.cast) || []).slice(0, 14).map(c => ({ id: c.id, name: c.name, role: c.character || '', photo: tmdbImage('w185', c.profile_path) }));
    const made = ((o.credits && o.credits.crew) || []).filter(c => c.job === 'Director').concat(o.created_by || []);
    const directors = made.filter((c, i) => made.findIndex(x => x.id === c.id) === i).map(c => ({ id: c.id, name: c.name }));
    const similar = ((o.recommendations && o.recommendations.results) || []).filter(x => !x.adult).map(x => tmdbCard(x, tv ? 'tv' : 'movie')).filter(Boolean).slice(0, 15);
    return Object.assign({ cert: cert || null, cast, directors, similar }, titleExtras(o, tv)); // studios, reviews, trailer: title.js
  })), old).then(over, () => over(null));
  return tmdbTitles[imdb];
}
const tmdbPeople = {}; // being asked for
// /person with combined_credits: what they acted in, directed or created, best known first, each title once.
function tmdbPerson(id, old) {
  if (tmdbPeople[id]) return tmdbPeople[id];
  const over = () => { delete tmdbPeople[id]; };
  tmdbPeople[id] = kept('person:' + id, 864e5, () => tmdb('/person/' + id + '?append_to_response=combined_credits').then(o => {
    const all = o.combined_credits || {};
    const seen = {};
    const credits = (all.cast || []).concat((all.crew || []).filter(c => c.job === 'Director' || c.job === 'Creator'))
      .filter(c => !c.adult && (c.media_type === 'movie' || c.media_type === 'tv') && !(c.genre_ids || []).some(g => NOT_SHOWS.indexOf(g) >= 0))
      .sort((a, b) => (b.popularity || 0) - (a.popularity || 0))
      .map(c => tmdbCard(c, c.media_type)).filter(c => c && !seen[c.kind + c.tmdb] && (seen[c.kind + c.tmdb] = 1)).slice(0, 60);
    return { name: o.name, photo: tmdbImage('w342', o.profile_path), knownFor: o.known_for_department || '', about: o.biography || '', credits };
  }), old);
  tmdbPeople[id].then(over, over);
  return tmdbPeople[id];
}
// A TMDB card opened: its IMDb id, then the title as Cinemeta has it.
function openTmdbCard(c) {
  tmdbImdb({ kind: c.kind, id: c.tmdb }).then(id => {
    if (!id) return toast('Couldn’t open that one.');
    openTitle({ id, type: c.kind === 'tv' ? 'series' : 'movie', name: c.name, poster: c.poster });
  }, () => toast('Couldn’t reach TMDB.'));
}
// A season's episode stills by episode number: metahub has none past season 1 for much of anime.
function tmdbStills(imdb, season, old) {
  if (!KEY.TMDB_KEY || !isImdb(imdb)) return Promise.resolve({});
  return kept('stills:' + imdb + ':' + season, 864e5, () => tmdbIdOf(imdb, true).then(id => id ? tmdb('/tv/' + id + '/season/' + season).then(o => {
    const out = {};
    (o.episodes || []).forEach(e => { if (e.still_path) out[e.episode_number] = tmdbImage('w300', e.still_path); });
    return out;
  }) : {}), old).catch(() => ({}));
}

/* ---------- Watch orders (WatchOrders.kt): the hand-kept list, else the film's TMDB collection ---------- */
let watchOrderList = null;
function watchOrders() { return watchOrderList || (watchOrderList = fetch('data/watch-orders.json').then(r => r.json()).then(j => j.orders || []).catch(() => [])); }
function orderOf(imdb, old) {
  return watchOrders().then(all => {
    const mine = all.filter(o => o.films.indexOf(imdb) >= 0)[0];
    if (mine || !KEY.TMDB_KEY) return mine || null;
    return kept('order:' + imdb, WEEK, () => tmdbIdOf(imdb, false).then(movie => movie && tmdb('/movie/' + movie)).then(m => {
      const coll = m && m.belongs_to_collection;
      if (!coll) return null;
      return tmdb('/collection/' + coll.id).then(c => {
        const today = dayOf(Date.now()), parts = c.parts || [];
        const out = parts.filter(p => p.release_date && p.release_date <= today).sort((a, b) => a.release_date < b.release_date ? -1 : 1);
        return Promise.all(out.map(p => tmdbImdb({ kind: 'movie', id: p.id }).catch(() => null))).then(ids => {
          const films = ids.filter(Boolean);
          return films.length >= 2 && films.indexOf(imdb) >= 0 ? { id: 'tmdb-' + coll.id, name: String(c.name || '').replace(/ Collection$/, ''), films, more: out.length < parts.length, fromTmdb: true } : null;
        });
      });
    }), old);
  }).catch(() => null);
}
// "19h 12m": what the films add up to; '' while no length is known.
function totalRuntime(films) {
  const min = films.reduce((n, m) => n + Number((/(\d+)\s*min/i.exec(m.runtime || '') || [])[1] || 0), 0);
  return min ? Math.floor(min / 60) + 'h ' + min % 60 + 'm' : '';
}

/* ---------- Recaps, intros and credits (IntroDb): introdb.app, then TheIntroDB ---------- */
// Each stretch worth skipping, by its button's words: what introdb.app and TheIntroDB call it, and its colour on the bar
// (PlayerParts.kt's tint) — apart from each other, and from the played part's red, to colour-blind eyes too.
const SPANS = { 'Skip recap': ['recap', 'recap', '#22B8CF'], 'Skip intro': ['intro', 'intro', '#FFC93C'], 'Skip credits': ['outro', 'credits', '#A970FF'] };
// Where each is on the bar of a film [d] long, in percent. Credits in the first half are a mistake in the data, as in skipAt.
function onBar(list, d) {
  return d > 0 ? list.filter(x => x.start < d && (x.span !== 'Skip credits' || x.start >= d / 2))
    .map(x => ({ left: x.start / d * 100, width: (Math.min(x.end, d) - x.start) / d * 100, colour: SPANS[x.span][2] })) : [];
}
const skips = {};
// Nothing after it: credits with no scene behind them, whose skip is the next episode.
function toTheEnd(x, d) { return d > 0 && x.end > d - 15; }
// What there is a button for at [at]: a moment early as an intro starts, never over the last line before the credits.
// Credits running to the end with nothing [next] (a function) have none: they are the end.
function skipAt(list, at, d, next) {
  return list.filter(x => {
    if (x.span !== 'Skip credits') return at >= x.start - 2 && at < x.end - 1 && !(d > 0 && x.end >= d - 5); // one ending past the video is someone else's cut
    return at >= x.start && at < x.end - 1 && at > d / 2 && (!toTheEnd(x, d) || next());
  })[0] || null;
}
// The recap, the intro and the credits, whichever are known, in the order they come. Both are asked at once: a recap is often the first thing on.
function skipsOf(imdb, season, episode) {
  if (!isImdb(imdb)) return Promise.resolve([]);
  const key = imdb + ':' + season + ':' + episode;
  if (key in skips) return Promise.resolve(skips[key]);
  const at = season == null ? '' : '&season=' + season + '&episode=' + episode;
  const sec = (seg, name) => seg[name + '_sec'] != null ? Number(seg[name + '_sec']) : seg[name + '_ms'] != null ? seg[name + '_ms'] / 1000 : null;
  const ask = (url, read) => TV.getJSON(url + '?imdb_id=' + enc(imdb) + at, 8000).then(j => Object.keys(SPANS).map(span => {
    const r = read(j || {}, span);
    return r && r[0] != null && r[1] != null && r[0] >= 0 && r[1] > r[0] ? { start: r[0], end: r[1], span } : null;
  }), () => []);
  return Promise.all([
    season == null ? [] : ask('https://api.introdb.app/segments', (j, k) => { const seg = j[SPANS[k][0]]; return seg && [sec(seg, 'start'), sec(seg, 'end')]; }),
    // There a start of null is the very beginning, which credits can't be; an end of null is the end of the file, which only they can be.
    ask('https://api.theintrodb.org/v2/media', (j, k) => {
      const seg = (j[SPANS[k][1]] || [])[0], credits = k === 'Skip credits';
      if (!seg) return null;
      const s = sec(seg, 'start'), e = sec(seg, 'end');
      return [s == null && !credits ? 0 : s, e == null && credits ? Infinity : e];
    })
  ]).then(both => {
    const found = both[0].concat(both[1]).filter(Boolean).filter((x, i, all) => all.findIndex(y => y.span === x.span) === i).sort((a, b) => a.start - b.start);
    if (found.length) skips[key] = found;
    return found;
  });
}

/* ---------- What a film holds (ContentGuide.kt): viewers' votes, from the Free IMDx API ---------- */
const WARNINGS = { VIOLENCE: 'Violence', SEXUAL_CONTENT: 'Sex and nudity', PROFANITY: 'Strong language', ALCOHOL_DRUGS: 'Alcohol and drugs', FRIGHTENING_INTENSE_SCENES: 'Frightening scenes' };
const WARNING_LEVELS = ['none', 'mild', 'moderate', 'severe'], WARNING_VOTES = 5; // fewer votes than this say little
// Each kind at the level most voted for, the worst first; "none" and the barely voted are left out.
function parseContentGuide(j) {
  return ((j && j.parentsGuide) || []).map(kind => {
    const votes = kind.severityBreakdowns || [], count = v => v.voteCount || 0;
    const top = votes.slice().sort((a, b) => count(b) - count(a))[0];
    const level = top && votes.reduce((n, v) => n + count(v), 0) >= WARNING_VOTES ? WARNING_LEVELS.indexOf(top.severityLevel) : 0;
    return WARNINGS[kind.category] && level > 0 ? { what: WARNINGS[kind.category], level, word: ['Mild', 'Moderate', 'Severe'][level - 1] } : null;
  }).filter(Boolean).sort((a, b) => b.level - a.level);
}
const guides = {};
function contentGuide(imdb) {
  if (!isImdb(imdb)) return Promise.resolve([]);
  return guides[imdb] || (guides[imdb] = TV.getJSON('https://api.tiffara.com/titles/' + imdb + '/parentsGuide', 8000).then(parseContentGuide)
    .catch(() => { delete guides[imdb]; return []; }));
}

/* ---------- Subtitles without what is there for those who can't hear (SoundWords.kt): "[door creaks]", "(sighs)", "JOHN:" ---------- */
const IN_BRACKETS = /\[[^\]]*\]|\([^)]*\)|（[^）]*）|【[^】]*】/g;
// "JOHN:" or "- MAN 2:" at the head of a line; "Note:" and "10:30" are words of the film. No \p{Lu}: that is Chrome 64.
function withoutSpeaker(line) {
  const m = /^(\s*-?\s*)([^:]+):\s*/.exec(line);
  if (!m) return line;
  const capital = c => c !== c.toLowerCase() && c === c.toUpperCase(), name = m[2].split('');
  return capital(name[0]) && name.filter(capital).length > 1 && name.every(c => capital(c) || /[\d .'’#-]/.test(c)) ? m[1] + line.slice(m[0].length) : line;
}
// '' when nothing else was in it.
function withoutSounds(text) {
  return text.replace(IN_BRACKETS, '').split('\n').map(l => withoutSpeaker(l).replace(/ {2,}/g, ' ').trim()).filter(l => !/^[\s\-–—♪♫#*.]*$/.test(l)).join('\n');
}

/* ---------- Keys for this TV: SubDL and TorBox (Secrets), kept for every profile ---------- */
function subdlKey() { return store.get('subdl', '') || KEY.SUBDL_KEY || ''; }
function setSubdlKey(k) { store.set('subdl', String(k || '').trim() || null); }
function torboxKey() { return store.get('torbox', ''); }
function setTorboxKey(k) { store.set('torbox', String(k || '').trim() || null); TorBox.cached = {}; TorBox.missing = {}; }

/* ---------- Find subtitles (SubtitleSearch.kt): SubDL by key, ranked against the release playing ---------- */
// SubDL names languages by their two letters, upper case: "eng" → "EN".
function subdlLang(code) { code = langCode(code); return (Object.keys(LANG_ALIASES).filter(k => k.length === 2 && LANG_ALIASES[k] === code)[0] || 'en').toUpperCase(); }
function subdlSearch(ctx, lang) {
  const key = subdlKey(), imdb = String(ctx.meta.id).split(':')[0];
  if (!key || !isImdb(imdb)) return Promise.resolve([]);
  const series = ctx.season != null;
  return TV.getJSON('https://api.subdl.com/api/v1/subtitles?api_key=' + enc(key) + '&languages=' + subdlLang(lang) + '&subs_per_page=30&imdb_id=' + imdb +
    '&type=' + (series ? 'tv&season_number=' + ctx.season + '&episode_number=' + ctx.episode : 'movie'), 15000).then(j => {
    if (!j || j.status === false) throw new Error((j && j.error) || 'SubDL didn’t take the key.');
    return (j.subtitles || []).filter(s => s.url).map(s => ({ id: 'subdl:' + s.url, url: 'https://dl.subdl.com' + s.url, zip: true, lang: langCode(String(s.lang || s.language || lang).slice(0, 2)) || lang, from: 'SubDL', name: s.release_name || s.name || '' }));
  });
}
// The language asked for, or every one when there are none in it; each release once, by how many words it shares with this one.
function rankSubtitles(list, lang, release) {
  const words = n => String(n || '').toLowerCase().split(/[^a-z0-9]+/).filter(w => w.length > 1);
  const mine = words(release), seen = {};
  const shared = s => words(s.name).filter(w => mine.indexOf(w) >= 0).length;
  const inLang = list.filter(s => langCode(s.lang) === lang);
  const once = s => { const k = (langCode(s.lang) + (s.name || s.url)).toLowerCase(), was = seen[k] || seen[s.url]; seen[k] = seen[s.url] = 1; return !was; };
  return (inLang.length ? inLang : list).filter(once).map((s, i) => [s, shared(s), i]).sort((a, b) => (b[1] - a[1]) || (a[2] - b[2])).map(x => x[0]);
}
// The encoding subtitles in a language were written in before UTF-8 (ExoView.kt's oldCharset); Western European for any other.
const OLD_CHARSETS = { rus: 'windows-1251', ukr: 'windows-1251', bul: 'windows-1251', ara: 'windows-1256', per: 'windows-1256', gre: 'windows-1253', tur: 'windows-1254',
  heb: 'windows-1255', vie: 'windows-1258', pol: 'windows-1250', hrv: 'windows-1250', srp: 'windows-1250', bos: 'windows-1250', rum: 'windows-1250', cze: 'windows-1250',
  hun: 'windows-1250', tha: 'windows-874', jpn: 'shift_jis', kor: 'euc-kr', chi: 'gb18030' };
// A subtitle file's bytes as text. The TV's service can't do it: Samsung's old Node knows none of these.
function subText(b, lang) {
  const wide = { 0xFFFE: 'utf-16le', 0xFEFF: 'utf-16be' }[b[0] << 8 | b[1]]; // UTF-16 says so in its first two bytes
  if (wide) return new TextDecoder(wide).decode(b);
  try { return new TextDecoder('utf-8', { fatal: true }).decode(b); } catch (e) { return new TextDecoder(OLD_CHARSETS[langCode(lang)] || 'windows-1252').decode(b); }
}
// "Sync to this line" (SubtitleSync.kt): the delay that puts the line nearest the press at it. Milliseconds; null when none is near.
const SYNC_REACTION_MS = 250, SYNC_WINDOW_MS = 20000;
function syncMatch(starts, pressMs, delayMs, anchored) {
  const heard = pressMs - SYNC_REACTION_MS;
  let best = null;
  starts.forEach(s => { if (s !== anchored && (best == null || Math.abs(s + delayMs - heard) < Math.abs(best + delayMs - heard))) best = s; });
  if (best == null || Math.abs(best + delayMs - heard) > SYNC_WINDOW_MS) return null;
  return { delayMs: heard - best, lineMs: best };
}

/* ---------- TorBox (TorBox.kt): a cached torrent plays from its servers, no peers to wait for ---------- */
const TORBOX = 'https://api.torbox.app/v1/api';
const TorBox = { cached: {}, missing: {}, pending: {}, timer: 0, listeners: [] };
function torboxGet(path, ms) {
  return fetch(TORBOX + path, { headers: { Authorization: 'Bearer ' + torboxKey() } }).then(r => r.json().catch(() => ({})).then(j => {
    if (!r.ok || j.success === false) throw new Error(j.detail || j.error || (r.status === 401 || r.status === 403 ? 'TorBox didn’t accept the API key.' : 'TorBox answered ' + r.status + '.'));
    return j;
  }));
}
const TORBOX_PLANS = ['Free', 'Essential', 'Pro', 'Standard'];
function torboxAccount() { return torboxGet('/user/me').then(j => { const me = j.data || {}; return [me.email, TORBOX_PLANS[me.plan]].filter(Boolean).join('  ·  ') || 'Connected'; }); }
// The hashes TorBox holds, lower case → their files; `format=list` gives an array, `object` a map: either is read.
function torboxCachedOf(j) {
  const out = {}, d = j && j.data;
  const files = o => (o.files || []).map(f => ({ name: f.name, size: f.size }));
  if (Array.isArray(d)) d.forEach(o => { if (o.hash) out[o.hash.toLowerCase()] = files(o); });
  else if (d && typeof d === 'object') Object.keys(d).forEach(k => { if (d[k]) out[String(d[k].hash || k).toLowerCase()] = files(d[k]); });
  return out;
}
// Marks [hash] for the Instant badge, in batches: a list of sources is one request, not forty.
function torboxCheck(hash, onDone) {
  const h0 = String(hash || '').toLowerCase();
  if (!torboxKey() || !/^[0-9a-f]{40}$/.test(h0) || TorBox.cached[h0] || TorBox.missing[h0]) return;
  TorBox.pending[h0] = 1;
  if (onDone && TorBox.listeners.indexOf(onDone) < 0) TorBox.listeners.push(onDone);
  clearTimeout(TorBox.timer);
  TorBox.timer = setTimeout(() => {
    const batch = Object.keys(TorBox.pending).slice(0, 100);
    batch.forEach(x => { delete TorBox.pending[x]; });
    const tell = TorBox.listeners.splice(0);
    torboxGet('/torrents/checkcached?hash=' + batch.join(',') + '&format=list&list_files=false').then(j => {
      const found = torboxCachedOf(j);
      batch.forEach(x => { if (found[x]) TorBox.cached[x] = 1; else TorBox.missing[x] = 1; });
      tell.forEach(f => f());
    }, () => {});
  }, 250);
}
function torboxInstant(hit) { return !!(hit && !hit.direct && !hit.external && torboxKey() && TorBox.cached[hit.id]); }
// Which of TorBox's files is meant: same size and name, then the only one of that size, then the name alone.
function torboxMatch(files, name, size) {
  const short = n => String(n).replace(/\\/g, '/').split('/').pop();
  const same = files.filter(f => f.size === size);
  return same.filter(f => short(f.name) === short(name))[0] || (same.length === 1 ? same[0] : null) || files.filter(f => short(f.name) === short(name))[0] || null;
}
// Programs, scripts, installers and shortcuts (Runnable.kt): beside a video they mark a fake release. Never fetched in any
// case, but said, so the viewer knows to pick another. A web link (.url) is none: good releases carry them.
const RUNNABLE = /\.(exe|scr|com|pif|bat|cmd|msi|msp|lnk|vbs|vbe|js|jse|wsf|wsh|hta|ps1|psm1|jar|cpl|reg|dll|apk|xapk|apks|aab|app|dmg|pkg|sh|run|bin|deb)$/i;
// What to tell the viewer of a release with these files in it; null when there is nothing to.
function runnableWarning(files) {
  const r = files.map(f => String(f.name).replace(/[ .]+$/, '')).filter(n => RUNNABLE.test(n)); // as Windows drops them: "setup.exe. "
  return r.length ? 'This release also holds a program (' + r.slice(0, 2).map(n => n.split('/').pop()).join(', ') + (r.length > 2 ? ' and ' + (r.length - 2) + ' more' : '') +
    '). Releases like that are usually fake or carry malware — Watchly never downloads it, but consider another release.' : null;
}
// The file of a cached torrent to play: the one it was played from, the addon's name for it, else as the torrent service
// picks (pick.js): null with no video, PICK.ASK when only the viewer can say.
function torboxPickFile(files, hit, season, episode, absolute) {
  const want = hit.stream.behaviorHints && hit.stream.behaviorHints.filename, was = hit.stream.torboxFile;
  const f = files.filter(x => x.name === was)[0] || (want && files.filter(x => String(x.name).split('/').pop() === want)[0]);
  if (f) return f;
  const i = PICK.pick(files.map(x => ({ name: x.name, length: x.size })), -1, season, episode, absolute);
  return i === PICK.ASK ? i : files[i] || null;
}
// An HTTPS link to the file on TorBox's servers, or null when it isn't cached. Added to the account only if cached.
// which(files) → a Promise of the place of the one the viewer picks.
function torboxLink(hit, ctx, which) {
  if (!torboxKey() || hit.direct || hit.external) return Promise.resolve(null);
  const hash = hit.id;
  return torboxGet('/torrents/checkcached?hash=' + hash + '&format=list&list_files=true').then(j => {
    const files = torboxCachedOf(j)[hash];
    if (!files || !files.length) { TorBox.missing[hash] = 1; return null; }
    TorBox.cached[hash] = 1;
    const fake = runnableWarning(files);
    if (fake) toast(fake);
    const file = torboxPickFile(files, hit, ctx.season, ctx.episode, absoluteOf(ctx));
    return file === PICK.ASK ? which(files).then(i => files[i]) : file;
  }).then(file => {
    if (!file) return null;
    const form = new FormData();
    form.append('magnet', 'magnet:?xt=urn:btih:' + hash); form.append('seed', '3'); form.append('allow_zip', 'false'); form.append('add_only_if_cached', 'true');
    const add = fetch(TORBOX + '/torrents/createtorrent', { method: 'POST', headers: { Authorization: 'Bearer ' + torboxKey() }, body: form })
      .then(r => r.json()).then(m => m && m.data && m.data.torrent_id >= 0 ? m.data.torrent_id : null, () => null)
      // Already in the account is a refusal on some plans: found there instead.
      .then(id => id != null ? id : torboxGet('/torrents/mylist?bypass_cache=true').then(l => ((l.data || []).filter(t => String(t.hash).toLowerCase() === hash)[0] || {}).id));
    return add.then(id => {
      if (id == null) throw new Error('TorBox wouldn’t add this torrent.');
      let tries = 0;
      const ready = () => torboxGet('/torrents/mylist?id=' + id + '&bypass_cache=true').then(l => {
        const t = Array.isArray(l.data) ? l.data[0] : l.data;
        if (t && (t.download_present || t.download_finished) && (t.files || []).length) return t;
        if (++tries >= 15) throw new Error('TorBox is still preparing this torrent. Try again in a minute.');
        return new Promise(ok => setTimeout(ok, 1000)).then(ready);
      });
      return ready().then(t => {
        const mine = torboxMatch((t.files || []).map(f => ({ id: f.id, name: f.name || f.short_name, size: f.size })), file.name, file.size);
        if (!mine) throw new Error('TorBox has this torrent but not ' + String(file.name).split('/').pop() + '.');
        return torboxGet('/torrents/requestdl?token=' + enc(torboxKey()) + '&torrent_id=' + id + '&file_id=' + mine.id + '&zip_link=false');
      }).then(r => { if (!/^http/.test(r.data || '')) throw new Error('TorBox gave no link for that file.'); return { url: r.data, name: file.name, size: file.size }; });
    });
  });
}

/* ---------- "Choppy here": video this TV can't decode in hardware at its size (Decoders.kt) ---------- */
// From the release name alone ("…2160p…48FPS.AV1…"); null when it names no codec. Unsaid, it is 1080p at 24 frames.
function videoOf(release) {
  const r = String(release || '').toLowerCase();
  const has = p => new RegExp('(?:^|[^a-z0-9])(' + p + ')(?![a-z0-9])').test(r);
  const codec = has('av1') ? 'AV1' : has('x265|h\\.?265|hevc') ? 'HEVC' : has('x264|h\\.?264|avc') ? 'H.264' : has('vp9') ? 'VP9' : null;
  if (!codec) return null;
  const size = has('2160p|4k|uhd') ? [3840, 2160] : has('1440p') ? [2560, 1440] : has('720p') ? [1280, 720] : has('480p') ? [854, 480] : [1920, 1080];
  const fps = /(\d{2,3})\s?fps/.exec(r);
  return { codec, width: size[0], height: size[1], fps: fps ? Number(fps[1]) : 24 };
}
const smoothKnown = {};
function smooth(v) {
  const big = v.height > 1080;
  const type = { AV1: 'video/mp4; codecs="av01.0.' + (big ? '13' : '08') + 'M.08"', HEVC: 'video/mp4; codecs="hev1.1.6.L' + (big ? '153' : '120') + '.90"',
    'H.264': 'video/mp4; codecs="avc1.6400' + (big ? '33' : '28') + '"', VP9: 'video/webm; codecs="vp09.00.' + (big ? '51' : '40') + '.08"' }[v.codec];
  const key = type + v.fps;
  if (!(key in smoothKnown)) {
    let ok = true;
    try { ok = !window.MediaSource || MediaSource.isTypeSupported(type + '; width=' + v.width + '; height=' + v.height + '; framerate=' + v.fps); } catch (e) { ok = true; }
    smoothKnown[key] = ok;
  }
  return smoothKnown[key];
}
// "AV1", "HEVC 4K" when the release's video won't play smoothly here; null when it will, or its name doesn't say.
function choppy(release) { const v = videoOf(release); return v && !smooth(v) ? (v.height >= 2160 ? v.codec + ' 4K' : v.codec) : null; }

/* ---------- Search ranking (Meta.kt's rankSearch) ---------- */
// Score = place + match + pull, lowest first; ties keep films and series alternating. Calibration knobs, all.
const POPULAR_PAGES = 4;
function searchNorm(s) { return String(s || '').toLowerCase().replace(/[^a-z0-9]+/g, ' ').trim(); }
function rankSearch(query, films, series, extra, popFilms, popSeries) {
  const bare = s => searchNorm(s).replace(/^the /, '');
  const q = bare(query), popular = {}, reach = POPULAR_PAGES * 50;
  (popFilms || []).forEach((id, i) => { if (!(id in popular)) popular[id] = i; });
  (popSeries || []).forEach((id, i) => { popular[id] = id in popular ? Math.min(popular[id], i) : i; });
  const score = (m, place) => {
    const name = bare(m.name);
    const match = !q ? 0 : name === q ? -3 : name.indexOf(q) === 0 ? -1 : (' ' + name + ' ').indexOf(' ' + q + ' ') >= 0 ? 0 : name.indexOf(q) >= 0 ? 0.5 : 1.5;
    return place + match + (m.id in popular ? -10 * (1 - popular[m.id] / reach) : 0);
  };
  const order = [];
  for (let i = 0; i < Math.max(films.length, series.length); i++) { if (films[i]) order.push([films[i], i]); if (series[i]) order.push([series[i], i]); }
  (extra || []).forEach((m, i) => order.push([m, i + 3]));
  const seen = {};
  return order.filter(x => !seen[x[0].id] && (seen[x[0].id] = 1)).map((x, at) => [x[0], score(x[0], x[1]), at])
    .sort((a, b) => (a[1] - b[1]) || (a[2] - b[2])).map(x => x[0]);
}
// Cinemeta's most popular, as IMDb ids, POPULAR_PAGES of its list: what search ranks by.
function popularIds(type) {
  return Promise.all([0, 1, 2, 3].slice(0, POPULAR_PAGES).map(i => cached(TOP + '/' + type + '/top/skip=' + i * 50 + '.json').then(r => metasOf(r).map(m => m.imdb_id || m.id), () => [])))
    .then(l => [].concat.apply([], l));
}

/* ---------- Copy from phone (Backup.restore): the phone's backup, as this app keeps things ---------- */
// The phone's language codes ("EN", "BR_PT") to this app's ("eng").
function phoneLang(c) { c = String(c || '').toLowerCase(); return c === 'br_pt' ? 'por' : c ? langCode(c) : ''; }
// Kotlin's text.hashCode().toUInt().toString(36), which names an addon's row there.
function javaHash(text) { let n = 0; for (let i = 0; i < text.length; i++) n = (n * 31 + text.charCodeAt(i)) | 0; return (n >>> 0).toString(36); }
// Each addon row of Home, by the phone's name for it and this app's.
function addonRows(each) {
  addons.forEach(a => a.catalogs.forEach(c => each('shelf:' + (c.type === 'movie' ? 'movie' : 'tv') + ':addon:' + javaHash(a.url + '|' + c.type + '|' + c.id), 'addon:' + a.url + ':' + c.type + ':' + c.id)));
}
// This profile as a backup any of the apps opens (Backup.export): what restoreBackup reads, by the phone's names for it all.
function exportBackup(now) {
  const s = settings(), items = {}, data = {}, lang = c => c ? subdlLang(c) : '';
  // There a torrent is one entry with a spot for each of its files.
  entries().forEach(e => {
    const plays = Object.values(e.releases || {});
    if (!plays.some(r => r.at >= e.at)) plays.push(e);
    plays.forEach(r => {
      const x = r.stream || {}, hints = x.behaviorHints || {}, uri = x.infoHash ? 'magnet:?xt=urn:btih:' + x.infoHash.toLowerCase() + '&dn=' + enc(r.release || e.name) : x.url;
      if (!uri || !(r.d > 0)) return;
      const it = items[uri] = items[uri] || { uri, title: r.release || e.name, at: 0, torrentName: r.release || null, files: [], positions: {}, durations: {}, played: {},
        imdb: e.id, kind: e.type === 'series' ? 'tv' : 'movie', poster: e.poster || null, backdrop: e.background || null, titleName: e.name, seeders: r.seeders || 0 };
      // ponytail: a source that didn't say which file is taken for the next one along; the player's own number would be surer.
      const index = x.fileIdx != null ? Number(x.fileIdx) : it.files.length, ep = e.season != null, own = hints.filename || r.release || '', said = ep && epOfName(own);
      const name = !ep || (said && said.season === e.season && said.episode === e.episode) ? own : 'S' + pad2(e.season) + 'E' + pad2(e.episode) + ' ' + own;
      it.files.push({ index, name, size: r.size || 0, isVideo: true, isSubtitle: false });
      it.positions[index] = r.t; it.durations[index] = r.d; it.played[index] = r.at;
      if (r.at > it.at) { it.at = r.at; it.lastFileIndex = index; }
    });
  });
  data['torrent-history'] = Object.keys(items).map(k => items[k]).sort((a, b) => b.at - a.at);
  const row = list => x => ({ imdb: x.id, kind: x.type === 'series' ? 'tv' : 'movie', title: x.name, poster: x.poster || null, year: String(x.year || '') || null, list, at: x.at });
  data.saved = myList().map(row('later')).concat(liked().map(row('favorite')));
  data['watch-log'] = watchLog();
  const ticked = data['marked-watched'] = { films: [], episodes: {} };
  Object.keys(marks()).forEach(v => { const p = partsOf(v); if (p.ep) (ticked.episodes[p.imdb] = ticked.episodes[p.imdb] || []).push(p.ep.season + ':' + p.ep.episode); else ticked.films.push(v); });
  data['aired-counts'] = airedCounts();
  data.searches = searches();
  data.genres = s.genres;
  const rowKeys = {};
  addonRows((theirs, ours) => { rowKeys[ours] = theirs; });
  ['homeOrder', 'homeHidden'].forEach(k => {
    data[k] = s[k].map(r => rowKeys[r] || (r === 'chart:series' ? 'chart:tv' : r === 'shelf:movie:' ? 'shelf:movie:trending' : r.replace(/^shelf:series:/, 'shelf:tv:')));
  });
  const st = data.settings = { accent: s.accent ? parseInt('FF' + s.accent.slice(1), 16) | 0 : 0, playerScale: (SCALES.filter(x => x[0] === s.playerScale)[0] || SCALES[0])[1], partyHoldSec: s.partyWaitSec, askStillWatching: s.stillWatching,
    subLang: lang(s.subLang), subLang2: lang(s.subLang2), audioLang: lang(s.audioLang), subSize: s.subtitles.size, subColor: s.subtitles.yellow ? 'yellow' : 'white', subBackground: s.subtitles.box,
    subEdge: s.subtitles.edge, subRaise: Number(s.subtitles.raise), subFont: s.subtitles.font,
    addons: addons.map(a => ({ url: a.url, on: a.on, manifest: JSON.stringify(a.manifest) })) };
  ['prepareMb', 'addTrackers', 'cinematic', 'artTint', 'autoSkipIntro', 'warmUp', 'episodeAlerts', 'partyOn', 'partyName', 'partyAsks', 'partySmooth', 'partyShowChat', 'partyShowReactions',
    'hideSounds', 'contentWarnings', 'hideSpoilers', 'localDetails', 'tintPages', 'hiddenGrades', 'maxSourceGb', 'hideWatched'].forEach(k => { st[k] = s[k]; });
  Object.keys(data).forEach(k => { data[k] = JSON.stringify(data[k]); });
  return JSON.stringify({ app: 'watchly', version: 1, at: now || Date.now(), data });
}
// {app:"watchly", version:1, data:{key: JSON string}} → how many kinds came across. Replaces what is here.
function restoreBackup(text) {
  let file = null;
  try { file = JSON.parse(String(text)); } catch (e) { /* below */ }
  if (!file || file.app !== 'watchly' || !file.data) throw new Error('That isn’t a Watchly backup.');
  // A picked file can hold anything: the keys known here alone, each JSON in a string, and of a list only what is of its kind.
  const read = k => { try { const j = typeof file.data[k] === 'string' ? JSON.parse(file.data[k]) : null; return j && typeof j === 'object' ? j : null; } catch (e) { return null; } };
  const rowsOf = k => { const j = read(k); return Array.isArray(j) ? j.filter(x => x && typeof x === 'object') : null; };
  const map = o => o && typeof o === 'object' && !Array.isArray(o) ? o : {}, str = v => typeof v === 'string' ? v : '';
  const numbers = o => { const out = {}; Object.keys(map(o)).forEach(k => { if (Number(o[k]) >= 0) out[k] = Number(o[k]); }); return out; };
  let kinds = 0;
  const hist = rowsOf('torrent-history');
  if (hist) {
    const all = {};
    hist.forEach(it => {
      const hash = (/btih:([0-9a-f]{40})/i.exec(it.uri || '') || [])[1];
      if (!it.imdb || !isImdb(it.imdb)) return;
      Object.keys(map(it.positions)).forEach(i => {
        const t = Number(it.positions[i]), d = Number(map(it.durations)[i]);
        if (!(d > 0) || !(t >= 5)) return;
        const f = (Array.isArray(it.files) ? it.files : []).filter(x => x && String(x.index) === String(i))[0] || {};
        const ep = epOfName(f.name);
        const series = it.kind === 'tv';
        if (series && !ep) return;
        const videoId = series ? it.imdb + ':' + ep.season + ':' + ep.episode : it.imdb;
        const at = Number(map(it.played)[i]) || Number(it.at) || Date.now();
        if (all[videoId] && all[videoId].at >= at) return;
        const title = str(it.title), release = str(it.torrentName) || title;
        const stream = hash ? { infoHash: hash.toLowerCase(), name: '', title: release, behaviorHints: f.name ? { filename: String(f.name).split('/').pop() } : {} } : /^https?:/.test(str(it.uri)) ? { url: it.uri, name: '', title } : null;
        all[videoId] = { id: it.imdb, type: series ? 'series' : 'movie', name: str(it.titleName) || title, poster: str(it.poster), background: str(it.backdrop), logo: '',
          videoId, season: series ? ep.season : undefined, episode: series ? ep.episode : undefined, epTitle: '', still: '',
          t, d, at, stream, release, size: Number(f.size) || 0, seeders: Number(it.seeders) || 0 };
      });
    });
    pstore.set('history', all);
    kinds++;
  }
  // My List and what is liked are one list there, told apart by [list].
  const saved = rowsOf('saved');
  if (saved) {
    [['list', false], ['liked', true]].forEach(k => pstore.set(k[0], saved.filter(x => isImdb(x.imdb) && (x.list === 'favorite') === k[1])
      .map(x => ({ id: x.imdb, type: x.kind === 'tv' ? 'series' : 'movie', name: str(x.title), poster: str(x.poster), background: '', year: str(x.year), at: Number(x.at) || Date.now() }))));
    kinds++;
  }
  const log = read('watch-log');
  if (log && log.days && log.titles) {
    const days = {}, titles = {};
    Object.keys(map(log.days)).forEach(d => { if (/^\d{4}-\d\d-\d\d$/.test(d)) days[d] = numbers(log.days[d]); });
    Object.keys(map(log.titles)).forEach(id => { const x = map(log.titles[id]); titles[id] = { n: str(x.n), k: x.k === 'tv' ? 'tv' : 'movie' }; });
    pstore.set('watch-log', { base: Number(log.base) || 0, days, titles });
    kinds++;
  }
  // What was ticked watched (Marks.kt): films, and episodes as "season:episode" by title.
  const ticked = read('marked-watched');
  if (ticked) {
    const all = {}, now = Date.now(), eps = map(ticked.episodes);
    (Array.isArray(ticked.films) ? ticked.films : []).filter(isImdb).forEach(id => { all[id] = now; });
    Object.keys(eps).filter(isImdb).forEach(id => { if (Array.isArray(eps[id])) eps[id].forEach(e => { if (/^\d+:\d+$/.test(e)) all[id + ':' + e] = now; }); });
    pstore.set('marks', all);
    kinds++;
  }
  // How many episodes of a series were out when its page was last opened (New Episodes).
  const aired = read('aired-counts');
  if (aired) { pstore.set('aired-counts', numbers(aired)); kinds++; }
  const s = read('searches');
  if (Array.isArray(s)) { pstore.set('searches', s.filter(x => typeof x === 'string').slice(0, 6)); kinds++; }
  const genres = read('genres');
  const st = read('settings');
  const patch = {};
  if (Array.isArray(genres)) patch.genres = GENRES.filter(g => genres.indexOf(g) >= 0);
  if (st) {
    const has = k => st[k] !== undefined && st[k] !== null;
    if (has('prepareMb')) patch.prepareMb = [1, 4, 8, 16].reduce((a, b) => Math.abs(b - st.prepareMb) < Math.abs(a - st.prepareMb) ? b : a, 4);
    ['addTrackers', 'cinematic', 'artTint', 'autoSkipIntro', 'warmUp', 'episodeAlerts', 'partyOn', 'partySmooth', 'partyShowChat', 'partyShowReactions', 'hideWatched'].forEach(k => { if (typeof st[k] === 'boolean') patch[k] = st[k]; });
    if (Array.isArray(st.hiddenGrades)) patch.hiddenGrades = GRADES.filter(g => st.hiddenGrades.indexOf(g) >= 0);
    if (SIZE_CAPS.indexOf(st.maxSourceGb) >= 0) patch.maxSourceGb = st.maxSourceGb;
    if (has('subLang')) patch.subLang = phoneLang(st.subLang);
    if (has('audioLang')) patch.audioLang = phoneLang(st.audioLang);
    if (typeof st.partyName === 'string') patch.partyName = st.partyName.slice(0, 24);
    if (['ask', 'allow', 'off'].indexOf(st.partyAsks) >= 0) patch.partyAsks = st.partyAsks;
    if (has('partyHoldSec')) patch.partyWaitSec = [0, 30, 60, 120].reduce((a, b) => Math.abs(b - st.partyHoldSec) < Math.abs(a - st.partyHoldSec) ? b : a, 0);
    const scale = SCALES.filter(x => x[0] === st.playerScale || x[1] === st.playerScale)[0];
    if (scale) patch.playerScale = scale[0];
    // The phone's name for it and this app's. One it can't make out is as it comes.
    [['hideSounds'], ['askStillWatching', 'stillWatching'], ['contentWarnings'], ['hideSpoilers'], ['localDetails'], ['tintPages']].forEach(k => {
      const ours = k[1] || k[0];
      if (has(k[0])) patch[ours] = typeof st[k[0]] === 'boolean' ? st[k[0]] : DEFAULT_SETTINGS[ours];
    });
    if (has('subLang2')) patch.subLang2 = phoneLang(st.subLang2);
    if (['subSize', 'subColor', 'subBackground', 'subEdge', 'subRaise', 'subFont'].some(has)) patch.subtitles = {
      size: st.subSize in SUB_SIZES ? st.subSize : 'normal', yellow: st.subColor === 'yellow', box: st.subBackground === true,
      edge: st.subEdge in SUB_EDGES ? st.subEdge : 'outline', raise: st.subRaise in SUB_RAISES ? Number(st.subRaise) : 0,
      font: st.subFont in SUB_FONTS ? st.subFont : '' // the phone's own font file isn't on this TV
    };
    if (typeof st.accent === 'number') patch.accent = st.accent ? '#' + ('00000' + (st.accent & 0xFFFFFF).toString(16)).slice(-6).toUpperCase() : '';
    if (Array.isArray(st.addons)) {
      st.addons.forEach(x => {
        const base = x && typeof x.url === 'string' && addonBase(x.url);
        let a = null;
        try { a = base && toAddon(base, typeof x.manifest === 'string' ? JSON.parse(x.manifest) : x.manifest, x.on !== false); } catch (e) { /* not a manifest */ }
        if (!a) return;
        const at = addons.findIndex(y => y.url === base);
        if (at >= 0) addons[at] = a; else addons.push(a);
      });
      saveAddons();
    }
  }
  // Home's own order and what is hidden there: the phone's name for a row to this app's.
  const rowKeys = {};
  addonRows((theirs, ours) => { rowKeys[theirs] = ours; });
  ['homeOrder', 'homeHidden'].forEach(k => {
    const rows = read(k);
    if (Array.isArray(rows)) patch[k] = rows.filter(r => typeof r === 'string').map(r => {
      const p = /^shelf:(movie|tv):(.*)$/.exec(r);
      if (!p) return r === 'chart:tv' ? 'chart:series' : r;
      return rowKeys['shelf:' + p[1] + ':' + p[2]] || 'shelf:' + (p[1] === 'tv' ? 'series' : 'movie') + ':' + (p[2] === 'trending' ? '' : p[2]);
    });
  });
  if (Object.keys(patch).length) { setSettings(patch); kinds++; }
  if (!kinds) throw new Error('That backup is empty.');
  return kinds;
}
// Addons from the phone app: its whole list as JSON [{url, on}], or one link pasted.
function importAddonLinks(text) {
  let list = null;
  try { list = JSON.parse(text); } catch (e) { return Promise.resolve('That list didn’t read.'); }
  const links = (Array.isArray(list) ? list : []).filter(o => o && o.url);
  let copied = 0;
  return links.reduce((p, o) => p.then(() => addAddon(o.url).then(a => { if (o.on === false && a.on) { a.on = false; saveAddons(); } copied++; }, () => {})), Promise.resolve())
    .then(() => copied === links.length ? 'Copied ' + plural(copied, 'addon') + ' to the TV.' : 'Copied ' + copied + ' of ' + links.length + ' addons — the rest didn’t answer.');
}
