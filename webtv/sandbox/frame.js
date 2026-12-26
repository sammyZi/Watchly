// The page plugins run behind (app/plugins.html, which build.mjs makes of this, worker.js, world.js and crypto-js.js).
// The app holds it in an iframe with sandbox="allow-scripts": an origin of its own, so nothing of the app's page, storage
// or sign-ins; its CSP opens no connection to anywhere. Each run is a worker of its own under both, so a plugin has no
// page either — nowhere to navigate to, no WebRTC — and one stuck in a loop is ended without the app having noticed.
// From the app: { check: url }, { id, run: { name, code, args } }, { id, n, r } (a fetch's answer), { id, stop }.
// To it: { checked }, { id, fetch, n }, { id, answer }, { id, fail }.
'use strict';
const runs = {}, app = window.parent;
const say = m => app.postMessage(m, '*');
function start(parts) {
  const url = URL.createObjectURL(new Blob(parts, { type: 'text/javascript' }));
  const w = new Worker(url);
  setTimeout(() => URL.revokeObjectURL(url), 10000);
  return w;
}
function end(id) { if (runs[id]) runs[id].terminate(); delete runs[id]; }

// Before any plugin runs: is it shut in here, on this TV? The service at [url] answers anyone who can ask it.
function check(url) {
  let stored = true;
  try { stored = !!window.localStorage; } catch (e) { stored = false; }
  if (stored || window.origin === 'file://') return say({ checked: false });
  const u = JSON.stringify(url);
  let w;
  const over = ok => { if (w) w.terminate(); w = null; say({ checked: ok }); };
  try {
    w = start(['Promise.all([fetch(' + u + ').then(function(){return 1},function(){return 0}),fetch(' + u + ',{mode:"no-cors"}).then(function(){return 1},function(){return 0}),',
      'new Promise(function(r){try{var x=new XMLHttpRequest();x.open("GET",' + u + ');x.onload=function(){r(1)};x.onerror=function(){r(0)};x.send()}catch(e){r(0)}}),',
      'new Promise(function(r){try{importScripts(' + u + ');r(1)}catch(e){r(e.name==="SyntaxError"?1:0)}})',
      ']).then(function(l){postMessage(l.join("")==="0000")})']);
    w.onmessage = e => over(e.data === true);
    w.onerror = () => over(false);
  } catch (e) { over(false); }
}

function run(id, o) {
  try {
    const w = runs[id] = start([';', PARTS.worker, '\n;var SCRAPER_ID = ' + JSON.stringify(o.name) + ', SCRAPER_SETTINGS = {};\n', PARTS.world,
      // Large, and most plugins do without it.
      /crypto/i.test(o.code) ? '\n;' + PARTS.crypto : '', '\n;var module = { exports: {} }; var exports = module.exports;\n(function() {\n', o.code, '\n})();\n',
      '(async function() { try { var getStreams = module.exports.getStreams || globalThis.getStreams; if (!getStreams) throw new Error("No getStreams in this plugin");',
      '__answer(JSON.stringify((await getStreams.apply(null, ' + JSON.stringify(o.args) + '.map(function(a) { return a === null ? undefined : a; }))) || [])); } catch (e) { __fail(e && e.message || e); } })();']);
    w.onmessage = e => {
      const m = e.data || {};
      if (m.fetch) return say({ id, fetch: m.fetch, n: m.n });
      end(id);
      say('answer' in m ? { id, answer: m.answer } : { id, fail: String(m.fail) });
    };
    w.onerror = e => { e.preventDefault(); end(id); say({ id, fail: String(e.message) }); };
  } catch (e) { end(id); say({ id, fail: String(e.message) }); }
}

window.addEventListener('message', e => {
  if (e.source !== app) return;
  const m = e.data;
  if (m.check) check(m.check);
  else if (m.run) run(m.id, m.run);
  else if (m.stop) end(m.id);
  else if (runs[m.id]) runs[m.id].postMessage({ n: m.n, r: m.r });
});
say({ ready: true });
