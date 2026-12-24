// A service that ended while the app is open is started again, once, and what was asked is answered. node test/service.test.js
'use strict';
const assert = require('assert'), fs = require('fs'), path = require('path'), vm = require('vm');
let up = true, starts = 0;
const fetch = url => up || !/127\.0\.0\.1/.test(url) ? Promise.resolve({ ok: !/gone/.test(url), status: 404, json: () => Promise.resolve({ url }) }) : Promise.reject(new TypeError('Failed to fetch'));
const window = { PalmSystem: {}, addEventListener() {}, PalmServiceBridge: function () { this.call = uri => { if (/start$/.test(uri)) { starts++; up = true; } }; } };
const ctx = vm.createContext({ window, fetch, TypeError, document: { addEventListener() {}, body: {}, createElement: () => ({ focus() {} }) }, navigator: { userAgent: '' }, setTimeout, clearTimeout, console, Promise });
vm.runInContext(fs.readFileSync(path.join(__dirname, '../app/tv.js'), 'utf8'), ctx);
const TV = ctx.TV;
(async () => {
  const base = await TV.service();
  assert.strictEqual(starts, 1);
  up = false;
  const got = await Promise.all([TV.getJSON(base + '/a'), TV.getJSON(base + '/b')]);
  assert.deepStrictEqual(got.map(x => x.url), [base + '/a', base + '/b']);
  assert.strictEqual(starts, 2, 'started again once for both');
  await assert.rejects(TV.getJSON(base + '/gone'), /404/);
  assert.strictEqual(starts, 2, 'an answer it does not like is no reason to');
  console.log('service: ok');
  process.exit(0);
})().catch(e => { console.error(e); process.exit(1); });
