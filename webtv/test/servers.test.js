// node test/servers.test.js — servers.js against MediaServers.kt: addresses, matching, sign-in, every version found,
// and the token only ever in a link as it is played.
'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');
const deep = (a, b) => assert.deepStrictEqual(JSON.parse(JSON.stringify(a)), b);

const mem = {}, asked = [];
let answer = () => null;
const ctx = vm.createContext({
  console, setTimeout, clearTimeout, Promise, JSON, Date, Math, URL, Uint8Array, crypto: globalThis.crypto,
  navigator: { language: 'en-GB' },
  localStorage: { getItem: k => (k in mem ? mem[k] : null), setItem: (k, v) => { mem[k] = String(v); }, removeItem: k => { delete mem[k]; }, key: i => Object.keys(mem)[i], get length() { return Object.keys(mem).length; } },
  document: { documentElement: { style: { setProperty() {} } }, createElement: () => ({ style: {} }), getElementById: () => null, addEventListener() {} },
  TV: { platform: 'web', getJSON: (url, ms, o) => { asked.push([url, o]); const r = answer(url, o); return r ? Promise.resolve(r) : Promise.reject(Object.assign(new Error('HTTP 404'), { status: 404 })); } }
});
ctx.window = ctx;
const read = f => fs.readFileSync(path.join(__dirname, '..', 'app', f), 'utf8');
vm.runInContext(read('core.js') + '\n' + read('pick.js') + '\n' + read('data.js') + '\n' + read('servers.js') + '\nthis.pstore = pstore;', ctx);
const run = js => vm.runInContext(js, ctx);
run('pstore.who = { id: "p1", name: "Sam" }');

deep(run('serverAddresses')('192.168.1.5:8096/web/index.html'), ['https://192.168.1.5:8096', 'http://192.168.1.5:8096']);
deep(run('serverAddresses')(' http://tv.example/jf/web/#/home '), ['http://tv.example/jf']);
deep(run('serverAddresses')('ftp://x'), []);
deep(run('serverAddresses')('http://me:pw@x'), []);

const is = run('isServerTitle'), film = { name: 'Tears of Steel', releaseInfo: '2012' };
assert.ok(is('tt1', 'Other', 0, 'tt1', film));
assert.ok(!is('tt2', 'Tears of Steel', 2012, 'tt1', film));
assert.ok(is(null, 'tears of steel (2012)', 2012, 'tt1', film));
assert.ok(!is(null, 'Tears of Steel', 2013, 'tt1', film));
assert.ok(!is(null, 'Tears of Steel', 0, 'tt1', film));
assert.strictEqual(run('plexImdb')({ guid: 'com.plexapp.agents.imdb://tt0133093?lang=en' }), 'tt0133093');
deep([[1920, 800], [3840, 1600], [1280, 534], [640, 480]].map(x => run('qualityOf')(x[0], x[1])), ['1080p', '4K', '720p', null]);

// Plex: home first, relay last, never plain http away from home; a film in two files left out.
const plex = run('parsePlexServers')([{ provides: 'server', clientIdentifier: 'P', accessToken: 'tok', name: 'Den', connections: [
  { uri: 'https://r.plex.direct:443', relay: true }, { uri: 'http://9.9.9.9:32400', local: false }, { uri: 'https://9-9-9-9.plex.direct:32400' },
  { uri: 'https://h.plex.direct:32400', local: true, address: '192.168.1.9', port: 32400 }] }, { provides: 'player' }], 'sam');
deep(plex.length, 1);
deep(plex[0].urls, ['https://h.plex.direct:32400', 'http://192.168.1.9:32400', 'https://9-9-9-9.plex.direct:32400', 'https://r.plex.direct:443']);
const cut = run('plexHits')(plex[0], { Media: [{ width: 1920, height: 800, Part: [{ key: '/library/parts/1/f.mkv', file: '/m/Film.mkv', size: 5 }] }, { Part: [{ key: '/a' }, { key: '/b' }] }] }, 'movie');
deep(cut.map(x => [x.id, x.name, x.quality, x.size, x.addon, x.direct]), [['https://h.plex.direct:32400/library/parts/1/f.mkv', 'Film.mkv', '1080p', 5, 'Den', true]]);

(async () => {
  // An Emby that lists one version and has two, signed in to over http as nothing answers https.
  const src = (id, w, h) => ({ Id: id, Path: '/m/Film ' + h + '.mkv', Size: 9, MediaStreams: [{ Type: 'Video', Width: w, Height: h }] });
  answer = (url, o) => {
    if (/cinemeta|strem\.io/.test(url)) return /series/.test(url) ? { meta: { id: 'tt9', name: 'Show', releaseInfo: '2010-2012' } } : { meta: { id: 'tt1', name: 'Film', releaseInfo: '2008' } };
    if (!/^http:\/\/nas:8096\//.test(url)) return null;
    if (/System\/Info/.test(url)) return { Id: 'E', ServerName: 'Nas', ProductName: 'Emby Server' };
    if (/Authenticate/.test(url)) return { AccessToken: 'SECRET', User: { Id: 'u', Name: 'sam' } };
    if (/Views$/.test(url)) return { Items: [{ Id: '1', Name: 'Films', CollectionType: 'movies' }, { Id: '2', Name: 'Shows', CollectionType: 'tvshows' }, { Id: '3', Name: 'Music', CollectionType: 'music' }] };
    if (/Items\/F$/.test(url)) return { Id: 'F', Name: 'Film', MediaSources: [src('a', 1920, 1080), src('b', 1280, 720)] };
    if (/Items\/EP$/.test(url)) return { Id: 'EP', Name: 'Two', MediaSources: [src('c', 1280, 720)] };
    if (/Episodes/.test(url)) return { Items: [{ Id: 'E1', ParentIndexNumber: 1, IndexNumber: 1 }, { Id: 'EP', ParentIndexNumber: 1, IndexNumber: 2, IndexNumberEnd: 3 }] };
    if (/ParentId=1&/.test(url)) return { Items: [{ Name: 'Film', ProductionYear: 2008, ProviderIds: { Imdb: 'tt1' } }, { Name: 'Home video' }] };
    if (/IncludeItemTypes=Series/.test(url)) return { Items: [{ Id: 'S', Name: 'Show', ProviderIds: { IMDB: 'tt9' } }] };
    if (/AnyProviderIdEquals=imdb.tt1&/.test(url)) return { Items: [{ Id: 'F', Name: 'Film', ProviderIds: { Imdb: 'tt1' }, MediaSources: [src('a', 1920, 1080)] }] };
  };
  await assert.rejects(run('serverSignIn')('', 'sam', ''), /Enter your server's address/);
  await assert.rejects(run('serverSignIn')('nowhere', 'sam', ''), /No Jellyfin or Emby server answered there/);
  const s = await run('serverSignIn')('nas:8096', ' sam ', 'pw');
  deep([s.kind, s.name, s.urls, s.libraries.map(l => l.name)], ['EMBY', 'Nas', ['http://nas:8096'], ['Films', 'Shows']]);
  assert.ok(asked.filter(a => /Views/.test(a[0]))[0][1].headers['X-Emby-Authorization'].indexOf('Token="SECRET"') > 0);

  deep(run('serverShelves')().map(x => x.title), ['Films · Nas', 'Shows · Nas']);
  deep((await run('catalog')('server:E|1')).map(m => [m.id, m.name, m.type]), [['tt1', 'Film', 'movie']]);
  answer = (was => u => /ParentId/.test(u) ? null : was(u))(answer); // off now: last time's stand in
  deep((await run('catalog')('server:E|1')).map(m => m.id), ['tt1']);

  const films = (await run('findSources')('movie', 'tt1')).hits;
  deep(films.map(x => [x.name, x.quality, x.addon]), [['Film 1080.mkv', '1080p', 'Nas'], ['Film 720.mkv', '720p', 'Nas']]);
  deep((await run('findSources')('series', 'tt9:1:3')).hits.map(x => x.id), ['http://nas:8096/Videos/EP/stream?static=true&mediaSourceId=c']);
  // What History keeps, and what is played.
  assert.ok(JSON.stringify(films).indexOf('SECRET') < 0);
  assert.strictEqual(run('toHits')([films[1].stream], 'movie', { name: '' })[0].quality, '720p');
  assert.strictEqual(await run('signed')(films[0].stream.url), 'http://nas:8096/Videos/F/stream?static=true&mediaSourceId=a&api_key=SECRET');
  assert.strictEqual(await run('signed')('http://nas:80961/x'), 'http://nas:80961/x'); // another server's, whatever it starts with
  assert.ok(Object.keys(mem).filter(k => mem[k].indexOf('SECRET') >= 0).join() === 'watchly.servers', 'the token is in one place');
  run('saveServers(servers.map(x => Object.assign({}, x, { on: false })))');
  deep([run('serverShelves')().length, (await run('findSources')('movie', 'tt1')).hits.length], [0, 0]);
  console.log('servers ok');
})().catch(e => { console.error(e); process.exit(1); });
