// A Samsung TV's torrent service is started the way its Tizen version takes. node test/launch.test.js
'use strict';
const assert = require('assert'), fs = require('fs'), path = require('path'), vm = require('vm');
const src = fs.readFileSync(path.join(__dirname, '../app/tv.js'), 'utf8');
const tick = () => new Promise(r => setTimeout(r, 5));

/** What a set of this version is asked for; `start` is its Service's, `module` whether it has wrt:service. */
async function asked(version, { start = () => new Promise(() => {}), module = true } = {}) {
  const did = [];
  const tizen = {
    ApplicationControl: function (op) { this.op = op.split('/').pop(); },
    systeminfo: { getCapability() { if (!version) throw new Error('unknown'); return version; } },
    tvinputdevice: { registerKeyBatch() {} },
    application: { getCurrentApplication: () => ({ appInfo: { packageId: 'P' } }), launchAppControl(c, id, ok) { did.push(c.op + ' ' + id); if (ok) ok(); } }
  };
  const window = { tizen, addEventListener() {} };
  const document = { addEventListener() {}, body: {}, createElement: () => ({}), head: { appendChild(s) {
    if (s.type !== 'module') return; // Samsung's own webapis.js
    did.push(s.type);
    if (!module) return setTimeout(s.onerror);
    setTimeout(() => window.startWatchlyService(function (id) { this.start = () => { did.push('Service ' + id); return start(); }; }));
  } } };
  const ctx = vm.createContext({ window, tizen, document, fetch: () => Promise.resolve({ ok: true, json: () => ({}) }), navigator: { userAgent: '' }, setTimeout, clearTimeout, console, Promise });
  vm.runInContext(src, ctx);
  await ctx.TV.service();
  await tick(); await tick();
  return did.join(', ');
}
(async () => {
  for (const v of ['5.5', '8.0', '']) assert.strictEqual(await asked(v), 'default P.Torrent', v);
  for (const v of ['9.0', '10.0']) assert.strictEqual(await asked(v), 'module, Service P.Torrent', v);
  assert.strictEqual(await asked('10.0', { start: () => Promise.reject(new Error('no')) }), 'module, Service P.Torrent, default P.Torrent');
  assert.strictEqual(await asked('9.0', { module: false }), 'module, default P.Torrent');
  console.log('launch: ok');
  process.exit(0);
})().catch(e => { console.error(e); process.exit(1); });
