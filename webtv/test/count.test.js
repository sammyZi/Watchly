// node test/count.test.js — data.js's daily count: once a day, only after the terms, only on a TV, and no more than the policy says.
'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const mem = {}, sent = [];
let up = true;
const ctx = vm.createContext({
  console, setTimeout, clearTimeout, Promise, JSON, Date, Math, URL,
  navigator: { language: 'en' },
  localStorage: { getItem: k => (k in mem ? mem[k] : null), setItem: (k, v) => { mem[k] = String(v); }, removeItem: k => { delete mem[k]; } },
  document: { documentElement: { style: { setProperty() {} } }, createElement: () => ({ style: {} }), getElementById: () => null, addEventListener() {} },
  TV: { platform: 'webos', getJSON: () => Promise.reject(new Error('offline')) },
  KEYS: { PARTY_URL: 'https://relay.test/', VERSION: '2.6.0' },
  fetch: (url, o) => { sent.push([url, JSON.parse(o.body)]); return up ? Promise.resolve({ ok: true }) : Promise.reject(new Error('offline')); },
  stremioLib: { list: [], paused: [], films: {} }, nuvioLib: { list: [], paused: [], films: {} }
});
ctx.window = ctx;
const read = f => fs.readFileSync(path.join(__dirname, '..', 'app', f), 'utf8');
vm.runInContext(read('core.js') + '\n' + read('data.js') + '\nthis.store = store; this.setLegal = l => { legal = l; };', ctx);
const go = async () => { sent.length = 0; ctx.dailyCount(); ctx.dailyCount(); await new Promise(r => setTimeout(r, 5)); return sent.length; };
const today = new Date().toISOString().slice(0, 10);

(async () => {
  assert.strictEqual(await go(), 0, 'nothing before the terms are read');
  ctx.setLegal({ updated: 'v2' });
  ctx.store.set('agreed', 'v1');
  assert.strictEqual(await go(), 0, 'nothing while changed terms wait');
  ctx.store.set('agreed', 'v2');
  up = false;
  assert.strictEqual(await go(), 1);
  assert.strictEqual(ctx.store.get('count-last', null), null, 'offline: tried again later');
  up = true;
  assert.strictEqual(await go(), 1, 'two calls at once send one');
  assert.deepStrictEqual(sent, [['https://relay.test/ping', { app: 'lg', v: '2.6.0', month: true, first: true }]]);
  assert.strictEqual(ctx.store.get('count-last', null), today);
  assert.strictEqual(await go(), 0, 'once a day');
  ctx.store.set('count-last', '');
  await go();
  assert.deepStrictEqual([sent[0][1].month, sent[0][1].first], [true, false], 'here before there was a count');
  ctx.store.set('count-last', today.slice(0, 8) + '00');
  ctx.TV.platform = 'tizen';
  await go();
  assert.deepStrictEqual(sent[0][1], { app: 'samsung', v: '2.6.0', month: false, first: false });
  ctx.store.set('count-last', null);
  ctx.store.set('count-off', true);
  assert.strictEqual(await go(), 0, 'switched off');
  ctx.store.set('count-off', null);
  ctx.TV.platform = 'browser';
  assert.strictEqual(await go(), 0, 'the test page on a PC is not a TV');
  console.log('count: ok');
})().catch(e => { console.error(e); process.exit(1); });
