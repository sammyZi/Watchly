// The accounts a profile can sign in to besides Stremio: Nuvio (Nuvio.kt), and the tracking services Simkl and
// MDBList (Trackers.kt). Each pulls where films were left, what was finished and its library, and each is told
// what is played, finished, unticked and saved here. Per profile; the guest's are forgotten with the app.
'use strict';

/* ---------- What every account says, together (Trackers.kt's syncedNow) ---------- */
const nuvioLib = { list: [], paused: [], films: {}, episodes: {}, finishedAt: {} };
const trackLib = { films: {}, episodes: {} };
function syncedList() { const seen = {}; return stremioLib.list.concat(nuvioLib.list).filter(m => !seen[m.id] && (seen[m.id] = 1)); }
function syncedPaused() { const seen = {}; return stremioLib.paused.concat(nuvioLib.paused).sort((a, b) => b.mtime - a.mtime).filter(m => !seen[m.id] && (seen[m.id] = 1)); }
function syncedFilm(id) { return !!(stremioLib.films[id] || nuvioLib.films[id] || trackLib.films[id]); }
// "tt1:1:2": an episode some account has as watched.
function syncedEp(videoId) {
  const p = /^(tt\d+):(\d+):(\d+)$/.exec(videoId || '');
  if (!p) return syncedFilm(videoId);
  const k = p[2] + ':' + p[3];
  return !!((stremioLib.episodes[p[1]] || {})[k] || (nuvioLib.episodes[p[1]] || {})[k] || (trackLib.episodes[p[1]] || {})[k]);
}
// A video id as the accounts take it.
function partsOf(videoId, type) {
  const p = /^(tt\d+):(\d+):(\d+)$/.exec(videoId || '');
  return p ? { imdb: p[1], type: 'series', ep: { season: Number(p[2]), episode: Number(p[3]) } } : { imdb: videoId, type: type || 'movie', ep: null };
}
function sameEp(p, e) { return p.ep ? p.ep.season === e.season && p.ep.episode === e.episode : e.season == null; }
// [e], left part-way here, was finished on another device since; or its series gone on with there: the episode left here
// watched, and another part-way (Stremio.kt's finishedSince).
function finishedSince(e) {
  return Math.max(stremioLib.finishedAt[e.id] || 0, nuvioLib.finishedAt[e.id] || 0) > e.at
    || (e.season != null && syncedEp(e.videoId) && syncedPaused().some(p => p.id === e.id && p.ep && !sameEp(p, e) && p.mtime > e.at));
}
// Within this of each other both are this TV's own stop, kept here and sent there; and clocks differ a little. Calibration knob.
const SPOT_SLACK_MS = 30000;
// Left here, then gone on with on another device: that later spot is this TV's too, or Resume went back to its own old one
// (Stremio.kt's newerElsewhere).
function takeNewerSpots(paused) {
  const all = history(), newer = paused.filter(p => {
    const e = all[p.ep ? p.id + ':' + p.ep.season + ':' + p.ep.episode : p.id];
    if (!e || !(p.t > 0) || p.mtime <= e.at + SPOT_SLACK_MS || Math.abs(p.t - e.t) < 1) return false;
    [e].concat(Object.values(e.releases || {}).sort((a, b) => b.at - a.at).slice(0, 1)).forEach(x => { x.t = p.t; x.at = p.mtime; }); // the release last played with it
    return true;
  });
  if (newer.length) pstore.set('history', all);
}
const syncers = []; // { spot(ctx, t, d), watched(items, m), unwatched(items, m), list(m, on) }
function syncAll(what, a, b, c) { syncers.forEach(s => { try { if (s[what]) s[what](a, b, c); } catch (e) { /* one account down never troubles the rest */ } }); }

function timed(p, ms) { return Promise.race([p, new Promise((_, no) => setTimeout(() => no(new Error('Timed out')), ms || 30000))]); }

/* ---------- Nuvio: its public API (nuvio.tv/docs), email and password — it has no link code ---------- */
const NUVIO = 'https://api.nuvio.tv';
const NUVIO_KEY = 'sb_publishable_1Clq8rlTVACkdcZuqr6_AD__xUUC_EN'; // Nuvio's publishable key, in its API docs for public clients
const NPAGE = 500;
let nuvioPending = null;
function nuvioSession() { return pstore.get('nuvio', null); }
function nuvioHeaders(s) { const hd = { apikey: NUVIO_KEY, 'Content-Type': 'application/json' }; if (s) hd.Authorization = 'Bearer ' + s.access; return hd; }
function nuvioFetch(path, s, body, method) {
  return timed(fetch(NUVIO + path, { method: method || 'POST', headers: nuvioHeaders(s), body: method === 'GET' ? undefined : JSON.stringify(body || {}) }).then(r => r.text().then(t => {
    let j = null;
    try { j = t ? JSON.parse(t) : null; } catch (e) { /* not JSON */ }
    if (!r.ok) {
      const mins = Math.max(1, Math.ceil((Number(r.headers.get('retry-after')) || 60) / 60));
      const e = new Error(r.status === 429 ? 'Nuvio has paused sign-ins from your network after too many tries — try again in ' + plural(mins, 'minute') + '.'
        : (j && (j.msg || j.error_description || j.message)) || 'Nuvio answered ' + r.status);
      e.code = r.status;
      throw e;
    }
    return j;
  })));
}
function nuvioParse(j, email) { return { access: j.access_token, refresh: j.refresh_token, expires: Date.now() + (j.expires_in || 3600) * 1000, email: (j.user && j.user.email) || email }; }
function nuvioForget() { nuvioPending = null; nuvioLib.list = []; nuvioLib.paused = []; nuvioLib.films = {}; nuvioLib.episodes = {}; nuvioLib.finishedAt = {}; }
function nuvioSave(s) {
  pstore.set('nuvio', s);
  if (!s) { nuvioForget(); nuvioBox.clear(pstore.who); } // the next account signed in to is not the one these were for
}
// Signed in: the account's profiles come back; with one it is chosen here, with more the caller asks which.
function nuvioSignIn(email, password) {
  const owner = pstore.who;
  return nuvioFetch('/auth/v1/token?grant_type=password', null, { email: email.trim(), password }).then(j => {
    const s = nuvioParse(j, email.trim());
    return nuvioFetch('/rest/v1/rpc/sync_pull_profiles', s, {}).catch(() => []).then(list => {
      const all = (list || []).map(p => ({ index: p.profile_index || 1, name: p.name || 'Profile ' + (p.profile_index || 1), colour: p.avatar_color_hex, primaryAddons: !!p.uses_primary_addons })).sort((a, b) => a.index - b.index);
      if (owner !== pstore.who) return []; // the profile was switched meanwhile: not the new one's account
      nuvioPending = s;
      if (all.length <= 1) return nuvioChoose(all[0] || { index: 1, name: 'Main', primaryAddons: false }).then(() => all);
      return all;
    });
  });
}
function nuvioProfiles() {
  return nuvioRpc('sync_pull_profiles', {}, false).then(list => (list || []).map(p => ({ index: p.profile_index || 1, name: p.name || 'Profile ' + (p.profile_index || 1), colour: p.avatar_color_hex, primaryAddons: !!p.uses_primary_addons })).sort((a, b) => a.index - b.index));
}
// Watch as [p]: its library and where films were left are pulled, and its addons come across.
function nuvioChoose(p) {
  const s = nuvioPending || nuvioSession();
  if (!s) return Promise.resolve(0);
  nuvioPending = null;
  nuvioSave(Object.assign({}, s, { profile: p.index, addons: p.primaryAddons ? 1 : p.index, profileName: p.name }));
  return nuvioLoad().then(() => nuvioImportAddons()).catch(() => 0);
}
function nuvioSignOut() {
  const s = nuvioSession();
  nuvioSave(null);
  if (s) nuvioFetch('/auth/v1/logout', s, {}).catch(() => {});
}
// The profile was switched while its sign-in was being renewed: kept for the one that asked, whose old refresh token is
// spent, and never put in the new one's place. Null: whoever asked for it has gone.
function keepFor(owner, key, s) { if (owner && !owner.guest) store.set('p.' + owner.id + '.' + key, s); return null; }
// A refresh token is good for one renewal: two requests renewing at once, the second was refused and signed the viewer
// out. So everyone waiting on the same token shares the one renewal.
const renewing = {};
function renewOnce(refresh, renew) {
  const done = () => { delete renewing[refresh]; };
  if (!renewing[refresh]) { renewing[refresh] = renew(); renewing[refresh].then(done, done); }
  return renewing[refresh];
}
// A refused refresh means the session was ended there: signed out here too. [used]: the one just refused, or about to run out.
function nuvioRefreshed(used) {
  const old = nuvioSession(), owner = pstore.who;
  if (!old) return Promise.resolve(null);
  if (old.access !== used.access) return Promise.resolve(old); // renewed by another request meanwhile
  return renewOnce(old.refresh, () => nuvioFetch('/auth/v1/token?grant_type=refresh_token', null, { refresh_token: old.refresh }).then(j => {
    const n = nuvioParse(j, old.email);
    const s = Object.assign({}, old, { access: n.access, refresh: n.refresh, expires: n.expires });
    if (owner !== pstore.who) return keepFor(owner, 'nuvio', s);
    nuvioSave(s);
    return s;
  }, e => { if ((e.code === 400 || e.code === 401) && owner === pstore.who) nuvioSave(null); return null; }));
}
function nuvioAuthed(call) {
  const now = nuvioSession(), owner = pstore.who;
  if (!now) return Promise.resolve(null);
  return (now.expires - Date.now() < 60000 ? nuvioRefreshed(now) : Promise.resolve(now)).then(s => {
    if (!s) return null;
    return call(s).catch(e => { if (e.code !== 401 || owner !== pstore.who) throw e; return nuvioRefreshed(s).then(again => again ? call(again) : null); });
  });
}
function nuvioRpc(name, body, profiled) {
  return nuvioAuthed(s => { if (profiled !== false) body.p_profile_id = s.profile; return nuvioFetch('/rest/v1/rpc/' + name, s, body); });
}
// [[name, body]] told in the background: what doesn't go through waits. Each says which of the account's profiles it is
// for: another may be chosen by the time it goes. A row of a profile switched away from waits until it is back.
const nuvioBox = outbox('nuvio-queue', (row, who) => who !== pstore.who ? Promise.reject(new Error('not now'))
  : nuvioAuthed(s => nuvioFetch('/rest/v1/rpc/' + row.name, s, row.body).then(() => true)).then(ok => { if (!ok) throw new Error('not now'); }));
function nuvioSend(calls) {
  const profile = nuvioSession().profile;
  nuvioBox.add(pstore.who, calls.map(c => ({ name: c[0], body: Object.assign({ p_profile_id: profile }, c[1]) })));
}
// Back online, or back to the app: what couldn't be sent goes.
function sendWaiting() { if (pstore.who) [stremioBox, nuvioBox].forEach(b => b.flush(pstore.who).catch(() => {})); }
function nuvioPages(get) {
  const all = [];
  const step = i => get(i).then(page => { if (page == null) return null; page.forEach(x => all.push(x)); return page.length < NPAGE || i >= 39 ? all : step(i + 1); });
  return step(0);
}
function nuvioLoad() {
  nuvioForget(); // what is there may be the last profile's
  if (!nuvioSession()) return Promise.resolve();
  const owner = pstore.who;
  // What waits goes first, or what comes back undoes what was changed here with no network.
  return nuvioBox.flush(owner).then(() => owner !== pstore.who ? [] : Promise.all([
    nuvioRpc('sync_pull_watch_progress', { p_limit: 200 }),
    nuvioPages(i => nuvioRpc('sync_pull_watched_items', { p_page: i + 1, p_page_size: NPAGE })),
    nuvioPages(i => nuvioRpc('sync_pull_library', { p_limit: NPAGE, p_offset: i * NPAGE }))
  ])).then(r => {
    if (owner !== pstore.who) return;
    const tt = x => String(x.content_id || '').indexOf('tt') === 0;
    const lib = (r[2] || []).filter(tt), names = {}, finished = {};
    lib.forEach(x => { names[x.content_id] = x.name; });
    nuvioLib.films = {}; nuvioLib.episodes = {};
    (r[1] || []).filter(tt).forEach(w => {
      if (w.content_type === 'movie') nuvioLib.films[w.content_id] = 1;
      else if (w.season != null && w.episode != null) (nuvioLib.episodes[w.content_id] = nuvioLib.episodes[w.content_id] || {})[w.season + ':' + w.episode] = 1;
      finished[w.content_id] = Math.max(finished[w.content_id] || 0, w.watched_at || 0);
    });
    nuvioLib.paused = (r[0] || []).filter(tt).map(p => {
      if (!(p.duration > 0)) return null;
      const part = p.position / p.duration;
      if (part < 0.02 || part >= WATCHED_AT) return null;
      const series = p.content_type !== 'movie';
      const vm = /:(\d+):(\d+)$/.exec(p.video_id || '');
      const ep = p.season != null && p.episode != null ? { season: p.season, episode: p.episode } : vm ? { season: Number(vm[1]), episode: Number(vm[2]) } : null;
      if (series && !ep) return null;
      return { id: p.content_id, type: series ? 'series' : 'movie', name: names[p.content_id] || '', progress: part * 100, ep: series ? ep : null, mtime: p.last_watched || 0, t: p.position / 1000 };
    }).filter(Boolean).sort((a, b) => b.mtime - a.mtime);
    nuvioLib.paused.forEach(p => { if ((finished[p.id] || 0) < p.mtime) delete finished[p.id]; }); // left part-way since
    nuvioLib.finishedAt = finished;
    takeNewerSpots(nuvioLib.paused);
    nuvioLib.list = lib.map(x => ({ id: x.content_id, type: x.content_type === 'movie' ? 'movie' : 'series', name: x.name, poster: x.poster, year: x.release_info || '', at: x.added_at || 0 })).sort((a, b) => b.at - a.at);
    // Names Nuvio's progress rows lack, from the catalogue.
    return Promise.all(nuvioLib.paused.filter(p => !p.name).slice(0, 20).map(p => getMeta(p.type, p.id).then(m => { p.name = m.name; p.background = m.background; }, () => {})))
      .then(() => owner === pstore.who ? nuvioBacklog() : null);
  }).catch(() => {});
}
// What this TV played or ticked that the Nuvio profile hasn't got: sent on every open (nuvioBacklog, markedBacklog).
function nuvioBacklog() {
  const watched = [], progress = [], owner = pstore.who;
  latestPerTitle().forEach(e => {
    if (!isImdb(e.id) || !e.d) return;
    const r = e.t / e.d, ep = e.season != null ? { season: e.season, episode: e.episode } : null;
    const row = { content_id: e.id, content_type: ep ? 'series' : 'movie' };
    if (ep) { row.season = ep.season; row.episode = ep.episode; }
    const seen = ep ? (nuvioLib.episodes[e.id] || {})[ep.season + ':' + ep.episode] : nuvioLib.films[e.id];
    if (r >= WATCHED_AT) {
      if (seen) return;
      row.title = e.name; row.watched_at = e.at;
      watched.push(row);
    // Nor one finished on another device since: the old spot would put it back in Continue Watching there.
    } else if (r >= 0.02 && !nuvioLib.paused.some(p => p.id === e.id && sameEp(p, e) && p.mtime >= e.at - SPOT_SLACK_MS) && !(seen && nuvioLib.finishedAt[e.id] >= e.at)) {
      row.video_id = e.videoId; row.position = Math.round(e.t * 1000); row.duration = Math.round(e.d * 1000); row.last_watched = e.at;
      progress.push(row);
    }
  });
  Object.keys(marks()).forEach(vid => {
    const x = partsOf(vid);
    if (!isImdb(x.imdb) || (x.ep ? (nuvioLib.episodes[x.imdb] || {})[x.ep.season + ':' + x.ep.episode] : nuvioLib.films[x.imdb])) return;
    const row = { content_id: x.imdb, content_type: x.ep ? 'series' : 'movie', title: x.imdb, watched_at: marks()[vid] };
    if (x.ep) { row.season = x.ep.season; row.episode = x.ep.episode; }
    watched.push(row);
  });
  return nuvioPushWatched(watched).then(() => progress.length && owner === pstore.who ? nuvioRpc('sync_push_watch_progress', { p_entries: progress }) : null).catch(() => {});
}
function nuvioKey(r) { return r.season != null ? r.content_id + '_s' + r.season + 'e' + r.episode : r.content_id; }
// Watched rows, 500 to a call as Nuvio's own clients send them, and each no longer part-way there either.
function nuvioWatchedCalls(rows) {
  const calls = [];
  for (let i = 0; i < rows.length; i += NPAGE) {
    const some = rows.slice(i, i + NPAGE);
    calls.push(['sync_push_watched_items', { p_items: some }], ['sync_delete_watch_progress', { p_keys: some.map(nuvioKey) }]);
  }
  return calls;
}
function nuvioPushWatched(rows) {
  const owner = pstore.who; // not to the account of a profile switched to
  return nuvioWatchedCalls(rows).reduce((p, c) => p.then(() => owner === pstore.who ? nuvioRpc(c[0], c[1]) : null), Promise.resolve());
}
function nuvioImportAddons() {
  return nuvioAuthed(s => nuvioFetch('/rest/v1/addons?select=url,enabled&profile_id=eq.' + s.addons + '&order=sort_order', s, null, 'GET')).then(rows => {
    let added = 0;
    return Promise.all((rows || []).map(row => {
      const base = addonBase(row.url || '');
      if (!base || /cinemeta/.test(base) || addons.some(a => a.url === base)) return null;
      return addAddon(base).then(() => { added++; }, () => {});
    })).then(() => added);
  });
}
/* ---------- Simkl and MDBList (Trackers.kt): a device code signs in, a saved queue sends what was finished ---------- */
const HISTORY_BATCH = 500, RATE_LIMIT_WAIT_MS = 30000;
function formBody(o) { return Object.keys(o).map(k => encodeURIComponent(k) + '=' + encodeURIComponent(o[k])).join('&'); }
// { status, json } for any answer; a network failure rejects.
function trackFetch(url, o) {
  return timed(fetch(url, o).then(r => r.text().then(t => { let j = null; try { j = t ? JSON.parse(t) : null; } catch (e) { /* not JSON */ } return { status: r.status, ok: r.ok, json: j }; })), o && o.ms);
}
// The film, or the episodes 500 to a body, each body one show with its seasons: what /sync/history and /sync/watched take.
function historyBodies(imdb, eps, at, anime) {
  const out = [];
  if (eps.indexOf(null) >= 0) out.push({ movies: [{ ids: { imdb }, watched_at: at }] });
  const list = eps.filter(Boolean);
  for (let i = 0; i < list.length; i += HISTORY_BATCH) {
    const seasons = {};
    list.slice(i, i + HISTORY_BATCH).forEach(e => { (seasons[e.season] = seasons[e.season] || []).push({ number: e.episode, watched_at: at }); });
    const show = { ids: { imdb }, seasons: Object.keys(seasons).map(s => ({ number: Number(s), episodes: seasons[s] })) };
    if (anime) show.use_tvdb_anime_seasons = true;
    out.push({ shows: [show] });
  }
  return out;
}
function addEp(lib, imdb, s, e) { (lib.episodes[imdb] = lib.episodes[imdb] || {})[s + ':' + e] = 1; }
// The names of what a tracker has, for the Library's Watched and the stats.
function nameOf(lib, imdb, media) { if (media.title && lib.names) lib.names[imdb] = media.title; }
function parseSimkl(j, lib) {
  ['movies', 'shows', 'anime'].forEach(type => ((j && j[type]) || []).forEach(item => {
    const media = item.movie || item.show, imdb = media && media.ids && media.ids.imdb;
    if (!imdb) return;
    nameOf(lib, imdb, media);
    if (type === 'movies' || item.anime_type === 'movie') { if (item.status === 'completed') lib.films[imdb] = 1; return; }
    (item.seasons || []).forEach(s => (s.episodes || []).forEach(e => {
      if (e.watched === false) return;
      if (e.tvdb) addEp(lib, imdb, e.tvdb.season, e.tvdb.episode); else addEp(lib, imdb, s.number, e.number);
    }));
  }));
}
function parseMdblist(j, lib) {
  ((j && j.movies) || []).forEach(row => { const imdb = row.movie && row.movie.ids && row.movie.ids.imdb; if (imdb) { lib.films[imdb] = 1; nameOf(lib, imdb, row.movie); } });
  ((j && j.episodes) || []).forEach(row => {
    const e = row.episode, imdb = e && e.show && e.show.ids && e.show.ids.imdb;
    if (imdb) { addEp(lib, imdb, e.season, e.number); nameOf(lib, imdb, e.show); }
  });
  return j && j.pagination && j.pagination.next_cursor;
}
function makeTracker(c) {
  const key = c.name.toLowerCase();
  const t = { name: c.name, site: c.site, lib: { films: {}, episodes: {} }, clientId: KEY[c.keyName] || '' };
  let flushing = false;
  const url = path => c.api + path + (c.simkl ? (path.indexOf('?') >= 0 ? '&' : '?') + 'client_id=' + encodeURIComponent(t.clientId) + '&app-name=watchly&app-version=2' : '');
  const post = (path, form) => trackFetch(url(path), { method: 'POST', headers: { 'Content-Type': 'application/x-www-form-urlencoded', Accept: 'application/json' }, body: formBody(form) });
  const tokens = () => pstore.get(key, null);
  function save(next) {
    pstore.set(key, next);
    if (!next) { t.lib = { films: {}, episodes: {} }; ['-queue', '-library', '-activities'].forEach(s => pstore.set(key + s, null)); }
    mergeTrackers();
  }
  function parseTokens(j) { return j && j.access_token ? { access: j.access_token, refresh: j.refresh_token || null, expires: Date.now() + (j.expires_in || 7 * 86400) * 1000 } : null; }
  t.connected = () => !!tokens();
  t.load = () => { const l = tokens() && pstore.get(key + '-library', null); t.lib = l || { films: {}, episodes: {} }; mergeTrackers(); flush(); t.pull(); };
  t.start = () => post(c.device, { client_id: t.clientId, scope: c.scope }).then(r => {
    if (!r.ok || !r.json || !r.json.user_code) throw new Error('Couldn’t reach ' + c.name + '.');
    const o = r.json;
    return { device: o.device_code, user: o.user_code, uri: o.verification_uri, full: o.verification_uri_complete || o.verification_uri, expires: o.expires_in || 300, interval: o.interval || 5 };
  });
  // Polls until approved (true), or refused or out of time (false); [live]() false stops it.
  t.await = (code, live) => {
    const deadline = Date.now() + code.expires * 1000;
    let wait = code.interval;
    const step = () => new Promise(ok => setTimeout(ok, wait * 1000)).then(() => {
      if (!live() || Date.now() > deadline) return false;
      return post(c.token, { grant_type: 'urn:ietf:params:oauth:grant-type:device_code', client_id: t.clientId, device_code: code.device }).then(r => {
        const tk = r.ok && parseTokens(r.json);
        if (tk) { if (!live()) return false; save(tk); t.pull(); return true; }
        const err = r.json && r.json.error;
        if (err === 'slow_down') wait += 5;
        if (['access_denied', 'expired_token', 'invalid_client', 'invalid_grant'].indexOf(err) >= 0) return false;
        return step();
      }, () => step());
    });
    return step();
  };
  t.disconnect = () => {
    const gone = tokens();
    if (!gone) return;
    save(null);
    post(c.revoke, { token: gone.access, client_id: t.clientId }).catch(() => {});
  };
  // A refused refresh means the app was taken away there: signed out here too.
  function refreshed(used) {
    const old = tokens(), owner = pstore.who;
    if (!old) return Promise.resolve(null);
    if (old.access !== used.access) return Promise.resolve(old); // renewed by another request meanwhile
    if (!old.refresh) { save(null); return Promise.resolve(null); }
    return renewOnce(old.refresh, () => post(c.token, { grant_type: 'refresh_token', client_id: t.clientId, refresh_token: old.refresh }).then(r => {
      const tk = r.ok && parseTokens(r.json);
      if (!tk) { if ((r.status === 400 || r.status === 401) && owner === pstore.who) save(null); return null; }
      if (!tk.refresh) tk.refresh = old.refresh;
      if (owner !== pstore.who) return keepFor(owner, key, tk);
      save(tk);
      return tk;
    }));
  }
  function authed(call) {
    const now = tokens(), owner = pstore.who;
    if (!now) return Promise.resolve(null);
    return (now.expires - Date.now() < 86400000 ? refreshed(now) : Promise.resolve(now)).then(tk => {
      if (!tk) return null;
      // Refused after a switch: the tokens held now are another profile's.
      return call(tk).then(r => r.status === 401 ? owner !== pstore.who ? null : refreshed(tk).then(again => again ? call(again) : null) : r);
    });
  }
  const send = (tk, path, body) => trackFetch(url(path), { method: body === undefined ? 'GET' : 'POST', ms: 60000, headers: { Authorization: 'Bearer ' + tk.access, 'Content-Type': 'application/json' }, body: body === undefined ? undefined : body });
  const queued = () => pstore.get(key + '-queue', []);
  // Sends the queue in order; no network or a busy service leaves the rest for next time.
  function flush() {
    if (flushing || !tokens()) return;
    flushing = true;
    const owner = pstore.who;
    // The queue is the current profile's: after a switch its first watch, never sent, would go. The one just sent stays
    // in its own and is sent twice, which these services take as one. The new profile's was turned away meanwhile.
    const switched = () => { if (owner === pstore.who) return false; flushing = false; flush(); return true; };
    const next = () => {
      if (switched()) return;
      const body = queued()[0];
      if (!body) { flushing = false; return; }
      const path = body.charAt(0) === '-' ? c.history + '/remove' : c.history;
      authed(tk => send(tk, path, body.replace(/^-/, ''))).then(r => {
        if (switched()) return;
        if (!r) { flushing = false; return; }
        if (r.status === 429) { setTimeout(next, RATE_LIMIT_WAIT_MS); return; }
        if (r.status >= 500) { flushing = false; return; }
        pstore.set(key + '-queue', queued().slice(1)); // sent, or refused for good
        next();
      }, () => { if (!switched()) flushing = false; });
    };
    next();
  }
  const get = t.get = path => authed(tk => send(tk, path)).then(r => { if (!r || !r.ok) throw new Error(c.name + ' answered ' + (r ? r.status : 'signed out')); return r.json; });
  // What is watched there: asked only when its activities moved, as both services require.
  t.pull = () => {
    if (!tokens()) return;
    const owner = pstore.who;
    get(c.activities).then(act => {
      const a = JSON.stringify(act);
      if (owner !== pstore.who) return;
      if (a === pstore.get(key + '-activities', null) && t.lib.names) return; // kept from before the names were: asked once more
      const lib = { films: {}, episodes: {}, names: {} };
      return c.read(get, lib).then(() => {
        if (!tokens() || owner !== pstore.who) return;
        t.lib = lib;
        pstore.set(key + '-library', lib);
        pstore.set(key + '-activities', a);
        mergeTrackers();
      });
    }).catch(() => {});
  };
  function queue(bodies) { if (!tokens() || !bodies.length) return; pstore.set(key + '-queue', queued().concat(bodies)); flush(); }
  t.syncer = {
    watched(items) { groupByTitle(items).forEach(g => queue(historyBodies(g.imdb, g.eps, new Date().toISOString(), c.simkl).map(b => JSON.stringify(b)))); },
    unwatched(items) {
      groupByTitle(items).forEach(g => {
        g.eps.forEach(e => { if (e) delete (t.lib.episodes[g.imdb] || {})[e.season + ':' + e.episode]; else delete t.lib.films[g.imdb]; });
        queue(historyBodies(g.imdb, g.eps, null, c.simkl).map(b => '-' + JSON.stringify(b)));
      });
      mergeTrackers();
    }
  };
  return t;
}
function groupByTitle(items) {
  const by = {};
  items.filter(x => isImdb(x.imdb)).forEach(x => { (by[x.imdb] = by[x.imdb] || []).push(x.ep); });
  return Object.keys(by).map(imdb => ({ imdb, eps: by[imdb] }));
}
const TRACKERS = [
  makeTracker({ name: 'Simkl', site: 'simkl.com', keyName: 'SIMKL_CLIENT_ID', api: 'https://api.simkl.com', device: '/oauth2/device', token: '/oauth2/token', revoke: '/oauth2/revoke', history: '/sync/history', activities: '/sync/activities', scope: 'media:read media:write', simkl: true,
    read: (get, lib) => Promise.all([
      get('/sync/all-items/movies/completed?extended=ids_only'),
      get('/sync/all-items/shows?extended=full&include_all_episodes=yes'),
      get('/sync/all-items/anime?extended=full_anime_seasons&include_all_episodes=yes')
    ]).then(all => all.forEach(j => parseSimkl(j, lib))) }),
  makeTracker({ name: 'MDBList', site: 'mdblist.com', keyName: 'MDBLIST_CLIENT_ID', api: 'https://api.mdblist.com', device: '/oauth/device-authorization/', token: '/oauth/token/', revoke: '/oauth/revoke_token/', history: '/sync/watched', activities: '/sync/last_activities', scope: 'write',
    read: (get, lib) => {
      const pages = (type, cursor, n) => get('/sync/watched?mediatype=' + type + '&limit=1000' + (cursor ? '&cursor=' + encodeURIComponent(cursor) : '')).then(j => {
        const next = parseMdblist(j, lib);
        return next && n < 30 ? pages(type, next, n + 1) : null;
      });
      return pages('movie', null, 1).then(() => pages('episode', null, 1));
    } })
];
/* Every other site's score for a title, through the MDBList account (Trackers.kt's siteRatings) */
// MDBList's word for a site: its name, where its logo is from, whether the score is a percentage, and whether it is the viewers'.
const RATING_SITES = {
  tomatoes: ['Rotten Tomatoes', 'rottentomatoes.com', true], popcorn: ['RT Audience', 'rottentomatoes.com', true, true],
  metacritic: ['Metacritic', 'metacritic.com'], metacriticuser: ['Metacritic Users', 'metacritic.com', false, true],
  letterboxd: ['Letterboxd', 'letterboxd.com'], trakt: ['Trakt', 'trakt.tv', true], tmdb: ['TMDB', 'themoviedb.org', true],
  myanimelist: ['MyAnimeList', 'myanimelist.net'], rogerebert: ['Roger Ebert', 'rogerebert.com']
};
function parseSiteRatings(j) {
  const got = {};
  ((j && j.ratings) || []).forEach(r => { got[r.source] = Number(r.value); });
  return Object.keys(RATING_SITES).filter(k => got[k] > 0).map(k => {
    const s = RATING_SITES[k], v = got[k];
    return { site: s[0], domain: s[1], score: (v % 1 ? v.toFixed(1) : String(v)) + (s[2] ? '%' : ''), audience: !!s[3] };
  });
}
const siteScores = {}; // for as long as the app is open
function ratesSites() { return TRACKERS[1].connected(); }
function siteRatings(imdb, type) {
  if (!ratesSites() || !isImdb(imdb)) return Promise.resolve([]);
  if (siteScores[imdb]) return Promise.resolve(siteScores[imdb]);
  return TRACKERS[1].get('/imdb/' + (type === 'series' ? 'show' : 'movie') + '/' + imdb).then(j => (siteScores[imdb] = parseSiteRatings(j)), () => []);
}

/* ---------- AniList (AniList.kt), for anime: signed in from the phone, which sends its own sign-in ---------- */
// AniList has its own ids and an entry per season, often per half of one (cours); the app goes by IMDb and seasons.
// Fribb's anime-lists ties them: the entry, its IMDb title and its TVDB season. Kept a week as lines.
const ANILIST_API = 'https://graphql.anilist.co';
const ANILIST_MAP = 'https://raw.githubusercontent.com/Fribb/anime-lists/master/anime-list-mini.json';
const ANILIST_WAIT_MS = 60000; // calibration knob: AniList's rate limit resets each minute
const AniList = { lib: { films: {}, episodes: {}, upNext: [], seen: [] }, byImdb: null, byId: null, parts: {}, flushing: false, mapping: null, onChange: null, unread: 0 /* AniList's own count of its notifications */ };
function aniTokens() { const t = pstore.get('anilist', null); return t && t.expires > Date.now() ? t : null; }
function aniIsFilm(a) { return a.type === 'MOVIE'; }
function aniIsSeries(a) { return a.type === 'TV' || a.type === 'TV_SHORT' || a.type === 'ONA'; }
function aniGql(query, variables, token) {
  token = token || (aniTokens() || {}).access;
  const headers = { 'Content-Type': 'application/json', Accept: 'application/json' };
  if (token) headers.Authorization = 'Bearer ' + token;
  return trackFetch(ANILIST_API, { method: 'POST', headers, body: JSON.stringify({ query, variables: variables || {} }), ms: 30000 }).then(r => {
    const why = r.json && r.json.errors && r.json.errors[0] && r.json.errors[0].message;
    if (!r.ok || why) {
      // A token taken away on AniList's side: signed out here too, so it asks again.
      if ((r.status === 401 || /token/i.test(why || '')) && token && aniTokens() && token === aniTokens().access) aniSave(null);
      const e = new Error(why || 'AniList answered ' + r.status);
      e.code = r.status;
      throw e;
    }
    return r.json.data;
  });
}
function aniUseLines(lines) {
  const byImdb = {}, byId = {};
  lines.forEach(l => {
    const p = l.split(' ');
    if (p.length !== 4) return;
    const a = { imdb: p[0], id: Number(p[1]), season: Number(p[2]), type: p[3] };
    (byImdb[a.imdb] = byImdb[a.imdb] || []).push(a);
    byId[a.id] = a;
  });
  AniList.byImdb = byImdb; AniList.byId = byId;
}
// Only the entries with an AniList id and an IMDb title, as "tt… id season type".
function aniMappingLines(list) {
  const out = [];
  (list || []).forEach(x => {
    if (!(x.anilist_id > 0) || !x.type) return;
    const season = x.season && typeof x.season.tvdb === 'number' ? x.season.tvdb : -1;
    [].concat(x.imdb_id || []).forEach(i => { if (/^tt\d+$/.test(i)) out.push(i + ' ' + x.anilist_id + ' ' + season + ' ' + x.type); });
  });
  return out;
}
// One load at a time: sync and a page at once fetched the 6 MB list twice.
function aniMapping() {
  if (AniList.byImdb) return Promise.resolve(true);
  if (AniList.mapping) return AniList.mapping;
  const kept = store.get('anilist-map', null);
  if (kept && Date.now() - kept.at < WEEK) { aniUseLines(kept.lines.split('\n')); return Promise.resolve(true); }
  AniList.mapping = TV.getJSON(ANILIST_MAP, 120000).then(list => {
    const lines = aniMappingLines(list);
    store.set('anilist-map', { at: Date.now(), lines: lines.join('\n') });
    aniUseLines(lines);
    return true;
  }, () => { if (kept) { aniUseLines(kept.lines.split('\n')); return true; } return false; }).then(ok => { AniList.mapping = null; return ok; });
  return AniList.mapping;
}
function aniStart(d) { return d ? (d.year || 9999) * 10000 + (d.month || 12) * 100 + (d.day || 31) : Infinity; }
// Each part's episode count and start, by id: to put a season's parts in order.
function aniLearnParts(ids) {
  const want = ids.filter(id => !(id in AniList.parts));
  let p = Promise.resolve();
  for (let i = 0; i < want.length; i += 50) {
    const chunk = want.slice(i, i + 50);
    p = p.then(() => aniGql('query($ids:[Int]){Page(perPage:50){media(id_in:$ids){id episodes startDate{year month day}}}}', { ids: chunk })).then(d => {
      ((d.Page && d.Page.media) || []).forEach(m => { AniList.parts[m.id] = { n: m.episodes == null ? null : m.episodes, start: aniStart(m.startDate) }; });
    });
  }
  return p;
}
function aniCoursSorted(imdb, season) {
  return (AniList.byImdb[imdb] || []).filter(a => aniIsSeries(a) && a.season === season).map(a => a.id)
    .sort((a, b) => ((AniList.parts[a] || {}).start || Infinity) - ((AniList.parts[b] || {}).start || Infinity))
    .map(id => ({ id, n: AniList.parts[id] ? AniList.parts[id].n : null }));
}
function aniCours(imdb, season) {
  const ids = (AniList.byImdb[imdb] || []).filter(a => aniIsSeries(a) && a.season === season).map(a => a.id);
  return (ids.length > 1 ? aniLearnParts(ids) : Promise.resolve()).then(() => aniCoursSorted(imdb, season));
}
// Which part of a season [episode] falls in, and its number in that part; the last part takes whatever is past the others.
function aniCourOf(cours, episode) {
  let offset = 0;
  for (let i = 0; i < cours.length; i++) {
    const n = cours[i].n;
    if (n == null || i === cours.length - 1 || episode <= offset + n) return [cours[i].id, Math.max(1, episode - offset)];
    offset += n;
  }
  return null;
}
// The season's episodes a part's progress covers: its own, counted on from the parts before it.
function aniEpisodesOf(cours, id, progress) {
  let offset = 0;
  for (const c of cours) {
    if (c.id === id) { const out = []; for (let i = 1; i <= progress; i++) out.push(offset + i); return out; }
    if (c.n == null) return [];
    offset += c.n;
  }
  return [];
}
// The AniList entry and the episode's number in it (1 for a film); null when the mapping doesn't know it.
function aniTarget(imdb, season, episode) {
  const all = AniList.byImdb[imdb] || [];
  if (episode < 0) { const f = all.filter(aniIsFilm)[0] || (all.length === 1 ? all[0] : null); return Promise.resolve(f ? [f.id, 1] : null); }
  return aniCours(imdb, season).then(c => aniCourOf(c, episode));
}
// What AniList says of an anime, for its page: the film, or the season's latest part. Null for one the mapping doesn't know.
const aniInfos = {};
function aniInfo(imdb, season) {
  const key = imdb + ':' + season;
  if (key in aniInfos) return Promise.resolve(aniInfos[key]);
  return aniMapping().then(ok => {
    if (!ok) return null;
    const all = AniList.byImdb[imdb] || [], series = all.filter(aniIsSeries);
    const which = season == null ? Promise.resolve((all.filter(aniIsFilm)[0] || (all.length === 1 ? all[0] : {})).id)
      : aniCours(imdb, season).then(c => c.length ? c[c.length - 1].id : series.length === 1 ? series[0].id : 0);
    return which.then(id => id ? aniGql('query($id:Int){Media(id:$id){averageScore status episodes studios(isMain:true){nodes{name}} nextAiringEpisode{episode airingAt} mediaListEntry{progress status}}}', { id }).then(d => d.Media) : null)
      .then(m => (aniInfos[key] = m));
  }).catch(() => null);
}
// "in 3d", "in 5h", "in 20m", "out now": when an episode airs.
function airsIn(at, now) {
  const mins = Math.floor((at - now) / 60000);
  return mins <= 0 ? 'out now' : mins < 60 ? 'in ' + mins + 'm' : mins < 1440 ? 'in ' + Math.floor(mins / 60) + 'h' : 'in ' + Math.floor(mins / 1440) + 'd';
}
// Its score, studio and next episode, and for one signed in where it stands on their list (TitleParts.kt).
function aniLine(m, connected, now) {
  const studio = ((m.studios && m.studios.nodes) || [])[0], next = m.nextAiringEpisode, on = connected && m.mediaListEntry;
  const out = [m.averageScore ? m.averageScore + '%' : null, studio && studio.name,
    next ? tr('Episode ' + next.episode + ' ' + airsIn(next.airingAt * 1000, now)) : m.status === 'FINISHED' ? tr(m.episodes ? m.episodes + ' episodes' : 'Finished') : m.status === 'NOT_YET_RELEASED' ? tr('Not out yet') : null].filter(Boolean);
  if (!out.length) out.push('AniList');
  if (on) out.push(on.status === 'COMPLETED' ? tr('Completed on your list') : tr('On your list') + (on.progress > 0 ? '  ·  ' + tr(m.episodes ? on.progress + ' of ' + m.episodes + ' watched' : on.progress + ' watched') : ''));
  return out.join('  ·  ');
}
// Of each entry's queued watches only the furthest is sent: a whole anime ticked is one call an entry.
function aniFurthestOnly(targets) {
  const best = {};
  targets.forEach((t, i) => { if (t && (best[t[0]] == null || targets[best[t[0]]][1] < t[1])) best[t[0]] = i; });
  return targets.map((t, i) => !t || best[t[0]] === i);
}
function aniSave(next) {
  pstore.set('anilist', next);
  if (!next) { AniList.unread = 0; AniList.lib = { films: {}, episodes: {}, upNext: [], seen: [] }; ['anilist-queue', 'anilist-library', 'anilist-caught'].forEach(k => pstore.set(k, null)); }
  mergeTrackers();
  if (AniList.onChange) AniList.onChange();
}
// A sign-in sent over from Watchly on a phone ({anilist, expires}): what to tell the phone.
function aniSignInFrom(text) {
  let o = null;
  try { o = JSON.parse(String(text).trim()); } catch (e) { /* not JSON */ }
  if (!o || !o.anilist) return Promise.resolve('That isn’t an AniList sign-in — send it from Watchly on the phone.');
  if (!(o.expires > Date.now())) return Promise.resolve('That AniList sign-in has run out — sign in again on the phone.');
  const owner = pstore.who;
  return aniGql('query{Viewer{id name}}', {}, o.anilist).then(d => {
    if (owner !== pstore.who) return 'The TV changed profile — send it again.';
    aniSave({ access: o.anilist, expires: o.expires, user: d.Viewer.id, name: d.Viewer.name });
    aniPull(); aniCatchUp(); aniFlush();
    return 'Signing the TV in to AniList — you can close this page.';
  }, e => 'AniList didn’t take it: ' + e.message);
}
const aniQueue = () => pstore.get('anilist-queue', []);
function aniEnqueue(items) {
  if (!aniTokens() || !items.length) return;
  const seen = {};
  pstore.set('anilist-queue', aniQueue().concat(items).filter(x => { const k = JSON.stringify(x); return !seen[k] && (seen[k] = 1); }));
  aniFlush();
}
// Once per sign-in: what was played or ticked here before it, else it would never go.
function aniCatchUp() {
  if (!aniTokens() || pstore.get('anilist-caught', false)) return;
  pstore.set('anilist-caught', true);
  const out = [];
  entries().forEach(e => { if (isImdb(e.id) && e.d && e.t / e.d >= WATCHED_AT) out.push({ imdb: e.id, season: e.season != null ? e.season : -1, episode: e.season != null ? e.episode : -1 }); });
  Object.keys(marks()).forEach(v => { const x = partsOf(v); if (isImdb(x.imdb)) out.push({ imdb: x.imdb, season: x.ep ? x.ep.season : -1, episode: x.ep ? x.ep.episode : -1 }); });
  aniEnqueue(out);
}
// The queue down to what still needs sending; not with an unticking in it, which goes in order.
function aniCompact() {
  const q = aniQueue(), owner = pstore.who;
  if (q.length < 2 || q.some(x => x.undo)) return Promise.resolve();
  return Promise.all(q.map(x => x.episode >= 0 ? aniTarget(x.imdb, x.season, x.episode).catch(() => null) : Promise.resolve(null))).then(targets => {
    if (owner !== pstore.who) return;
    const keep = aniFurthestOnly(targets);
    pstore.set('anilist-queue', q.filter((x, i) => keep[i]).concat(aniQueue().slice(q.length)));
  });
}
// Progress only goes up, and a title finished there before is left be: this may be a rewatch.
function aniSend(x) {
  return aniTarget(x.imdb, x.season, x.episode).then(t => {
    if (!t) return;
    return aniGql('query($id:Int){Media(id:$id){episodes mediaListEntry{progress status}}}', { id: t[0] }).then(d => {
      const entry = d.Media.mediaListEntry, total = d.Media.episodes;
      if (entry && entry.status === 'COMPLETED') return;
      const next = Math.max(t[1], (entry && entry.progress) || 0);
      const status = (total != null && next >= total) || x.episode < 0 ? 'COMPLETED' : 'CURRENT';
      return aniGql('mutation($id:Int,$p:Int,$s:MediaListStatus){SaveMediaListEntry(mediaId:$id,progress:$p,status:$s){id}}', { id: t[0], p: x.episode < 0 ? (total || 1) : next, s: status });
    });
  });
}
// Unticked: a film comes off the list; a series' progress goes back to before the episode, if it was past it.
function aniUnsend(x) {
  return aniTarget(x.imdb, x.season, x.episode).then(t => {
    if (!t) return;
    return aniGql('query($id:Int){Media(id:$id){mediaListEntry{id progress}}}', { id: t[0] }).then(d => {
      const entry = d.Media.mediaListEntry;
      if (!entry || (x.episode >= 0 && entry.progress < t[1])) return;
      if (x.episode < 0 || t[1] <= 1) return aniGql('mutation($id:Int){DeleteMediaListEntry(id:$id){deleted}}', { id: entry.id });
      return aniGql('mutation($id:Int,$p:Int){SaveMediaListEntry(mediaId:$id,progress:$p,status:CURRENT){id}}', { id: t[0], p: t[1] - 1 });
    });
  });
}
function aniFlush() {
  if (AniList.flushing || !aniTokens()) return;
  AniList.flushing = true;
  const owner = pstore.who;
  let compacted = -1;
  // The profile switched to was turned away while this one's went out.
  const done = () => { AniList.flushing = false; if (owner !== pstore.who) aniFlush(); };
  const next = () => {
    if (owner !== pstore.who || !aniTokens()) return done();
    const again = aniQueue().length !== compacted ? aniCompact().then(() => { compacted = aniQueue().length; }) : Promise.resolve();
    again.then(() => {
      const x = aniQueue()[0];
      if (!x || owner !== pstore.who) return done();
      return (x.undo ? aniUnsend(x) : aniSend(x)).then(() => { if (owner !== pstore.who) return done(); pstore.set('anilist-queue', aniQueue().slice(1)); next(); }, e => {
        if (owner !== pstore.who) return done();
        if (e.code === 429) return setTimeout(next, ANILIST_WAIT_MS); // rate-limited: wait out the minute and go on
        if (!e.code || e.code >= 500) return done(); // offline or AniList down: the rest next time
        pstore.set('anilist-queue', aniQueue().slice(1)); // refused for good
        next();
      });
    }).catch(done);
  };
  aniMapping().then(ok => ok ? next() : done(), done);
}
/* AniList's own notifications: an episode aired, a follow, a like or reply, a title changed. */
// The latest 30, newest first, [read] marking them read there too, as AniList's own page does on opening.
function aniNotices(read) {
  const owner = pstore.who, media = 'media{id title{english romaji} coverImage{medium}}';
  const some = (names, what) => names.map(n => '... on ' + n + 'Notification{id context createdAt ' + what + '}').join(' ');
  const query = 'query($r:Boolean){Page(perPage:30){notifications(resetNotificationCount:$r){... on AiringNotification{id episode contexts createdAt ' + media + '} ' +
    some(['Following', 'ActivityMessage', 'ActivityMention', 'ActivityReply', 'ActivityReplySubscribed', 'ActivityLike', 'ActivityReplyLike',
      'ThreadCommentMention', 'ThreadCommentReply', 'ThreadCommentSubscribed', 'ThreadCommentLike', 'ThreadLike'], 'user{name}') + ' ' +
    some(['RelatedMediaAddition', 'MediaDataChange', 'MediaMerge'], media) + ' ' + some(['MediaDeletion'], 'deletedMediaTitle') + '}}}';
  return aniMapping().then(() => owner === pstore.who ? aniGql(query, { r: read }) : null).then(d => {
    if (owner !== pstore.who) return [];
    if (read) aniUnread(0);
    return ((d && d.Page && d.Page.notifications) || []).map(aniNoticeOf).filter(Boolean);
  });
}
// { id, text, at, poster, title: the page it opens, when the mapping ties it to one here }; null for one that says nothing.
function aniNoticeOf(n) {
  if (!n.id) return null; // a kind not asked for
  const t = n.media && n.media.title, name = t && (t.english || t.romaji), said = n.context || '';
  const text = n.contexts ? (n.contexts.length >= 3 ? n.contexts[0] + n.episode + n.contexts[1] + (name || 'a show') + n.contexts[2] : 'Episode ' + n.episode + ' of ' + (name || 'a show') + ' aired.')
    : n.user ? (n.user.name || 'Someone') + said : name ? name + said : n.deletedMediaTitle !== undefined ? (n.deletedMediaTitle || '') + said : null;
  if (text == null) return null;
  const a = n.media && AniList.byId && AniList.byId[n.media.id];
  return { id: n.id, text: text.trim(), at: (n.createdAt || 0) * 1000, poster: (n.media && n.media.coverImage && n.media.coverImage.medium) || '',
    title: a ? { id: a.imdb, type: aniIsFilm(a) ? 'movie' : 'series', name: name || '' } : null };
}
function aniUnread(n) { AniList.unread = n; if (AniList.onChange) AniList.onChange(); }
// The anime list, back as films and episodes by IMDb title and season, and what is being watched there.
function aniPull() {
  const tk = aniTokens();
  if (!tk || !tk.user) return Promise.resolve();
  const owner = pstore.who;
  aniGql('query{Viewer{unreadNotificationCount}}').then(d => { if (owner === pstore.who) aniUnread(d.Viewer.unreadNotificationCount || 0); }, () => {});
  return aniMapping().then(ok => {
    if (!ok) return;
    const rows = [];
    const chunk = c => aniGql('query($u:Int,$c:Int){MediaListCollection(userId:$u,type:ANIME,chunk:$c,perChunk:500){hasNextChunk lists{entries{mediaId progress status updatedAt media{episodes title{english romaji} startDate{year month day}}}}}}', { u: tk.user, c })
      .then(d => {
        const col = d.MediaListCollection;
        (col.lists || []).forEach(l => (l.entries || []).forEach(e => rows.push(e)));
        return col.hasNextChunk && c < 20 ? chunk(c + 1) : null;
      });
    return chunk(1).then(() => {
      rows.forEach(e => { if (e.media) AniList.parts[e.mediaId] = { n: e.media.episodes == null ? null : e.media.episodes, start: aniStart(e.media.startDate) }; });
      // The parts of a season not on the list still count toward where the others start.
      const split = {};
      rows.forEach(e => { const a = AniList.byId[e.mediaId]; if (a && aniIsSeries(a) && a.season >= 0) (AniList.byImdb[a.imdb] || []).forEach(b => { if (aniIsSeries(b) && b.season === a.season) split[b.id] = 1; }); });
      return aniLearnParts(Object.keys(split).map(Number));
    }).then(() => {
      if (owner !== pstore.who || !aniTokens()) return;
      const lib = { films: {}, episodes: {}, upNext: [], seen: [] }, seen = {};
      rows.forEach(e => {
        const a = AniList.byId[e.mediaId];
        if (!a) return;
        const done = e.status === 'COMPLETED', t = e.media && e.media.title;
        const name = t ? t.english || t.romaji : null, at = (e.updatedAt || 0) * 1000;
        if (aniIsFilm(a)) { if (done) { lib.films[a.imdb] = 1; if (name) (seen[a.imdb] = seen[a.imdb] || []).push({ name, at, type: 'movie' }); } return; }
        if (!aniIsSeries(a) || a.season < 0) return;
        const part = AniList.parts[a.id] || {};
        const count = done ? (part.n != null ? part.n : e.progress) : e.progress;
        const eps = aniEpisodesOf(aniCoursSorted(a.imdb, a.season), a.id, count);
        eps.forEach(n => addEp(lib, a.imdb, a.season, n));
        if (eps.length && name) (seen[a.imdb] = seen[a.imdb] || []).push({ name, at, type: 'series', season: a.season, episode: eps[eps.length - 1] });
        if ((e.status === 'CURRENT' || e.status === 'REPEATING') && e.progress > 0 && (part.n == null || e.progress < part.n) && name)
          lib.upNext.push({ id: a.imdb, type: 'series', name, ep: { season: a.season, episode: (eps[eps.length - 1] || 0) + 1 }, mtime: at, progress: 0, upNext: true });
      });
      // One show, one place to carry on: its latest season being watched. The shortest of its seasons' names is the show's.
      const by = {};
      lib.upNext.sort((a, b) => b.mtime - a.mtime).forEach(p => { if (!by[p.id]) by[p.id] = p; });
      lib.upNext = Object.keys(by).map(k => by[k]).sort((a, b) => b.mtime - a.mtime);
      lib.seen = Object.keys(seen).map(imdb => {
        const all = seen[imdb], last = all.slice().sort((a, b) => b.at - a.at)[0];
        return Object.assign({}, last, { id: imdb, name: all.slice().sort((a, b) => a.name.length - b.name.length)[0].name });
      }).sort((a, b) => b.at - a.at);
      AniList.lib = lib;
      pstore.set('anilist-library', lib);
      mergeTrackers();
      if (AniList.onChange) AniList.onChange();
    });
  }).catch(() => {});
}
function aniLoad() {
  AniList.unread = 0; // the last profile's
  AniList.lib = aniTokens() ? pstore.get('anilist-library', null) || { films: {}, episodes: {}, upNext: [], seen: [] } : { films: {}, episodes: {}, upNext: [], seen: [] };
  if (aniTokens()) { aniCatchUp(); aniFlush(); aniPull(); }
}
syncers.push({
  watched(items) { aniEnqueue(items.filter(x => isImdb(x.imdb)).map(x => ({ imdb: x.imdb, season: x.ep ? x.ep.season : -1, episode: x.ep ? x.ep.episode : -1 }))); },
  unwatched(items) {
    if (!aniTokens()) return;
    items.filter(x => isImdb(x.imdb)).forEach(x => { if (x.ep) delete (AniList.lib.episodes[x.imdb] || {})[x.ep.season + ':' + x.ep.episode]; else delete AniList.lib.films[x.imdb]; });
    mergeTrackers();
    aniEnqueue(items.filter(x => isImdb(x.imdb)).map(x => ({ imdb: x.imdb, season: x.ep ? x.ep.season : -1, episode: x.ep ? x.ep.episode : -1, undo: true })));
  }
});

// Every tracker's watched, as one: what syncedFilm and syncedEp read.
function mergeTrackers() {
  trackLib.films = {}; trackLib.episodes = {};
  TRACKERS.concat([AniList]).forEach(t => {
    Object.keys(t.lib.films).forEach(id => { trackLib.films[id] = 1; });
    Object.keys(t.lib.episodes).forEach(id => Object.keys(t.lib.episodes[id]).forEach(k => { (trackLib.episodes[id] = trackLib.episodes[id] || {})[k] = 1; }));
  });
}
/* Whose a title in the Library is (TitleFilter.kt): null for everywhere, HERE for this TV's own, or an account's name. */
const HERE = 'here';
// Each account signed in to: what was left part-way there, and every title it has. A tracker says a series episode by episode: the furthest is its last.
function accounts() {
  const furthest = eps => Object.keys(eps || {}).map(k => ({ season: Number(k.split(':')[0]), episode: Number(k.split(':')[1]) })).sort((a, b) => b.season - a.season || b.episode - a.episode)[0];
  const all = [];
  if (stremioAccount()) all.push({ name: 'Stremio', lib: stremioLib, paused: stremioLib.paused, list: stremioLib.list });
  if (nuvioSession()) all.push({ name: 'Nuvio', lib: nuvioLib, paused: nuvioLib.paused, list: nuvioLib.list });
  TRACKERS.filter(t => t.connected()).forEach(t => all.push({ name: t.name, lib: t.lib, paused: [], list: Object.keys(t.lib.names || {}).filter(id => t.lib.films[id] || furthest(t.lib.episodes[id]))
    .map(id => ({ id, type: t.lib.films[id] ? 'movie' : 'series', name: t.lib.names[id], last: furthest(t.lib.episodes[id]) })) }));
  if (aniTokens()) all.push({ name: 'AniList', lib: AniList.lib, paused: AniList.lib.upNext, list: AniList.lib.seen.map(m => Object.assign({ last: m.season != null ? { season: m.season, episode: m.episode } : null }, m)) });
  return all;
}
// The accounts' titles, each once, as { m, who, left }: the ones left part-way first, they are the ones to go back to. Of
// everywhere's, those never played here; of one account's, all it has.
function accountTitles(from) {
  const had = {}, theirs = accounts().filter(a => !from || a.name === from);
  if (!from) entries().forEach(e => { had[e.id] = 1; });
  const of = (k, left) => [].concat.apply([], theirs.map(a => a[k].map(m => ({ m, who: a.name, left }))));
  const all = of('paused', true).sort((a, b) => b.m.mtime - a.m.mtime).concat(of('list', false)).filter(x => !had[x.m.id] && (had[x.m.id] = 1));
  const may = kidsOnly(all.map(x => x.m));
  return may.length === all.length ? all : all.filter(x => may.indexOf(x.m) >= 0);
}
// Where one of them stands: "S01E02  ·  40% in", "Up next  ·  S1:E3" with nothing of it played yet, "Watched".
function standing(x) {
  const m = x.m, ep = x.left ? m.ep : m.last, code = ep && 'S' + pad2(ep.season) + 'E' + pad2(ep.episode);
  if (x.left && !(m.progress > 0)) return [tr('Up next'), ep && epCode(ep.season, ep.episode)].filter(Boolean).join('  ·  ');
  if (x.left) return [code, tr(Math.floor(m.progress) + '% in')].filter(Boolean).join('  ·  ');
  return tr(code ? 'Last watched ' + code : 'Watched');
}
// Everything the accounts have as watched, with what was only ticked here (Trackers.kt's WatchedEverywhere): the films,
// the episodes, when a title was finished if they say, and its name if they have one. [from]: that one's alone.
function watchedEverywhere(from) {
  const out = { films: {}, episodes: {}, finishedAt: {}, names: {} }, ticked = { films: {}, episodes: {} };
  Object.keys(marks()).forEach(v => { const x = partsOf(v); if (x.ep) addEp(ticked, x.imdb, x.ep.season, x.ep.episode); else if (isImdb(v)) ticked.films[v] = 1; });
  (!from ? [stremioLib, nuvioLib, trackLib, ticked] : from === HERE ? [ticked] : accounts().filter(a => a.name === from).map(a => a.lib)).forEach(l => {
    Object.assign(out.films, l.films);
    Object.keys(l.episodes).forEach(id => { if (Object.keys(l.episodes[id]).length) out.episodes[id] = Object.assign(out.episodes[id] || {}, l.episodes[id]); });
    Object.keys(l.finishedAt || {}).forEach(id => { out.finishedAt[id] = Math.max(out.finishedAt[id] || 0, l.finishedAt[id]); });
  });
  TRACKERS.forEach(t => Object.assign(out.names, t.lib.names));
  AniList.lib.seen.concat(syncedList()).forEach(m => { if (m.name) out.names[m.id] = m.name; });
  return out;
}
// Films seen through and series with an episode seen through, here or on an account, by id.
function watchedIds() {
  const far = watchedEverywhere(), ids = {};
  [far.films, far.episodes].forEach(l => Object.keys(l).forEach(id => { ids[id] = 1; }));
  entries().forEach(e => { if (e.t / e.d >= WATCHED_AT) ids[e.id] = 1; });
  return ids;
}
// [list] without them, with "Hide watched titles" on: for the pages one browses. Search and the Library never do.
function unwatched(list) {
  if (!settings().hideWatched) return list;
  const seen = watchedIds();
  return list.filter(m => !seen[m.id]);
}
// The Library's Watched (Store.kt's watchedShelf), newest first: films seen through and series with an episode seen
// through, here or on an account. One only an account knows, and not by name, is its picture alone.
function watchedShelf(from) {
  const far = watchedEverywhere(from), mine = {}, done = {}, had = {};
  latestPerTitle().forEach(e => { mine[e.id] = e; });
  if (!from || from === HERE) entries().forEach(e => { if ([e].concat(Object.values(e.releases || {})).some(x => x.t / x.d >= WATCHED_AT)) done[e.id] = 1; });
  const there = (ids, type) => Object.keys(ids).map(id => [far.finishedAt[id] || 0, mine[id] || { id, type, name: far.names[id] || '' }]);
  return kidsOnly(Object.keys(done).filter(isImdb).map(id => [mine[id].at, mine[id]]).concat(there(far.films, 'movie'), there(far.episodes, 'series'))
    .sort((a, b) => b[0] - a[0]).map(x => x[1]).filter(m => !had[m.id] && (had[m.id] = 1)));
}
function trackersLoad() { TRACKERS.forEach(t => t.load()); aniLoad(); }
TRACKERS.forEach(t => syncers.push(t.syncer));

// Stremio (Stremio.kt's pause, watchedAll, unwatchedAll and setInLibrary). It keeps one item a title, so several episodes at
// once are one write, with the last of them as the one last played.
const epKeys = items => items.filter(x => x.ep).map(x => x.ep.season + ':' + x.ep.episode);
syncers.push({
  spot(ctx, t, d) {
    const m = ctx.meta, ep = partsOf(ctx.videoId).ep;
    if (!stremioAccount() || !isImdb(m.id) || !(t / d >= 0.02 && t / d < WATCHED_AT) || (m.type === 'series' && !ep)) return;
    stremioLib.paused = [{ id: m.id, type: m.type, name: m.name, poster: posterOf(m), background: m.background, year: m.releaseInfo || m.year || '', progress: t / d * 100, ep, mtime: Date.now() }].concat(stremioLib.paused.filter(p => p.id !== m.id));
    stremioUpdate(m, { state: Object.assign({ timeOffset: Math.round(t * 1000), duration: Math.round(d * 1000), lastWatched: new Date().toISOString() }, ep ? { video_id: ctx.videoId } : null) });
  },
  watched(items, m) {
    const ep = items.length && items[items.length - 1].ep;
    if (!stremioAccount() || !items.length || !isImdb(m.id) || (m.type === 'series' && !ep)) return;
    items.forEach(x => { if (x.ep) addEp(stremioLib, m.id, x.ep.season, x.ep.episode); else stremioLib.films[m.id] = 1; });
    stremioLib.paused = stremioLib.paused.filter(p => p.id !== m.id);
    stremioUpdate(m, { played: true, eps: epKeys(items), on: true, state: Object.assign({ flaggedWatched: 1, timeOffset: 0, lastWatched: new Date().toISOString() }, ep ? { video_id: m.id + ':' + ep.season + ':' + ep.episode } : null) });
  },
  unwatched(items, m) {
    if (!stremioAccount() || !isImdb(m.id)) return;
    items.forEach(x => { if (x.ep) delete (stremioLib.episodes[m.id] || {})[x.ep.season + ':' + x.ep.episode]; else delete stremioLib.films[m.id]; });
    delete stremioLib.finishedAt[m.id];
    stremioUpdate(m, { eps: epKeys(items), on: false, state: { timesWatched: 0, flaggedWatched: 0, timeOffset: 0 }, only: items.some(x => !x.ep) ? undefined : items.map(x => m.id + ':' + x.ep.season + ':' + x.ep.episode) });
  },
  list(m, on) {
    if (!stremioAccount()) return;
    if (!on) stremioLib.list = stremioLib.list.filter(x => x.id !== m.id);
    stremioUpdate(m, { keep: on });
  }
});

syncers.push({
  spot(ctx, t, d) {
    if (!nuvioSession() || !d || t < 5 || t / d >= WATCHED_AT || !isImdb(ctx.meta.id)) return;
    const x = partsOf(ctx.videoId, ctx.meta.type);
    const e = { content_id: x.imdb, content_type: x.ep ? 'series' : 'movie', video_id: ctx.videoId, position: Math.round(t * 1000), duration: Math.round(d * 1000), last_watched: Date.now() };
    if (x.ep) { e.season = x.ep.season; e.episode = x.ep.episode; }
    nuvioLib.paused = [{ id: x.imdb, type: e.content_type, name: ctx.meta.name, progress: t / d * 100, ep: x.ep, mtime: Date.now(), t }].concat(nuvioLib.paused.filter(p => p.id !== x.imdb));
    nuvioRpc('sync_push_watch_progress', { p_entries: [e] }).catch(() => {}); // not kept: nuvioBacklog sends this TV's spots itself
  },
  watched(items, m) {
    if (!nuvioSession()) return;
    const rows = items.filter(x => isImdb(x.imdb)).map(x => {
      if (x.ep) (nuvioLib.episodes[x.imdb] = nuvioLib.episodes[x.imdb] || {})[x.ep.season + ':' + x.ep.episode] = 1; else nuvioLib.films[x.imdb] = 1;
      nuvioLib.paused = nuvioLib.paused.filter(p => p.id !== x.imdb);
      const r = { content_id: x.imdb, content_type: x.ep ? 'series' : 'movie', title: m.name || x.imdb, watched_at: Date.now() };
      if (x.ep) { r.season = x.ep.season; r.episode = x.ep.episode; }
      return r;
    });
    nuvioSend(nuvioWatchedCalls(rows));
  },
  unwatched(items) {
    if (!nuvioSession()) return;
    const keys = items.filter(x => isImdb(x.imdb)).map(x => {
      if (x.ep) delete (nuvioLib.episodes[x.imdb] || {})[x.ep.season + ':' + x.ep.episode]; else delete nuvioLib.films[x.imdb];
      return x.ep ? { content_id: x.imdb, season: x.ep.season, episode: x.ep.episode } : { content_id: x.imdb };
    });
    for (let i = 0; i < keys.length; i += NPAGE) nuvioSend([['sync_delete_watched_items', { p_keys: keys.slice(i, i + NPAGE) }]]);
  },
  list(m, on) {
    if (!nuvioSession() || !isImdb(m.id)) return;
    const type = m.type === 'movie' ? 'movie' : 'series';
    nuvioLib.list = on ? [{ id: m.id, type, name: m.name, poster: posterOf(m), year: m.releaseInfo || m.year || '', at: Date.now() }].concat(nuvioLib.list.filter(x => x.id !== m.id)) : nuvioLib.list.filter(x => x.id !== m.id);
    nuvioSend([on ? ['sync_push_library_items', { p_items: [{ content_id: m.id, content_type: type, name: m.name, poster: posterOf(m) || null, release_info: m.releaseInfo || m.year || null, added_at: Date.now() }] }]
      : ['sync_delete_library_items', { p_keys: [{ content_id: m.id, content_type: type }] }]]);
  }
});
