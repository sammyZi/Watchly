// node test/spare.test.js — spare.js: our server is asked only where a service can't be reached or refuses, and nothing it
// does is felt; and data.js: a page opens from the copy kept here, and what is new comes after it.
'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const MIN = 60e3, DAY = 864e5, FILM = 'https://v3-cinemeta.strem.io/meta/movie/tt1.json';
const mem = { 'watchly.seeded': 'true' };
let now = 1e12, asked = [], service, ours, slow = [];
class FakeDate extends Date { static now() { return now; } }
const silent = () => { throw new TypeError('Failed to fetch'); };
const says = status => () => { throw Object.assign(new Error('HTTP ' + status), { status }); };
const copy = (body, status, headers) => () => ({ status: status || 200, statusText: '', headers: headers || { 'x-watchly-cache': '1' }, bodyBase64: Buffer.from(body).toString('base64') });
const getJSON = (url, ms, opts) => Promise.resolve().then(() => {
  if (url !== 'http://tv/plugin/fetch') { asked.push('service'); return service(url); }
  const q = JSON.parse(opts.body);
  assert.strictEqual(q.headers['x-watchly-wait'], '1');
  asked.push(q.url);
  return ours();
});
// The app started: what it remembers is what is in its storage.
function start() {
  const ctx = vm.createContext({
    console, Promise, JSON, Math, URL, TextDecoder, Uint8Array, SyntaxError, Date: FakeDate, atob: s => Buffer.from(s, 'base64').toString('binary'),
    setTimeout: f => { slow.push(f); return 1; }, clearTimeout() {}, navigator: { language: 'en' }, KEYS: { PARTY_URL: 'https://ours.example/', TMDB_KEY: 'k' },
    localStorage: { getItem: k => (k in mem ? mem[k] : null), setItem: (k, v) => { mem[k] = String(v); }, removeItem: k => { delete mem[k]; }, key: i => Object.keys(mem)[i], get length() { return Object.keys(mem).length; } },
    document: { documentElement: { style: { setProperty() {} } }, getElementById: () => null, addEventListener() {} },
    SCALES: [['fit', 'Best fit']], TV: { platform: 'web', getJSON, service: () => Promise.resolve('http://tv') }
  });
  ctx.window = ctx;
  vm.runInContext(['core.js', 'spare.js', 'data.js', 'title.js'].map(f => fs.readFileSync(path.join(__dirname, '..', 'app', f), 'utf8')).join('\n'), ctx);
  return ctx;
}
const OURS = 'https://ours.example/cache/v3-cinemeta.strem.io/meta/movie/tt1.json';
const deep = (a, b, say) => assert.deepStrictEqual(JSON.parse(JSON.stringify(a)), b, say);

(async () => {
  let app = start();
  const get = async url => { asked = []; return app.TV.getJSON(url || FILM).then(r => r.from, e => e.message); };
  const settle = () => new Promise(r => setImmediate(() => setImmediate(r)));

  // The service answers: ours hears nothing. Nor of a "there is none", of another site, or in a build with no server.
  service = () => ({ from: 'service' }); ours = copy('{"from":"copy"}');
  assert.strictEqual(await get(), 'service');
  service = says(404); assert.strictEqual(await get(), 'HTTP 404');
  service = silent; assert.strictEqual(await get('https://addon.example/x.json'), 'Failed to fetch');
  deep(asked, ['service']);

  // Cut off: the copy, and from then on the copy alone, the app started again too; ten minutes, then a day.
  assert.strictEqual(await get(), 'copy'); deep(asked, ['service', OURS]);
  assert.strictEqual(await get(), 'copy'); deep(asked, [OURS]);
  app = start();
  assert.strictEqual(await get(), 'copy'); deep(asked, [OURS], 'remembered');
  now += 10 * MIN; assert.strictEqual(await get(), 'copy'); deep(asked, ['service', OURS]);
  now += DAY - 1; await get(); deep(asked, [OURS], 'a day the second time');
  now += 1; service = () => ({ from: 'service' });
  assert.strictEqual(await get(), 'service');
  service = silent; await get(); now += 10 * MIN; service = says(429); // reached again: forgotten, and a refusal is never a day
  assert.strictEqual(await get(), 'copy'); now += 10 * MIN; await get(); deep(asked, ['service', OURS]);
  now += 10 * MIN; await get(); deep(asked, ['service', OURS]);

  // Missing there is missing. A service too slow to wait for has the copy beside it.
  ours = copy('', 404); assert.strictEqual(await get(), 'HTTP 404');
  now += DAY; ours = copy('{"from":"copy"}'); slow = []; service = () => new Promise(() => {});
  const waits = get(); await settle(); slow.forEach(f => f()); assert.strictEqual(await waits, 'copy');

  // Ours broken in any way: the service's own outcome, and nothing sent to it for 1, 5, 25 and then 60 minutes.
  now += DAY; service = says(503);
  for (const broken of [copy('<h1>no</h1>'), copy('{"from":"co'), copy('{}', 502)]) { ours = broken; assert.strictEqual(await get(), 'HTTP 503'); }
  const down = [silent, copy('{"from":"stranger"}', 200, {}), () => ({ status: 0, statusText: 'Timed out', headers: {}, bodyBase64: '' }), silent, silent];
  for (const [i, m] of [1, 5, 25, 60, 60].entries()) {
    ours = down[i]; assert.strictEqual(await get(), 'HTTP 503'); deep(asked, ['service', OURS]);
    now += m * MIN - 1; await get(); deep(asked, ['service'], 'left alone');
    now += 1;
  }
  ours = () => ({ status: 0, statusText: 'No such address', headers: {}, bodyBase64: '' }); await get(); now += 10e3; // only offline
  ours = copy('error code: 1027', 429, {}); await get(); deep(asked, ['service', OURS]);
  now = (Math.floor(now / DAY) + 1) * DAY - 1; await get(); deep(asked, ['service'], 'its day is used up');
  now += 1; ours = copy('{"from":"copy"}'); assert.strictEqual(await get(), 'copy');

  // A title kept from another day: at once, and then as it is now. One from today: not asked for. New episodes: always.
  now += DAY; app = start();
  const film = name => () => ({ meta: { id: 'tt1', type: 'movie', name } });
  const open = async () => { const got = []; asked = []; got.push((await app.getMeta('movie', 'tt1', m => got.push(m.name))).name); return got; };
  service = film('Old'); deep(await open(), ['Old']);
  app = start(); service = film('New'); deep(await open(), ['Old']); deep(asked, []);
  assert.strictEqual((await app.getMeta('movie', 'tt1')).name, 'New', 'without a page it waits for what is new');
  now += 90 * DAY; app = start(); service = film('Newer'); deep(await open(), ['Old', 'Newer']);
  deep(await open(), ['Newer']); deep(asked, [], 'once while the app is open');
  now += 2 * DAY; app = start(); service = says(500); deep(await open(), ['Newer', 'Newer'], 'nothing new to be had');
  service = url => /find/.test(url) ? { movie_results: [{ id: 5 }] } : { credits: { cast: [{ id: 1, name: 'Ann' }] } };
  assert.strictEqual((await app.tmdbTitle('tt1', 'movie')).cast[0].name, 'Ann');
  now += 2 * DAY; app = start(); service = silent; ours = silent;
  const cast = []; cast.push((await app.tmdbTitle('tt1', 'movie', t => cast.push(t.cast[0].name))).cast[0].name); deep(cast, ['Ann', 'Ann']);

  // A series Cinemeta has nothing for: TMDB's episodes, twenty seasons to a question, and what Cinemeta did say stays.
  app = start();
  const answers = meta => url => /\/meta\//.test(url) ? meta : /\/find\//.test(url) ? { tv_results: [{ id: 90 }] }
    : /append/.test(url) ? Object.assign({}, ...url.match(/season\/\d+/g).map(s => ({ [s]: { episodes: [{ season_number: +s.slice(7), episode_number: 2, name: 'Two', still_path: '/s.jpg', air_date: '2003-09-10', runtime: 45 }] } })))
      : { name: 'Mayday', first_air_date: '2003-09-03', genres: [{ name: 'Documentary' }], seasons: Array.from({ length: 28 }, (x, i) => ({ season_number: i })) };
  service = answers({});
  const show = await app.getMeta('series', 'tt0386950');
  deep([show.name, show.type, show.releaseInfo, show.runtime, show.genres, app.episodesOf(show).length], ['Mayday', 'series', '2003', '45 min', ['Documentary'], 28]);
  deep(app.episodesOf(show)[0], { id: 'tt0386950:1:2', season: 1, episode: 2, name: 'Two', overview: '', thumbnail: 'https://image.tmdb.org/t/p/w300/s.jpg', released: '2003-09-10T00:00:00.000Z' });
  service = answers({ meta: { id: 'tt7', type: 'series', name: 'Ours', imdbRating: '8.1', videos: [] } });
  const ours7 = await app.getMeta('series', 'tt7');
  deep([ours7.name, ours7.imdbRating, app.episodesOf(ours7).length], ['Ours', '8.1', 28]);
  // Seasons numbered by year count from 1, as releases and addons do; the specials and others stay.
  const numbered = async (id, ...eps) => {
    service = () => ({ meta: { id, type: 'series', name: 'Show', videos: eps.map(e => ({ id: id + ':' + e.join(':'), season: e[0], episode: e[1] })) } });
    return app.episodesOf(await app.getMeta('series', id)).map(v => v.season + 'x' + v.episode + '=' + v.id);
  };
  deep(await numbered('tt21', [2006, 1], [2004, 2], [2004, 1], [0, 1]), ['1x1=tt21:1:1', '1x2=tt21:1:2', '2x1=tt21:2:1', '0x1=tt21:0:1']);
  deep(await numbered('tt22', [3, 1], [1, 1]), ['1x1=tt22:1:1', '3x1=tt22:3:1']);
  service = url => /\/meta\//.test(url) ? {} : silent();
  await assert.rejects(app.getMeta('series', 'tt8'), /No details/);
  console.log('spare ok');
})().catch(e => { console.error(e); process.exit(1); });
