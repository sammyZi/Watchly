// node test/plugins.test.js — plugins.js against Plugins.kt, and a plugin run as the page they run behind puts it together
// (app/plugins.html, made here by build.mjs), in a context with no more than a worker has. Whether the browser itself keeps
// that page shut, the app asks on each TV before it runs one: pluginFrame().
'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');
const at = f => path.join(__dirname, '..', f);
const deep = (a, b) => assert.deepStrictEqual(JSON.parse(JSON.stringify(a)), b);

const ctx = vm.createContext({
  console, setTimeout, clearTimeout, Promise, JSON, Date, Math, URL, navigator: { language: 'en-GB' }, TV: { platform: 'web', getJSON: () => Promise.reject(new Error('offline')) },
  localStorage: { getItem: () => null, setItem() {}, removeItem() {}, key: () => null, length: 0 },
  document: { documentElement: { style: { setProperty() {} } }, createElement: () => ({ style: {} }), getElementById: () => null, addEventListener() {} }
});
ctx.window = ctx;
vm.runInContext(['core.js', 'pick.js', 'data.js', 'plugins.js'].map(f => fs.readFileSync(at('app/' + f), 'utf8')).join('\n'), ctx);
const run = js => vm.runInContext(js, ctx);

const link = run('pluginManifest');
assert.strictEqual(link('host/x/'), 'https://host/x/manifest.json');
assert.strictEqual(link('https://host/x/manifest.json?k=1'), 'https://host/x/manifest.json?k=1');
assert.strictEqual(link('file:///etc/x'), null);

const repo = run('toPluginRepo'), r = repo('https://host/x/manifest.json', { name: 'Mine', version: '1.2', scrapers: [
  { id: 'a', name: 'A', filename: 'providers/a.js', supportedTypes: ['movie'] }, { id: 'b', name: 'B', filename: 'https://other/b.js' },
  { id: 'off', filename: 'c.js', enabled: false }, { id: 'ios', filename: 'd.js', supportedPlatforms: ['ios'] }, { id: 'not', filename: 'e.js', disabledPlatforms: ['Android'] }] });
deep(r.plugins.map(p => p.link), ['https://host/x/providers/a.js', 'https://other/b.js']);
deep(r.plugins.map(p => p.types), [['movie'], ['movie', 'tv']]);
assert.strictEqual(repo('https://host/manifest.json', { name: 'An addon', resources: ['stream'] }), null);
assert.strictEqual(repo('https://host/manifest.json', null), null);

const hash = 'a'.repeat(40);
const streams = run('pluginStreams')([
  { name: 'Src', title: 'Film 2020', url: 'https://cdn.test/x.mp4', quality: '1080p', size: '1.5 GB', headers: { Referer: 'https://src/', Range: 'bytes=0-' } },
  { title: 'Magnet 720p', url: 'magnet:?xt=urn:btih:' + hash + '&tr=udp%3A%2F%2Ft%3A1', seeders: 12 }, { title: 'Nothing to play' }, null,
  { url: 'http://192.168.1.1/x' }, { url: { url: 'http://127.1/x' } }, { url: 'http://[::1]/x' }, { url: 'http://localhost:6987/x' }, { url: 'http://2130706433/x' }, { url: 'javascript:alert(1)' }]);
assert.strictEqual(streams.length, 2);
deep(streams[0].behaviorHints, { proxyHeaders: { request: { Referer: 'https://src/' } } });
deep([streams[1].infoHash, streams[1].sources], [hash, ['tracker:udp://t:1']]);
const hits = run('toHits')(streams, 'movie', { name: 'Src' });
assert.strictEqual(hits.length, 2);

/* ---------- As it runs ---------- */
require('child_process').execFileSync(process.execPath, ['build.mjs', 'keys'], { cwd: at('.'), stdio: 'ignore' });
const html = fs.readFileSync(at('app/plugins.html'), 'utf8'), script = /<script>([\s\S]*)<\/script>/.exec(html)[1];
assert.ok(/default-src 'none'/.test(html) && !/connect-src/.test(html) && html.split('</script').length === 2);
let hear;
const got = {}, app = { postMessage: m => { if (m.id && !m.fetch) got[m.id](m); else if (m.fetch) hear({ source: app, data: { id: m.id, n: m.n, r: site(m.fetch) } }); } };
const site = q => q.url === 'https://a.test/' ? { ok: true, status: 200, url: q.url, headers: { 'content-type': 'text/html; charset=windows-1252' }, bodyBase64: 'Y2Fm6Q==' } : { ok: false, status: 0, statusText: 'no', url: q.url, headers: {}, bodyBase64: '' };
class Worker {
  constructor(parts) {
    const w = vm.createContext({ setTimeout, clearTimeout, URL, TextDecoder, TextEncoder, atob, btoa, console }), heard = [];
    w.self = w;
    w.addEventListener = (_, f) => heard.push(f);
    w.postMessage = m => setImmediate(() => this.onmessage({ data: JSON.parse(JSON.stringify(m)) }));
    this.postMessage = data => heard.forEach(f => f({ data }));
    setImmediate(() => { try { vm.runInContext(parts.join(''), w); } catch (e) { this.onerror({ message: e.message, preventDefault() {} }); } });
  }
  terminate() {}
}
const page = vm.createContext({ setTimeout: () => 0, Worker, URL: { createObjectURL: b => b, revokeObjectURL() {} }, Blob: function (parts) { return parts; }, addEventListener: (_, f) => { hear = f; }, parent: app });
page.window = page;
vm.runInContext(script, page);
let n = 0;
const plugin = (code, args) => new Promise((ok, no) => { const id = ++n; got[id] = m => 'answer' in m ? ok(JSON.parse(m.answer)) : no(new Error(m.fail)); hear({ source: app, data: { id, run: { name: 'test', code, args: args || ['603', 'movie', null, null] } } }); });

(async () => {
  const l = await plugin(`
    const cheerio = require('cheerio'), CryptoJS = require('crypto-js');
    async function getStreams(id, type, season, episode) {
      await new Promise(done => setTimeout(done, 5));
      const page = cheerio.load('<div><p>a</p><script>no()</script><p>b <b>c</b>d</p></div><ul><li class="s" data-u="/1">One</li><li class="s" data-u="/2">Two</li></ul>');
      const out = [];
      page('.s').each((i, el) => out.push({ title: page(el).text(), url: new URL(page(el).attr('data-u'), 'https://host/a').href, md5: CryptoJS.MD5('x').toString(), args: [id, type, season, episode].join() }));
      out.push(page('div').text(), page('li:contains("two")').text(), page('li:eq(0)').text(), page('li').first().next().text(), page('p').last().html(), page('li[').length);
      out.push(await (await fetch('https://a.test/')).text(), (await fetch('http://10.0.0.1/')).status);
      return out;
    }
    module.exports = { getStreams };`, ['603', 'tv', 2, 3]);
  deep(l, [{ title: 'One', url: 'https://host/1', md5: '9dd4e461268c8034f5c8564e155c67a6', args: '603,tv,2,3' }, { title: 'Two', url: 'https://host/2', md5: '9dd4e461268c8034f5c8564e155c67a6', args: '603,tv,2,3' },
    'a b cd', 'Two', 'One', 'Two', 'b <b>c</b>d', 0, 'café', 0]);
  await assert.rejects(plugin('module.exports.getStreams = async () => { throw new Error("nope") }'), /^Error: nope$/);
  await assert.rejects(plugin('this is not javascript'));
  await assert.rejects(plugin('var x = 1'), /No getStreams/);
  console.log('plugins ok');
})().catch(e => { console.error(e); process.exit(1); });
