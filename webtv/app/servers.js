// The viewer's own Jellyfin, Emby or Plex (MediaServers.kt): what they hold plays from them, among a title's other
// sources, and each library is a row on Home. Kept on this TV only, for every profile, and the token goes into a link
// only as it is played (signed): History keeps links without it.
'use strict';
const SERVER_KINDS = { JELLYFIN: ['Jellyfin', 'jellyfin.org'], EMBY: ['Emby', 'emby.media'], PLEX: ['Plex', 'plex.tv'] };
const PLEX_TV = 'https://plex.tv/api/v2';
// An address is asked again after this long: Plex may be reached another way by then.
const SERVER_REACH_MS = 60000, SERVER_PROBE_MS = 5000, SERVER_SHELF = 60;

// { kind, id, name, urls, user, userId, token, libraries: [{ id, name, series }], on }; urls: home first, and what is
// played is kept under the first of them.
let servers = store.get('servers', []);
const serverReached = {};
function saveServers(list) { servers = list; store.set('servers', list.length ? list : null); }
function keepServer(s) {
  delete serverReached[s.id];
  saveServers(servers.some(x => x.id === s.id) ? servers.map(x => x.id === s.id ? s : x) : servers.concat([s]));
}

// "192.168.1.5:8096/web/index.html" → the addresses to try: as typed, or https then http when it didn't say.
function serverAddresses(raw) {
  const s = String(raw || '').trim();
  if (!s) return [];
  return (s.indexOf('://') >= 0 ? [s] : ['https://' + s, 'http://' + s])
    .map(u => u.split('#')[0].split('?')[0].replace(/\/+$/, '').replace(/\/index\.html$/, '').replace(/\/web$/, '').replace(/\/+$/, ''))
    .filter(u => { try { const x = new URL(u); return /^https?:\/\//i.test(u) && !!x.host && !x.username && !x.password; } catch (e) { return false; } });
}

// Is this the title asked for? By its IMDb id; one the server has none for, by its exact name, or its folder's
// "Name (2012)", and year.
function isServerTitle(imdbHere, nameHere, yearHere, imdb, title) {
  if (imdbHere) return imdbHere === imdb;
  const end = ' (' + yearHere + ')', name = String(nameHere || ''), bare = name.slice(-end.length) === end ? name.slice(0, -end.length) : name;
  return yearHere > 0 && bare.toLowerCase() === String(title.name || '').toLowerCase() && String(yearHere) === String(title.releaseInfo || title.year || '').slice(0, 4);
}
function jellyImdb(o) { const p = o.ProviderIds || {}, k = Object.keys(p).filter(x => x.toLowerCase() === 'imdb')[0]; return (k && p[k]) || null; }
// "imdb://tt0133093", or the older agents' "com.plexapp.agents.imdb://tt0133093?lang=en".
function plexImdb(o) { return (o.Guid || []).map(g => g.id).concat([o.guid]).map(g => (/imdb:\/\/(tt\d+)/.exec(g || '') || [])[1]).filter(Boolean)[0] || null; }

// By width too: a wide film's 1080p is 800 lines high.
function qualityOf(w, ht) { return w >= 3200 || ht >= 1600 ? '4K' : w >= 1800 || ht >= 1000 ? '1080p' : w >= 1200 || ht >= 700 ? '720p' : null; }
function serverHit(s, link, name, size, q, type) {
  // The quality is in the stream's own name, so a film resumed from History has it too.
  const hit = toHits([{ url: link, name: q || '', title: name, behaviorHints: { filename: name, videoSize: size || 0 } }], type, s)[0];
  if (hit && q) hit.quality = q;
  if (hit) hit.own = true;
  return hit;
}
function serverFile(path) { return String(path || '').split(/[\\/]/).pop(); }
// A Jellyfin or Emby film or episode as its files: one to each version the server keeps.
function jellyHits(s, item, type) {
  return (item.MediaSources || []).filter(m => m.Id).map(m => {
    const v = (m.MediaStreams || []).filter(x => x.Type === 'Video')[0];
    return serverHit(s, s.urls[0] + '/Videos/' + enc(item.Id) + '/stream?static=true&mediaSourceId=' + enc(m.Id), serverFile(m.Path) || m.Name || item.Name, m.Size, v && qualityOf(v.Width || 0, v.Height || 0), type);
  }).filter(Boolean);
}
// The same for Plex. A film cut in two files is left out: it would play half.
function plexHits(s, item, type) {
  return (item.Media || []).filter(m => (m.Part || []).length === 1 && /^\//.test(m.Part[0].key || '')).map(m => {
    const part = m.Part[0];
    return serverHit(s, s.urls[0] + part.key, serverFile(part.file) || item.title, part.size, qualityOf(m.width || 0, m.height || 0), type);
  }).filter(Boolean);
}

/* ---------- Requests ---------- */
// What the servers know this TV by: a random one, made once.
function serverDevice() {
  let d = store.get('server-device', null);
  if (!d) store.set('server-device', d = Array.prototype.map.call(crypto.getRandomValues(new Uint8Array(16)), b => ('0' + b.toString(16)).slice(-2)).join(''));
  return d;
}
function jellyHeaders(kind, token) {
  const h = {};
  h[kind === 'EMBY' ? 'X-Emby-Authorization' : 'Authorization'] = 'MediaBrowser Client="Watchly", Device="TV", DeviceId="' + serverDevice() + '", Version="2"' + (token ? ', Token="' + token + '"' : '');
  return h;
}
function plexHeaders(token) {
  const h = { Accept: 'application/json', 'X-Plex-Product': 'Watchly', 'X-Plex-Version': '2', 'X-Plex-Client-Identifier': serverDevice(), 'X-Plex-Platform': 'TV', 'X-Plex-Device': 'TV' };
  if (token) h['X-Plex-Token'] = token;
  return h;
}
function askServer(s, path) {
  const plex = s.kind === 'PLEX';
  return reachServer(s).then(base => TV.getJSON(base + path, 15000, { headers: plex ? plexHeaders(s.token) : jellyHeaders(s.kind, s.token) })).then(r => plex ? r.MediaContainer || {} : r);
}
// The address it answers at now. Plex's are asked without the token who they are first: elsewhere the same 192.168
// address can be somebody else's machine. All asked at once, the first in their order taken.
function reachServer(s) {
  if (s.kind !== 'PLEX') return Promise.resolve(s.urls[0]);
  const was = serverReached[s.id];
  if (was && Date.now() - was.at < SERVER_REACH_MS) return Promise.resolve(was.url);
  const asked = s.urls.map(u => TV.getJSON(u + '/identity', SERVER_PROBE_MS, { headers: plexHeaders(null) }).then(r => r.MediaContainer.machineIdentifier === s.id).catch(() => false));
  return s.urls.reduce((p, u, i) => p.then(got => got || asked[i].then(ok => ok ? u : null)), Promise.resolve(null)).then(url => {
    if (!url) throw new Error(s.name + ' can\'t be reached');
    serverReached[s.id] = { at: Date.now(), url };
    return url;
  });
}
function signedPath(s, path) { return path + (path.indexOf('?') >= 0 ? '&' : '?') + { PLEX: 'X-Plex-Token', JELLYFIN: 'ApiKey', EMBY: 'api_key' }[s.kind] + '=' + enc(s.token); }
// A link as the player opens it: a server's own gets the address that answers now, and its token. Any other is left be.
function signed(link) {
  const s = servers.filter(x => link.indexOf(x.urls[0] + '/') === 0)[0];
  return s ? reachServer(s).then(base => base + signedPath(s, link.slice(s.urls[0].length)), () => link) : Promise.resolve(link);
}

/* ---------- Sign in: each fails with a message to show ---------- */
// Jellyfin or Emby, whichever answers there.
function serverSignIn(address, user, password) {
  const urls = serverAddresses(address);
  user = String(user || '').trim();
  if (!urls.length) return Promise.reject(new Error('Enter your server\'s address'));
  if (!user) return Promise.reject(new Error('Enter your username'));
  return urls.reduce((p, u) => p.then(got => got || TV.getJSON(u + '/System/Info/Public', 15000).then(i => i && i.Id ? { url: u, info: i } : null, () => null)), Promise.resolve(null)).then(at => {
    if (!at) throw new Error('No Jellyfin or Emby server answered there');
    const kind = /jellyfin/i.test(at.info.ProductName || '') ? 'JELLYFIN' : 'EMBY';
    return TV.getJSON(at.url + '/Users/AuthenticateByName', 15000, { method: 'POST', headers: Object.assign({ 'Content-Type': 'application/json' }, jellyHeaders(kind, null)), body: JSON.stringify({ Username: user, Pw: password || '' }) }).then(got => {
      const s = { kind, id: at.info.Id, name: at.info.ServerName || SERVER_KINDS[kind][0], urls: [at.url], user: got.User.Name || '', userId: got.User.Id, token: got.AccessToken, libraries: [], on: true };
      return serverLibraries(s).then(l => { s.libraries = l; keepServer(s); return s; }, () => { throw new Error('Couldn\'t sign in to that server'); });
    }, e => { throw new Error(e.status === 401 || e.status === 403 ? 'Wrong username or password' : e.status ? 'Couldn\'t sign in to that server' : 'Couldn\'t reach the server'); });
  });
}
// Plex signs in on its own page, opened on the phone: { id, page, until }, then awaitPlex.
function startPlex() {
  return TV.getJSON(PLEX_TV + '/pins?strong=true', 15000, { method: 'POST', headers: plexHeaders(null) }).then(o => ({
    id: o.id, until: Date.now() + (o.expiresIn || 900) * 1000,
    page: 'https://app.plex.tv/auth#?clientID=' + enc(serverDevice()) + '&code=' + enc(o.code) + '&context%5Bdevice%5D%5Bproduct%5D=Watchly'
  }), () => { throw new Error('Couldn\'t sign in to Plex'); });
}
// Every server of theirs that answers, added; null once alive() says it was given up.
function awaitPlex(pin, alive) {
  if (Date.now() > pin.until) return Promise.reject(new Error('That took too long — try again'));
  // One missed answer is no refusal.
  return new Promise(r => setTimeout(r, 2000)).then(() => alive() ? TV.getJSON(PLEX_TV + '/pins/' + pin.id, 15000, { headers: plexHeaders(null) }).then(o => o.authToken, () => null) : null).then(account => {
    if (!alive()) return null;
    if (!account) return awaitPlex(pin, alive);
    const no = () => { throw new Error('Couldn\'t sign in to Plex'); };
    return Promise.all([TV.getJSON(PLEX_TV + '/user', 15000, { headers: plexHeaders(account) }).catch(() => ({})),
      TV.getJSON('https://clients.plex.tv/api/v2/resources?includeHttps=1&includeRelay=1', 15000, { headers: plexHeaders(account) }).catch(no)]).then(r => {
      const found = parsePlexServers(r[1], r[0].username || r[0].title || '');
      if (!found.length) throw new Error('That Plex account has no servers');
      return Promise.all(found.map(s => serverLibraries(s).then(l => { s.libraries = l; return s; }, () => null)));
    }).then(l => {
      l = l.filter(Boolean);
      if (!l.length) throw new Error('Your Plex server isn\'t answering — is it on?');
      if (!alive()) return null;
      l.forEach(keepServer);
      return l;
    });
  });
}
// plex.tv's list of what an account can use: the servers, home addresses first and Plex's slow relay last.
function parsePlexServers(list, user) {
  return (list || []).map(r => {
    if (String(r.provides || '').split(',').indexOf('server') < 0 || !r.clientIdentifier || !r.accessToken) return null;
    const rank = c => c.relay ? 2 : c.local ? 0 : 1, urls = [];
    (r.connections || []).map((c, i) => [c, i]).sort((a, b) => rank(a[0]) - rank(b[0]) || a[1] - b[1]).forEach(x => {
      const c = x[0], local = c.local && !c.relay;
      // Never outside home over plain http: it isn't encrypted.
      if (c.uri && (local || /^https:\/\//.test(c.uri))) urls.push(c.uri.replace(/\/+$/, ''));
      // Many routers won't look up *.plex.direct for a home address, so the plain one is tried too.
      if (c.address && local && c.port > 0) urls.push('http://' + (c.address.indexOf(':') >= 0 ? '[' + c.address + ']' : c.address) + ':' + c.port);
    });
    return urls.length ? { kind: 'PLEX', id: r.clientIdentifier, name: r.name || 'Plex', urls: urls.filter((u, i) => urls.indexOf(u) === i), user, userId: '', token: r.accessToken, libraries: [], on: true } : null;
  }).filter(Boolean);
}

/* ---------- What they hold ---------- */
function serverLibraries(s) {
  if (s.kind === 'PLEX') return askServer(s, '/library/sections').then(r => (r.Directory || []).filter(d => d.type === 'movie' || d.type === 'show').map(d => ({ id: String(d.key), name: d.title || '', series: d.type === 'show' })));
  return askServer(s, s.kind === 'EMBY' ? '/Users/' + enc(s.userId) + '/Views' : '/UserViews?userId=' + enc(s.userId)).then(r =>
    (r.Items || []).filter(v => v.CollectionType === 'movies' || v.CollectionType === 'tvshows').map(v => ({ id: v.Id, name: v.Name || '', series: v.CollectionType === 'tvshows' })));
}
function jellyItems(s, query) { return askServer(s, (s.kind === 'EMBY' ? '/Users/' + enc(s.userId) + '/Items?' : '/Items?userId=' + enc(s.userId) + '&') + query).then(r => r.Items || []); }

// Home rows, as addonShelves gives them; the url is one only serverCatalog knows.
function serverShelves() {
  return [].concat.apply([], servers.filter(s => s.on).map(s => s.libraries.map(l => { const key = 'server:' + s.id + '|' + l.id; return { key, title: l.name + ' · ' + s.name, url: key }; })));
}
// A library's newest; from last time when the server is off. Those with no IMDb id are left out: there is no page to open for them.
function serverCatalog(url) {
  const at = url.slice(7).split('|'), s = servers.filter(x => x.id === at[0])[0], l = s && s.libraries.filter(x => x.id === at[1])[0];
  if (!l) return Promise.resolve([]);
  const type = l.series ? 'series' : 'movie', seen = {};
  const title = (imdb, name, year) => imdb && name && !seen[imdb] && (seen[imdb] = 1) ? { id: imdb, type, name, releaseInfo: year > 0 ? String(year) : '', poster: IMG + '/poster/medium/' + imdb + '/img' } : null;
  return (s.kind === 'PLEX'
    ? askServer(s, '/library/sections/' + enc(l.id) + '/all?type=' + (l.series ? 2 : 1) + '&includeGuids=1&sort=addedAt:desc&X-Plex-Container-Start=0&X-Plex-Container-Size=' + SERVER_SHELF).then(r => (r.Metadata || []).map(x => title(plexImdb(x), x.title, x.year)))
    : jellyItems(s, 'ParentId=' + enc(l.id) + '&Recursive=true&IncludeItemTypes=' + (l.series ? 'Series' : 'Movie') + '&SortBy=DateCreated&SortOrder=Descending&Fields=ProviderIds,ProductionYear&Limit=' + SERVER_SHELF).then(r => r.map(x => title(jellyImdb(x), x.Name, x.ProductionYear)))
  ).then(list => { list = list.filter(Boolean); store.set('k.' + url, { at: Date.now(), v: list }); return list; }, e => { const old = peekServer(url); if (old) return old; throw e; });
}
function peekServer(url) { return (store.get('k.' + url, null) || {}).v || null; }

// Where to look for a film ("tt0133093") or an episode ("tt0944947:1:2"): each server that is on.
sourceFinders.push((type, videoId) => {
  const m = /^(tt\d+)(?::(\d+):(\d+))?$/.exec(videoId);
  return m ? servers.filter(s => s.on).map(s => () => findOnServer(s, m[1], m[2] ? { season: Number(m[2]), episode: Number(m[3]) } : null)) : [];
});
function findOnServer(s, imdb, ep) {
  const type = ep ? 'series' : 'movie', flat = l => [].concat.apply([], l), each = (l, f) => Promise.all(l.map(f)).then(flat);
  return getMeta(type, imdb).then(title => {
    if (s.kind === 'PLEX') {
      return each(s.libraries.filter(l => l.series === !!ep), l => askServer(s, '/library/sections/' + enc(l.id) + '/all?type=' + (ep ? 2 : 1) + '&includeGuids=1&title=' + enc(title.name))
        .then(r => (r.Metadata || []).filter(x => isServerTitle(plexImdb(x), x.title, x.year || 0, imdb, title))))
        .then(found => !ep ? found : each(found, show => askServer(s, '/library/metadata/' + enc(show.ratingKey) + '/allLeaves').then(r => (r.Metadata || []).filter(x => x.parentIndex === ep.season && x.index === ep.episode))))
        .then(items => flat(items.map(x => plexHits(s, x, type))));
    }
    // Emby finds by the id itself; Jellyfin only by name.
    const by = query => jellyItems(s, query + '&Recursive=true&IncludeItemTypes=' + (ep ? 'Series' : 'Movie') + '&Fields=ProviderIds,ProductionYear,MediaSources&Limit=50')
      .then(l => l.filter(x => isServerTitle(jellyImdb(x), x.Name, x.ProductionYear || 0, imdb, title)));
    return (s.kind === 'EMBY' ? by('AnyProviderIdEquals=imdb.' + imdb) : Promise.resolve([])).then(l => l.length ? l : by('SearchTerm=' + enc(title.name)))
      .then(found => !ep ? found : each(found, show => askServer(s, '/Shows/' + enc(show.Id) + '/Episodes?userId=' + enc(s.userId) + '&season=' + ep.season + '&Fields=MediaSources')
        // One file can hold two episodes: "S01E01-E02".
        .then(r => (r.Items || []).filter(e => e.ParentIndexNumber === ep.season && ep.episode >= e.IndexNumber && ep.episode <= Math.max(e.IndexNumber, e.IndexNumberEnd || 0)))))
      // In a list Emby gives one version of each; asked for by itself, an item has them all.
      .then(listed => s.kind === 'EMBY' ? Promise.all(listed.map(x => askServer(s, '/Users/' + enc(s.userId) + '/Items/' + enc(x.Id)))) : listed)
      .then(items => flat(items.map(x => jellyHits(s, x, type))));
  });
}
