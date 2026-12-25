// node test/accounts.test.js — what a profile's accounts hold and are told (sync.js, data.js), against a fake Nuvio.
'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');
const deep = (a, b, why) => assert.deepStrictEqual(JSON.parse(JSON.stringify(a)), b, why);

const mem = {}, nuvio = { library: [], progress: [], watched: [], calls: [] };
const answers = { sync_pull_watch_progress: () => nuvio.progress, sync_pull_watched_items: () => nuvio.watched, sync_pull_library: () => nuvio.library };
const ctx = vm.createContext({
  console, setTimeout, clearTimeout, Promise, JSON, Date, Math, URL,
  navigator: { language: 'en' },
  localStorage: { getItem: k => (k in mem ? mem[k] : null), setItem: (k, v) => { mem[k] = String(v); }, removeItem: k => { delete mem[k]; } },
  document: { documentElement: { style: { setProperty() {} } }, createElement: () => ({ style: {} }), getElementById: () => null, addEventListener() {} },
  TV: { platform: 'web', getJSON: () => Promise.reject(new Error('offline')) },
  fetch: (url, o) => new Promise(r => setTimeout(() => {
    const name = url.split('/').pop();
    nuvio.calls.push([name, JSON.parse(o.body)]);
    r({ ok: true, status: 200, headers: { get: () => null }, text: () => Promise.resolve(JSON.stringify((answers[name] || (() => null))())) });
  }, 2))
});
ctx.window = ctx;
const read = f => fs.readFileSync(path.join(__dirname, '..', 'app', f), 'utf8');
vm.runInContext(read('core.js') + '\n' + read('data.js') + '\n' + read('sync.js') + '\nthis.pstore = pstore;', ctx);
const run = js => vm.runInContext(js, ctx);
const wait = ms => new Promise(r => setTimeout(r, ms));
const told = name => nuvio.calls.filter(c => c[0] === name).map(c => c[1]);
const signedIn = id => run('pstore.who = { id: "' + id + '" }; pstore.set("nuvio", { access: "a", refresh: "r", expires: Date.now() + 9e6, profile: 1, addons: 1 })');

(async () => {
  // One profile's Nuvio isn't the next one's: gone at once, and an answer that comes after the switch is let go.
  const none = { list: [], paused: [], films: {}, episodes: {} };
  nuvio.library = [{ content_id: 'tt1', content_type: 'movie', name: 'Film' }];
  nuvio.progress = [{ content_id: 'tt1', content_type: 'movie', position: 600000, duration: 6000000, last_watched: 5 }];
  nuvio.watched = [{ content_id: 'tt2', content_type: 'movie' }, { content_id: 'tt3', content_type: 'series', season: 1, episode: 2 }];
  signedIn('p1');
  await run('nuvioLoad()');
  deep([run('nuvioLib.list').length, run('nuvioLib.paused').length, run('nuvioLib.films'), run('nuvioLib.episodes')], [1, 1, { tt2: 1 }, { tt3: { '1:2': 1 } }]);
  run('pstore.who = { id: "p2" }');
  await run('nuvioLoad()');
  deep(run('nuvioLib'), none);
  signedIn('p1');
  const late = run('nuvioLoad()');
  run('pstore.who = { id: "p2" }; nuvioLoad()');
  await late;
  deep(run('nuvioLib'), none);
  console.log('accounts ok');
})().catch(e => { console.error(e); process.exit(1); });
