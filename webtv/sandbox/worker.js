// What world.js (tv/core/src/main/resources/plugins/) asks of its host, in the worker a plugin runs in: PluginRuntime.kt's
// functions. build.mjs bundles this with its HTML parser and frame.js puts it before world.js and the plugin.
// A worker has no page, and this one's origin and CSP leave it no storage and no network; what it says to frame.js is
// a request passed on, or its answer.
import { parseDocument } from 'htmlparser2';
import { selectAll } from 'css-select';
import render from 'dom-serializer';

const scope = self, say = scope.postMessage.bind(scope), NativeURL = scope.URL, Decoder = scope.TextDecoder;
scope.globalThis = scope.window = scope.global = scope;
// The CSP is what keeps the network shut; these are gone so a plugin that looks for them takes the way that works.
['XMLHttpRequest', 'WebSocket', 'EventSource', 'WebTransport', 'importScripts', 'indexedDB', 'caches', 'Worker', 'SharedWorker', 'BroadcastChannel'].forEach(k => {
  try { Object.defineProperty(scope, k, { value: undefined }); } catch (e) { /* this browser won't, and the CSP stands */ }
});

const waiting = {};
let asked = 0;
scope.addEventListener('message', e => { const m = e.data, go = waiting[m.n]; delete waiting[m.n]; if (go) go(m.r); });
scope.__native_fetch = (url, method, headers, kind, body, follow) => new Promise(go => { waiting[++asked] = go; say({ fetch: { url: String(url), method, headers: JSON.parse(headers), kind, body, follow }, n: asked }); }).then(r => {
  const bytes = Uint8Array.from(atob(r.bodyBase64), c => c.charCodeAt(0)), set = (/charset=["']?([\w-]+)/i.exec(r.headers['content-type'] || '') || [])[1];
  try { r.body = new Decoder(set || 'utf-8').decode(bytes); } catch (e) { r.body = new Decoder('utf-8').decode(bytes); }
  return JSON.stringify(r);
});
scope.__answer = text => say({ answer: String(text) });
scope.__fail = text => say({ fail: String(text) });

scope.__parse_url = s => {
  let u = {};
  try { u = new NativeURL(s); } catch (e) { /* not one: empty, as on Android */ }
  return JSON.stringify({ protocol: u.protocol || '', host: u.host || '', hostname: u.hostname || '', port: u.port || '', pathname: u.pathname || '/', search: u.search || '', hash: u.hash || '' });
};

/* ---------- cheerio: the pages open, and the elements picked out of them, by the ids it knows them by ---------- */
const DOCS_MAX = 8;
let docs = {}, order = [], found = {}, next = 0;
scope.__cheerio_load = html => {
  const id = 'd' + next++;
  docs[id] = parseDocument(String(html));
  order.push(id);
  if (order.length > DOCS_MAX) { const old = order.shift(); delete docs[old]; Object.keys(found).forEach(k => { if (k.indexOf(old + ':') === 0) delete found[k]; }); }
  return id;
};
const keep = (doc, el) => { const id = doc + ':' + next++; found[id] = el; return id; };
// jsoup's own words for two of them, which plugins are written to: :contains is any case, :eq counts among its siblings.
const meant = sel => String(sel).replace(/:contains\(\s*["']?([^"')]*)["']?\s*\)/g, ':icontains("$1")').replace(/:eq\((\d+)\)/g, (_, n) => ':nth-child(' + (Number(n) + 1) + ')');
const select = (doc, from, sel) => { let l = []; try { l = from ? selectAll(meant(sel), from) : []; } catch (e) { /* not a selector: nothing, as on Android */ } return JSON.stringify(l.map(el => keep(doc, el))); };
scope.__cheerio_select = (doc, sel) => select(doc, docs[doc], sel);
scope.__cheerio_find = (doc, id, sel) => select(doc, found[id], sel);
const INLINE = /^(a|abbr|b|bdi|bdo|cite|code|data|del|dfn|em|font|i|img|ins|kbd|label|mark|q|s|samp|small|span|strong|sub|sup|time|tt|u|var|wbr|button|input|select)$/;
const textOf = n => n.type === 'text' ? n.data : n.type === 'script' || n.type === 'style' || !n.children ? '' : INLINE.test(n.name) ? n.children.map(textOf).join('') : ' ' + n.children.map(textOf).join('') + ' ';
scope.__cheerio_text = (doc, ids) => String(ids).split(',').map(id => found[id] ? textOf(found[id]).replace(/\s+/g, ' ').trim() : '').join(' ');
const inner = n => n ? render(n.children) : '';
scope.__cheerio_html = (doc, id) => inner(id ? found[id] : docs[doc]);
scope.__cheerio_inner_html = (doc, id) => inner(found[id]);
scope.__cheerio_attr = (doc, id, name) => (found[id] && found[id].attribs[String(name).toLowerCase()]) || '__UNDEFINED__';
const beside = way => (doc, id) => { let n = found[id]; do n = n && n[way]; while (n && !n.attribs); return n ? keep(doc, n) : '__NONE__'; };
scope.__cheerio_next = beside('next');
scope.__cheerio_prev = beside('prev');
