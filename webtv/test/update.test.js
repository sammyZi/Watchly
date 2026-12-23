// node test/update.test.js — data.js's new-version check: only a newer release holding this TV's own file, said once.
'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');

let answer, asked = 0;
const ctx = vm.createContext({
  console, setTimeout, clearTimeout, Promise, JSON, Date, Math, URL,
  navigator: { language: 'en' },
  localStorage: { getItem: () => null, setItem() {}, removeItem() {} },
  document: { documentElement: { style: { setProperty() {} } }, createElement: () => ({ style: {} }), getElementById: () => null, addEventListener() {} },
  TV: { platform: 'webos', getJSON: () => { asked++; return answer ? Promise.resolve(answer) : Promise.reject(new Error('offline')); } },
  KEYS: { VERSION: '2.5.0' },
  stremioLib: { list: [], paused: [], films: {} }, nuvioLib: { list: [], paused: [], films: {} }
});
ctx.window = ctx;
const read = f => fs.readFileSync(path.join(__dirname, '..', 'app', f), 'utf8');
vm.runInContext(read('core.js') + '\n' + read('data.js') + '\nthis.reset = () => { newVersion = null; versionAsked = 0; }; this.later = () => { versionAsked = 0; };', ctx);
const release = (tag, names) => ({ tag_name: tag, assets: names.map(name => ({ name })) });
const said = async () => { const all = []; ctx.checkUpdate(m => all.push(m)); await new Promise(r => setTimeout(r, 5)); return all; };

(async () => {
  assert(ctx.isNewer('v2.10.0', '2.9.0') && ctx.isNewer('2.5.1', '2.5.0') && !ctx.isNewer('v2.5.0', '2.5.0') && !ctx.isNewer('2.4.9', '2.5.0'));
  assert.deepStrictEqual(await said(), [], 'offline: nothing said');
  answer = release('v2.6.0', ['Beta-Watchly-lg-v2.6.0.ipk', 'Beta-Watchly-samsung-v2.6.0.wgt']);
  assert.deepStrictEqual(await said(), ['Version 2.6.0 is ready — see Settings'], 'and asked again after');
  const n = asked;
  assert.deepStrictEqual(await said(), []);
  assert.strictEqual(asked, n, 'not at every return to the app');
  ctx.later();
  assert.deepStrictEqual(await said(), [], 'the same version is said once');
  ctx.reset();
  answer = release('v2.6.0', ['Beta-Watchly-samsung-v2.6.0.wgt', 'Watchly-tv-v2.6.0-universal.apk']);
  assert.deepStrictEqual(await said(), [], 'a release without this TV\'s file');
  ctx.reset(); ctx.TV.platform = 'tizen';
  assert.strictEqual((await said()).length, 1, 'Samsung looks for its own');
  ctx.reset();
  answer = release('v2.5.0', ['Watchly-samsung-v2.5.0.wgt']);
  assert.deepStrictEqual(await said(), [], 'already on it');
  console.log('update: ok');
})().catch(e => { console.error(e); process.exit(1); });
