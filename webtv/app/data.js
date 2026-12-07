// What the Android TV app knows, for the web: Cinemeta's lists, addons, sources, history, My List,
// profiles, settings, the Stremio account and new-episode alerts. Same endpoints, same rules.
'use strict';
const CINEMETA = 'https://v3-cinemeta.strem.io';
const TOP = 'https://cinemeta-catalogs.strem.io/top/catalog';
const ANIME = 'https://anime-kitsu.strem.fun/catalog/series/kitsu-anime-trending.json';
const ANIME_TOP = 'https://anime-kitsu.strem.fun/catalog/series/kitsu-anime-rating';
const IMG = 'https://images.metahub.space';
const SUBTITLES_DEFAULT = 'https://opensubtitles-v3.strem.io';
const STREMIO_API = 'https://api.strem.io/api/';
const ANIME_GENRE = 'Anime';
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
const LANG_ALIASES = { pob: 'por', ptb: 'por', fra: 'fre', deu: 'ger', nld: 'dut', zho: 'chi', ell: 'gre', ron: 'rum', ces: 'cze', fas: 'per', msa: 'may', en: 'eng', es: 'spa', pt: 'por', fr: 'fre', de: 'ger', it: 'ita', ru: 'rus', ja: 'jpn', ko: 'kor', zh: 'chi', ar: 'ara', hi: 'hin', tr: 'tur', pl: 'pol', nl: 'dut' };
function langCode(c) { c = String(c || '').toLowerCase(); return LANG_ALIASES[c] || c; }
function langName(c) { c = langCode(c); const l = LANGS.filter(x => x[0] === c)[0]; return l ? l[1] : c ? c.toUpperCase() : 'Unknown'; }
const WATCHED_AT = 0.92;
const SUB_SIZES = { small: 20, normal: 26, large: 32, huge: 40 };

/* ---------- Art ---------- */
function isImdb(id) { return /^tt\d+/.test(id || ''); }
function posterOf(m) { return m.poster || (isImdb(m.id) ? IMG + '/poster/medium/' + m.id + '/img' : ''); }
function wideOf(m) { return m.background || (isImdb(m.id) ? IMG + '/background/medium/' + m.id + '/img' : '') || m.poster || ''; }
function logoOf(m) { return m.logo || (isImdb(m.id) ? IMG + '/logo/medium/' + m.id + '/img' : ''); }

/* ---------- Network with a memory: what came last time shows at once, offline included ---------- */
let online = true;
const memo = {};
function cached(url, ms) {
  if (memo[url]) return memo[url];
  const p = TV.getJSON(url, ms || 15000).then(r => { online = true; store.set('c.' + url, { at: Date.now(), r }); return r; }, e => {
    delete memo[url];
    const old = store.get('c.' + url, null);
    if (old) { online = false; return old.r; }
    throw e;
  });
  memo[url] = p;
  return p;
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
  return { url, name: m.name, on: on !== false, manifest: m, resources, catalogs };
}
let addons = store.get('addons', []).map(a => toAddon(a.url, a.manifest, a.on)).filter(Boolean);
function saveAddons() { store.set('addons', addons.map(a => ({ url: a.url, on: a.on, manifest: a.manifest }))); }
function serving(resource, type, id) {
  return addons.filter(a => a.on && a.resources.some(r => r.name === resource && r.types.indexOf(type) >= 0 && (!r.idPrefixes || r.idPrefixes.some(p => id.indexOf(p) === 0))));
}
function addAddon(raw) {
  const base = addonBase(raw);
  if (!base) return Promise.reject(new Error('That isn’t an addon link'));
  return TV.getJSON(base + '/manifest.json', 15000).then(m => {
    const a = toAddon(base, m);
    if (!a) throw new Error('That link isn’t an addon');
    const at = addons.findIndex(x => x.url === base);
    if (at >= 0) { a.on = addons[at].on; addons[at] = a; } else addons.push(a);
    saveAddons();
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
function byImdb(url, metas) {
  if (url.indexOf(TOP) && url.indexOf(CINEMETA) && url.indexOf('https://anime-kitsu.strem.fun/')) return metas;
  const seen = {};
  return metas.map(m => m.imdb_id && m.imdb_id !== m.id ? Object.assign({}, m, { id: m.imdb_id }) : m)
    .filter(m => isImdb(m.id) && m.poster && !seen[m.id] && (seen[m.id] = 1));
}
function catalog(url) { return cached(url).then(r => kidsOnly(byImdb(url, metasOf(r)))); }
function peekCatalog(url) { const r = peek(url); return r ? kidsOnly(byImdb(url, metasOf(r))) : null; }
// IMDb's best: read well down the popular list and rank that, as the TV app does.
function topRated(type, genre) {
  const pages = genre === ANIME_GENRE && type === 'series' ? [0, 1, 2, 3, 4].map(i => ANIME_TOP + '/skip=' + i * 20 + '.json')
    : [0, 1, 2, 3].map(i => TOP + '/' + type + '/top/' + (genre ? 'genre=' + enc(genre === ANIME_GENRE ? 'Animation' : genre) + '&' : '') + 'skip=' + i * 50 + '.json');
  return Promise.all(pages.map(u => cached(u).then(r => byImdb(u, metasOf(r)), () => []))).then(lists => {
    const seen = {};
    return [].concat.apply([], lists).filter(m => !seen[m.id] && (seen[m.id] = 1) && Number(m.imdbRating) > 0)
      .sort((a, b) => Number(b.imdbRating) - Number(a.imdbRating)).slice(0, 15);
  }).then(kidsOnly);
}
function searchAll(q) {
  const lists = [cached(CINEMETA + '/catalog/movie/top/search=' + enc(q) + '.json'), cached(CINEMETA + '/catalog/series/top/search=' + enc(q) + '.json')];
  addons.forEach(a => {
    if (!a.on || /cinemeta/.test(a.url)) return;
    a.catalogs.forEach(c => { if (c.search) lists.push(cached(a.url + '/catalog/' + c.type + '/' + enc(c.id) + '/search=' + enc(q) + '.json')); });
  });
  return Promise.all(lists.map(p => p.then(metasOf, () => []))).then(all => {
    const out = [], seen = {};
    for (let i = 0; i < 60; i++) all.forEach(l => { const m = l[i]; if (m && !seen[m.id]) { seen[m.id] = 1; out.push(m); } });
    return kidsOnly(out);
  });
}
function getMeta(type, id) {
  const tries = [];
  if (isImdb(id)) tries.push(CINEMETA);
  serving('meta', type, id).forEach(a => { if (!/cinemeta/.test(a.url)) tries.push(a.url); });
  // Saved before the Anime row went by IMDb id: Kitsu's own addon still knows it.
  if (/^kitsu:/.test(id)) tries.push('https://anime-kitsu.strem.fun');
  return tries.reduce((p, base) => p.then(m => m || cached(base + '/meta/' + type + '/' + enc(id) + '.json').then(r => r.meta, () => null)), Promise.resolve(null))
    .then(m => { if (!m) throw new Error('No details for this title'); m.type = m.type || type; return m; });
}
function episodesOf(m) {
  return (m.videos || []).filter(v => v.season != null && v.episode != null)
    .sort((a, b) => (a.season || 999) - (b.season || 999) || a.episode - b.episode);
}

/* ---------- Kids: family titles only ---------- */
let familyIds = null;
function kidsOn() { return !!(pstore.who && pstore.who.kids); }
function kidsOnly(list) {
  if (!kidsOn()) return list;
  return list.filter(m => (m.genres || m.genre || []).some(g => g === 'Family' || g === 'Animation') || (familyIds && familyIds[m.id]));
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
  if (/S\d{1,2}E\d{1,3}|\b\d{1,2}x\d{2}\b|\bE\d{2,3}\b|episode/i.test(s)) return 'Episode';
  if (/complete|collection|S\d{1,2}\s*-\s*S?\d{1,2}|seasons/i.test(s)) return 'Complete series';
  if (/\bS\d{1,2}\b|season/i.test(s)) return 'Season pack';
  return 'Episode';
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
      scope: scopeOf(release), direct: !hash && !!url, external: !hash && !url, text: label + ' ' + text
    };
  }).filter(Boolean);
}
// Best first, as Play takes the first: playable here, then quality, then the healthiest swarm.
const QRANK = { '1080p': 0, '4K': 1, '720p': 2, null: 3, CAM: 4 };
function rankHits(hits) {
  return hits.slice().sort((a, b) => (a.external - b.external) || (QRANK[a.quality] - QRANK[b.quality]) || (b.direct - a.direct) || (b.seeders - a.seeders));
}
function findSources(type, videoId, onSome) {
  const from = serving('stream', type, videoId);
  let all = [];
  return Promise.all(from.map(a => TV.getJSON(a.url + '/stream/' + type + '/' + enc(videoId) + '.json', 30000).then(r => {
    all = all.concat(toHits(r.streams, type, a));
    if (onSome) onSome(rankHits(all));
  }, () => {}))).then(() => ({ hits: rankHits(all), addons: from.length }));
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
const DEFAULT_SETTINGS = {
  genres: [], accent: '', audioLang: '', subLang: '', subtitles: { size: 'normal', yellow: false, box: false },
  homeOrder: [], homeHidden: [], episodeAlerts: true, prepareMb: 4, addTrackers: true, cacheCapMb: 0,
  playerScale: 'fit', artTint: true,
  partyOn: true, partyName: '', partyAsks: 'ask', partyWaitSec: 0, partyShowChat: true, partyShowReactions: true, partySmooth: true
};
function settings() {
  const s = pstore.get('settings', {});
  const out = {};
  for (const k in DEFAULT_SETTINGS) out[k] = s[k] !== undefined ? s[k] : DEFAULT_SETTINGS[k];
  return out;
}
function setSettings(patch) {
  const s = settings();
  for (const k in patch) s[k] = patch[k];
  pstore.set('settings', s);
  applyAccent();
  return s;
}
function applyAccent() {
  const c = settings().accent || '#E50914';
  const root = document.documentElement.style;
  root.setProperty('--accent', c);
  const n = parseInt(c.slice(1), 16), r = n >> 16 & 255, g = n >> 8 & 255, b = n & 255;
  root.setProperty('--accent-deep', 'rgb(' + Math.round(r * .55) + ',' + Math.round(g * .55) + ',' + Math.round(b * .55) + ')');
  root.setProperty('--accent-light', 'rgb(' + Math.round(r + (255 - r) * .5) + ',' + Math.round(g + (200 - g) * .5) + ',' + Math.round(b * .5 + 40) + ')');
  const light = (r * 299 + g * 587 + b * 114) / 1000 > 160;
  root.setProperty('--on-accent', light ? '#141414' : '#FFFFFF');
}

/* ---------- TMDB: suggestions (keys.js comes from the .env files at build time; none leaves this out) ---------- */
const KEY = window.KEYS || {};
const TMDB_APIS = ['https://api.themoviedb.org/3', 'https://api.tmdb.org/3'];
let tmdbOther = false; // some providers never resolve themoviedb.org: the other name from then on
function tmdb(path) {
  if (!KEY.TMDB_KEY) return Promise.reject(new Error('No TMDB key'));
  const q = path + (path.indexOf('?') >= 0 ? '&' : '?') + 'api_key=' + KEY.TMDB_KEY;
  const other = () => TV.getJSON(TMDB_APIS[1] + q, 15000).then(r => { tmdbOther = true; return r; });
  if (tmdbOther) return other();
  return TV.getJSON(TMDB_APIS[0] + q, 6000).catch(e => { if (/^HTTP/.test(e.message)) throw e; return other(); });
}
// Kept a week, as the Android app's TMDB answers are.
function kept(key, ms, make) {
  const k = 'k.' + key, o = store.get(k, null);
  if (o && Date.now() - o.at < ms) return Promise.resolve(o.v);
  return make().then(v => { store.set(k, { at: Date.now(), v }); return v; });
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

/* ---------- History: resume spots, keyed by video id ("tt1" a film, "tt1:1:2" an episode) ---------- */
function history() { return pstore.get('history', {}); }
function saveSpot(ctx, t, d) {
  if (!d || t < 5) return;
  const all = history();
  const m = ctx.meta;
  all[ctx.videoId] = {
    id: m.id, type: m.type, name: m.name, poster: posterOf(m), background: wideOf(m), logo: m.logo || '',
    videoId: ctx.videoId, season: ctx.season, episode: ctx.episode, epTitle: ctx.epTitle || '', still: ctx.still || '',
    t, d, at: Date.now(), stream: ctx.stream, release: ctx.hit ? ctx.hit.name : '', size: ctx.hit ? ctx.hit.size : 0, seeders: ctx.hit ? ctx.hit.seeders : 0
  };
  const keys = Object.keys(all).sort((a, b) => all[b].at - all[a].at);
  keys.slice(400).forEach(k => { delete all[k]; });
  pstore.set('history', all);
  if (t / d >= WATCHED_AT) {
    stremioWatched(m, ctx);
    if (!ctx.told) { ctx.told = true; syncAll('watched', [partsOf(ctx.videoId, m.type)], m.name); }
  }
}
function spotOf(videoId) { return history()[videoId] || null; }
function ratioOf(videoId) {
  const e = spotOf(videoId);
  if (marks()[videoId] || syncedEp(videoId)) return 1;
  return e ? e.t / e.d : 0;
}
function marks() { return pstore.get('marks', {}); }
function setMarked(ids, on) {
  const m = marks();
  ids.forEach(id => { if (on) m[id] = Date.now(); else delete m[id]; });
  pstore.set('marks', m);
  syncAll(on ? 'watched' : 'unwatched', ids.map(id => partsOf(id)));
}
function entries() { const all = history(); return Object.keys(all).map(k => all[k]).sort((a, b) => b.at - a.at); }
// One card per title: its latest spot.
function latestPerTitle() { const seen = {}; return entries().filter(e => !seen[e.id] && (seen[e.id] = 1)); }
function inProgress(e) { return e.t > 30 && e.t / e.d < WATCHED_AT; }
function continueWatching() { return latestPerTitle().filter(inProgress).slice(0, 20); }
function resumeStamp(e) { return [e.season != null ? epCode(e.season, e.episode) : null, leftLabel(e.d - e.t)].filter(Boolean).join('  ·  '); }
function clearHistory() { pstore.set('history', {}); }
function dropTitle(id) { const all = history(); Object.keys(all).forEach(k => { if (all[k].id === id) delete all[k]; }); pstore.set('history', all); }

/* ---------- My List ---------- */
function myList() { return pstore.get('list', []); }
function inList(id) { return myList().some(x => x.id === id) || syncedList().some(x => x.id === id); }
function toggleList(m) {
  let l = myList();
  const was = inList(m.id);
  if (was) l = l.filter(x => x.id !== m.id);
  else l.unshift({ id: m.id, type: m.type, name: m.name, poster: posterOf(m), background: wideOf(m), year: m.releaseInfo || m.year || '', at: Date.now() });
  pstore.set('list', l);
  stremioSaveLibrary(m, !was);
  syncAll('list', m, !was);
  if (was) stremioLib.list = stremioLib.list.filter(x => x.id !== m.id);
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

/* ---------- Stremio: link sign-in, addons, library both ways ---------- */
const stremioLib = { list: [], paused: [], films: {} };
function stremioAccount() { return pstore.get('stremio', null); }
function stremioCall(method, body) {
  const acct = stremioAccount();
  if (!acct) return Promise.reject(new Error('Not signed in'));
  body.authKey = acct.authKey;
  body.type = body.type || method.charAt(0).toUpperCase() + method.slice(1);
  return TV.postJSON(STREMIO_API + method, body, 30000).then(r => { if (r.error) throw new Error(r.error.message || 'Stremio refused'); return r.result; });
}
function stremioLoad() {
  stremioLib.list = []; stremioLib.paused = []; stremioLib.films = {};
  if (!stremioAccount()) return Promise.resolve();
  return stremioCall('datastoreGet', { collection: 'libraryItem', all: true, ids: [] }).then(items => {
    (items || []).forEach(it => {
      if (!it || !it._id || it.type === 'other') return;
      const st = it.state || {};
      const m = { id: it._id, type: it.type, name: it.name, poster: it.poster, background: it.background, year: it.year || '' };
      if (!it.removed && !it.temp) stremioLib.list.push(m);
      if (st.timeOffset > 0 && st.duration > 0 && st.timeOffset / st.duration < WATCHED_AT) {
        const ep = /:(\d+):(\d+)$/.exec(st.video_id || '');
        m.progress = st.timeOffset / st.duration * 100;
        m.ep = ep ? { season: Number(ep[1]), episode: Number(ep[2]) } : null;
        m.mtime = Date.parse(it._mtime) || 0;
        stremioLib.paused.push(m);
      }
      if (it.type === 'movie' && (st.timesWatched > 0 || st.flaggedWatched)) stremioLib.films[it._id] = 1;
    });
    stremioLib.paused.sort((a, b) => b.mtime - a.mtime);
  }, () => {});
}
function stremioSaveLibrary(m, keep) {
  if (!stremioAccount()) return;
  const now = new Date().toISOString();
  stremioCall('datastorePut', { collection: 'libraryItem', changes: [{ _id: m.id, name: m.name, type: m.type, poster: posterOf(m), posterShape: 'poster', removed: !keep, temp: false, _ctime: now, _mtime: now, state: {}, behaviorHints: { defaultVideoId: null } }] }).catch(() => {});
}
function stremioWatched(m) {
  if (m.type === 'movie') stremioLib.films[m.id] = 1;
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
function stremioPushAddons() {
  return stremioCall('addonCollectionGet', { update: true }).then(r => {
    const theirs = ((r && r.addons) || []).filter(x => x.flags && x.flags.protected);
    const mine = addons.map(a => ({ transportUrl: a.url + '/manifest.json', transportName: '', manifest: a.manifest, flags: {} }));
    return stremioCall('addonCollectionSet', { addons: theirs.concat(mine) }).then(() => mine.length);
  });
}

/* ---------- Inbox: new episodes of what you follow ---------- */
function inbox() { return pstore.get('inbox', []); }
function unread() { const at = pstore.get('readAt', 0); return inbox().filter(n => n.at > at).length; }
function episodeAlerts(onNew) {
  if (!settings().episodeAlerts || pstore.who.guest) return;
  const last = pstore.get('alertsAt', 0);
  const now = Date.now();
  if (now - last < 6 * 3600000) return;
  pstore.set('alertsAt', now);
  const follow = {};
  latestPerTitle().forEach(e => { if (e.type === 'series') follow[e.id] = e; });
  myList().forEach(x => { if (x.type === 'series') follow[x.id] = x; });
  Object.keys(follow).slice(0, 25).forEach(id => {
    getMeta('series', id).then(m => {
      const since = last || now - 7 * 86400000;
      episodesOf(m).forEach(v => {
        const at = Date.parse(v.released || v.firstAired || '');
        if (!(at > since && at <= now) || !v.season) return;
        const list = inbox();
        const key = 'ep:' + v.id;
        if (list.some(n => n.id === key)) return;
        list.unshift({ id: key, title: m.name, text: epCode(v.season, v.episode) + '  “' + (v.name || v.title || 'Episode ' + v.episode) + '” is out', at: now, link: { id: m.id, type: 'series' }, poster: posterOf(m) });
        pstore.set('inbox', list.slice(0, 100));
        if (onNew) onNew(m.name + ': new episode ' + epCode(v.season, v.episode));
      });
    }, () => {});
  });
}

/* ---------- Legal ---------- */
let legal = null;
function loadLegal() { return legal ? Promise.resolve(legal) : fetch('data/legal.json').then(r => r.json()).then(j => (legal = j)); }
