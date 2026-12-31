// Nuvio plugins (Plugins.kt, PluginRuntime.kt): repositories the viewer adds, whose scripts find streams beside the
// addons. Watchly ships none. They are strangers' code: one runs behind plugins.html (sandbox/) with no storage, page or
// network, and what it asks of the web goes through the service, which asks nothing on the home network (service/relay.js).
'use strict';
// Scripts go stale with the sites they read: fetched again this often, as Nuvio does.
const PLUGIN_STALE_MS = 6 * 36e5;
// Longer than an addon has: a plugin asks several pages in turn.
const PLUGIN_RUN_MS = 45000;
// Each is a script engine of its own in a TV's little memory. Calibration knob.
const PLUGINS_AT_ONCE = 3;
const PLUGIN_ASKS_MAX = 200;

// repos: [{ url, name, version, plugins: [{ id, name, about, version, link, types }] }]; off: the ids switched off.
let pluginSaved = store.get('plugins', { at: 0, off: [], repos: [] });
function savePlugins(patch) { pluginSaved = Object.assign({}, pluginSaved, patch); store.set('plugins', pluginSaved); }

// "host/x", "https://host/x/manifest.json?k=1" → the manifest's own link; null for any other scheme.
function pluginManifest(raw) {
  let s = String(raw || '').trim().split('#')[0];
  if (s.indexOf('://') < 0) s = 'https://' + s;
  const q = s.indexOf('?'), base = addonBase(q < 0 ? s : s.slice(0, q));
  return base && base + '/manifest.json' + (q < 0 || q === s.length - 1 ? '' : s.slice(q));
}
// A manifest as a repository; null when it isn't one. Plugins that rule Android out, whose runtime this is, or are
// switched off in it, are left out.
function toPluginRepo(url, m) {
  if (!m || !m.name || !Array.isArray(m.scrapers)) return null;
  const base = url.split('?')[0].replace(/\/manifest\.json$/, ''), lower = l => (Array.isArray(l) ? l : []).map(x => String(x).toLowerCase());
  const plugins = m.scrapers.filter(p => {
    const on = lower(p && p.supportedPlatforms);
    return p && p.id && p.filename && p.enabled !== false && (!on.length || on.indexOf('android') >= 0) && lower(p.disabledPlatforms).indexOf('android') < 0;
  }).map(p => {
    const types = lower(p.supportedTypes), file = String(p.filename);
    return { id: url + '|' + p.id, name: String(p.name || p.id), about: String(p.description || ''), version: String(p.version || ''), link: /^https?:\/\//i.test(file) ? file : base + '/' + file.replace(/^\/+/, ''), types: types.length ? types : ['movie', 'tv'] };
  });
  return plugins.length ? { url, name: String(m.name), version: String(m.version || ''), plugins } : null;
}

// Not a stream's place to be: a plugin's link must not have the player ask the home network either.
// ponytail: by the link's own host; a name or a redirect that leads home is the player's to follow, as any addon's is.
function homeLink(url) {
  try { return /^(localhost|.*\.local|.*\.localhost|0\..*|10\..*|127\..*|169\.254\..*|192\.168\..*|172\.(1[6-9]|2\d|3[01])\..*|\[.*)$/i.test(new URL(url).hostname); } catch (e) { return true; }
}
// What a plugin answers, put as an addon's streams are, for toHits to read: one parser for both.
function pluginStreams(answer) {
  return (Array.isArray(answer) ? answer : []).map(r => {
    if (!r || typeof r !== 'object') return null;
    // Some give { url: { url: … } }.
    const url = String((r.url && typeof r.url === 'object' ? r.url.url : r.url) || ''), hash = r.infoHash || (/btih:([0-9a-f]{40})(?![0-9a-f])/i.exec(url) || [])[1];
    if (!hash && (!/^https?:/i.test(url) || homeLink(url))) return null;
    const want = {};
    Object.keys(r.headers && typeof r.headers === 'object' ? r.headers : {}).forEach(k => { if (k.toLowerCase() !== 'range' && r.headers[k]) want[k] = String(r.headers[k]); });
    const s = {
      name: [r.name, r.quality].filter(Boolean).join(' '),
      title: String(r.title || r.name || 'Stream').replace(/\n/g, ' ') + '\n' + [Number(r.seeders) > 0 ? '\u{1F464} ' + Math.floor(r.seeders) : '', r.size ? '\u{1F4BE} ' + r.size : ''].filter(Boolean).join(' '),
      sources: (url.match(/[?&]tr=[^&]+/g) || []).map(t => { try { return 'tracker:' + decodeURIComponent(t.slice(4)); } catch (e) { return null; } }).filter(Boolean)
    };
    if (hash) s.infoHash = String(hash); else s.url = url;
    if (Object.keys(want).length) s.behaviorHints = { proxyHeaders: { request: want } };
    return s;
  }).filter(Boolean);
}

/* ---------- The scripts, kept in a database: localStorage has not the room ---------- */
function pluginFile(mode, act) {
  return new Promise((ok, no) => {
    const open = indexedDB.open('watchly-plugins', 1);
    open.onupgradeneeded = () => open.result.createObjectStore('code');
    open.onerror = () => no(open.error);
    open.onsuccess = () => {
      const db = open.result, tx = db.transaction('code', mode), r = act(tx.objectStore('code'));
      tx.oncomplete = () => { db.close(); ok(r.result); };
      tx.onerror = tx.onabort = () => { db.close(); no(tx.error); };
    };
  });
}

/* ---------- Repositories ---------- */
// A text on the web, through the service where its server doesn't let a page read it.
function pluginText(url) {
  const read = r => { if (r.ok) return r.text(); throw Object.assign(new Error('HTTP ' + r.status), { status: r.status }); };
  return timed(fetch(url, { cache: 'no-store' }), 20000).catch(() => TV.service().then(b => timed(fetch(b + '/link?url=' + enc(url)), 20000))).then(read);
}
// Fetches a repository and its scripts and keeps it; one already here is brought up to date in place. Fails with a message to show.
function addPlugins(raw) {
  const url = pluginManifest(raw);
  if (!url) return Promise.reject(new Error('That isn\'t a repository link'));
  return pluginFrame().then(() => pluginText(url)).then(t => { try { return JSON.parse(t); } catch (e) { return null; } }, e => {
    throw e.unsafe ? e : new Error(e.status === 404 ? 'No repository at that link — check it' : 'Couldn\'t reach ' + host(url));
  }).then(m => {
    const repo = toPluginRepo(url, m);
    if (!repo) throw new Error('Not a plugin repository');
    return Promise.all(repo.plugins.map(p => pluginText(p.link).then(code => pluginFile('readwrite', s => s.put(code, p.id))).then(() => true, () => pluginFile('readonly', s => s.count(p.id)).then(n => n > 0, () => false)))).then(got => {
      if (!got.some(Boolean)) throw new Error('Couldn\'t fetch that repository\'s plugins');
      const was = pluginSaved.repos.filter(r => r.url === url)[0];
      if (was) dropPluginFiles(was.plugins.filter(o => !repo.plugins.some(p => p.id === o.id)));
      savePlugins({ repos: was ? pluginSaved.repos.map(r => r.url === url ? repo : r) : pluginSaved.repos.concat([repo]) });
      return repo;
    });
  });
}
function dropPluginFiles(list) { list.forEach(p => { pluginFile('readwrite', s => s.delete(p.id)).catch(() => {}); }); }
function removePlugins(url) {
  const r = pluginSaved.repos.filter(x => x.url === url)[0];
  if (!r) return;
  dropPluginFiles(r.plugins);
  savePlugins({ repos: pluginSaved.repos.filter(x => x !== r), off: pluginSaved.off.filter(id => !r.plugins.some(p => p.id === id)) });
}
function togglePlugin(id) { savePlugins({ off: pluginSaved.off.indexOf(id) >= 0 ? pluginSaved.off.filter(x => x !== id) : pluginSaved.off.concat([id]) }); }
// Every repository again, once they are old; one that can't be reached stays as it was.
let pluginsTried = 0;
function refreshPlugins() {
  if (!pluginSaved.repos.length || Date.now() - Math.max(pluginSaved.at, pluginsTried) < PLUGIN_STALE_MS) return;
  pluginsTried = Date.now();
  pluginSaved.repos.reduce((p, r) => p.then(any => addPlugins(r.url).then(() => true, () => any)), Promise.resolve(false)).then(any => { if (any) savePlugins({ at: Date.now() }); });
}

/* ---------- Running one ---------- */
const pluginRuns = {};
let pluginBox = null, pluginRunN = 0, pluginsRunning = 0;
const pluginQueue = [];
// The page they run behind, once it has shown it is shut: a plugin's place reached the service, or had storage, on a TV
// whose browser doesn't keep to its CSP or its sandbox — there none is run.
function pluginFrame() {
  return pluginBox || (pluginBox = TV.service().then(base => new Promise((ok, no) => {
    const f = h('iframe', { sandbox: 'allow-scripts', src: 'plugins.html', style: 'display:none', tabindex: '-1' });
    const say = m => f.contentWindow.postMessage(m, '*'); // its origin has no name; it is the one page this frame ever holds
    const late = setTimeout(() => settle(false), 20000);
    function settle(safe) {
      clearTimeout(late);
      if (safe) return ok(say);
      window.removeEventListener('message', hear);
      if (f.parentNode) f.parentNode.removeChild(f);
      no(Object.assign(new Error('Plugins can\'t run on this TV'), { unsafe: true }));
    }
    function hear(e) {
      if (!f.contentWindow || e.source !== f.contentWindow) return;
      const m = e.data || {}, run = pluginRuns[m.id];
      if (m.ready) say({ check: base + '/status' });
      // Not reached counts only while it is there to reach.
      else if ('checked' in m) TV.getJSON(base + '/status', 5000).then(() => settle(m.checked === true), () => settle(false));
      else if (!run) return;
      else if (m.fetch) {
        if (++run.asks > PLUGIN_ASKS_MAX) return run.end(new Error('Too many requests'));
        fetch(base + '/plugin/fetch', { method: 'POST', body: JSON.stringify(m.fetch) }).then(r => r.json())
          .catch(() => ({ ok: false, status: 0, statusText: 'Fetch failed', url: '', headers: {}, bodyBase64: '' })).then(r => { if (pluginRuns[m.id]) say({ id: m.id, n: m.n, r }); });
      } else run.end('answer' in m ? null : new Error(m.fail), m.answer);
    }
    window.addEventListener('message', hear);
    document.body.appendChild(f);
  }))).catch(e => { pluginBox = null; throw e.unsafe ? e : Object.assign(new Error(e.message), { unsafe: true }); });
}
// What [code]'s getStreams answers, as it is; fails with what it threw, or after PLUGIN_RUN_MS.
function runPlugin(name, code, args) {
  return pluginFrame().then(say => new Promise((ok, no) => {
    const go = () => {
      const id = ++pluginRunN;
      pluginsRunning++;
      const end = (e, answer) => {
        if (!pluginRuns[id]) return;
        clearTimeout(timer);
        delete pluginRuns[id];
        say({ id, stop: true });
        pluginsRunning--;
        if (pluginQueue.length) pluginQueue.shift()();
        if (e) return no(e);
        try { ok(JSON.parse(answer)); } catch (x) { no(x); }
      };
      const timer = setTimeout(() => end(new Error('Timed out')), PLUGIN_RUN_MS);
      pluginRuns[id] = { end, asks: 0 };
      say({ id, run: { name, code, args } });
    };
    if (pluginsRunning < PLUGINS_AT_ONCE) go(); else pluginQueue.push(go);
  }));
}

// What to ask for a film ("tt0133093") or an episode ("tt0944947:1:2"): each plugin that is on and finds that kind.
sourceFinders.push((type, videoId) => {
  const m = /^(tt\d+)(?::(\d+):(\d+))?$/.exec(videoId), series = !!(m && m[2]);
  if (!m) return [];
  refreshPlugins();
  return [].concat.apply([], pluginSaved.repos.map(r => r.plugins)).filter(p => pluginSaved.off.indexOf(p.id) < 0 && p.types.some(t => series ? /^(tv|series|show|other)$/.test(t) : t === 'movie')).map(p => () =>
    // Plugins know titles by TMDB's number.
    Promise.all([tmdbIdOf(m[1], series), pluginFile('readonly', s => s.get(p.id))]).then(got => {
      if (!got[0] || !got[1]) return [];
      return runPlugin(p.name, got[1], series ? [String(got[0]), 'tv', Number(m[2]), Number(m[3])] : [String(got[0]), 'movie', null, null]).then(l => toHits(pluginStreams(l), type, p));
    }));
});
// Anything that is on and finds streams at all, of films or of series (Addons.kt's hasStreams): without one there is nothing to play but links.
function hasStreams() {
  return addons.some(a => a.on && a.resources.some(r => r.name === 'stream')) || servers.some(s => s.on)
    || pluginSaved.repos.some(r => r.plugins.some(p => pluginSaved.off.indexOf(p.id) < 0));
}
