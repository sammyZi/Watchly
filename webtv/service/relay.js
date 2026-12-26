// What a plugin asks of the web. Its script runs with no network at all (sandbox/), and the app passes each request on to
// here: POST /plugin/fetch { url, method, headers, kind, body, follow } → { ok, status, statusText, url, headers, bodyBase64 }.
// A plugin is a stranger's code, so nothing on the home network, nor this TV, is asked for it: every address is looked up
// here and checked, for each redirect too, and the connection goes to the very address that was checked.
'use strict';
var dns = require('dns');
var http = require('http');
var https = require('https');
var net = require('net');
var os = require('os');
var urls = require('url');
var zlib = require('zlib');
var ca = require('./audio/mkv').ca;

var BODY_MAX = 2 * 1024 * 1024, ASK_MAX = 4 * 1024 * 1024, WAIT_MS = 30000, HOPS = 10;
var METHODS = /^(GET|HEAD|POST|PUT|PATCH|DELETE|OPTIONS)$/;
var BROWSER = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36';
// Of this one connection, or ours: never the plugin's to say.
var OURS = /^(host|connection|content-length|transfer-encoding|accept-encoding|upgrade|expect|te|trailer|keep-alive|proxy-.*)$/i;

/** An IPv6 address as its eight numbers. */
function groups(ip) {
  ip = ip.split('%')[0];
  var v4 = /^(.*:)(\d+)\.(\d+)\.(\d+)\.(\d+)$/.exec(ip);
  if (v4) ip = v4[1] + (v4[2] * 256 + Number(v4[3])).toString(16) + ':' + (v4[4] * 256 + Number(v4[5])).toString(16);
  var halves = ip.split('::'), a = halves[0] ? halves[0].split(':') : [], b = halves[1] ? halves[1].split(':') : [];
  while (halves.length > 1 && a.length + b.length < 8) a.push('0');
  return a.concat(b).map(function (x) { return parseInt(x, 16); });
}
/** Not the open internet: this TV, the home network, or anything unclear. */
function isHome(ip) {
  var kind = net.isIP(ip);
  if (kind === 4) {
    var p = ip.split('.').map(Number), a = p[0], b = p[1];
    return a === 0 || a === 10 || a === 127 || a >= 224 || (a === 100 && b >= 64 && b < 128) || (a === 169 && b === 254) ||
      (a === 172 && b >= 16 && b < 32) || (a === 192 && (b === 168 || (b === 0 && p[2] === 0))) || (a === 198 && (b === 18 || b === 19));
  }
  if (kind !== 6) return true;
  var g = groups(ip), v4 = function (i) { return isHome([g[i] >> 8, g[i] & 255, g[i + 1] >> 8, g[i + 1] & 255].join('.')); };
  if (g[0] === 0x2002) return v4(1); // 6to4: an IPv4 address inside
  if (g[0] === 0x64 && g[1] === 0xff9b) return g[2] !== 0 || v4(6); // NAT64
  if (g[0] === 0x2001 && g[1] === 0) return true; // Teredo: one too, scrambled
  if ((g[0] & 0xe000) !== 0x2000) return true; // the internet's are 2000::/3: not ::1, fc00::/7, fe80::/10, ff00::/8 or ::ffff:0:0/96
  // What shares this TV's own network has a public address too.
  var nets = os.networkInterfaces();
  return Object.keys(nets).some(function (k) {
    return nets[k].some(function (n) { return net.isIPv6(n.address) && groups(n.address).slice(0, 4).join() === g.slice(0, 4).join(); });
  });
}
/** The address to connect to for [host]: cb(err, ip). One that leads home by any of its addresses is refused. */
function vet(host, cb) {
  var no = function () { cb(new Error('Not an address a plugin may ask')); };
  if (net.isIP(host)) return module.exports.isHome(host) ? no() : cb(null, host);
  dns.lookup(host, { all: true }, function (e, all) {
    if (e) return cb(new Error('No such address'));
    if (!all.length || all.some(function (a) { return module.exports.isHome(a.address); })) return no();
    cb(null, (all.filter(function (a) { return a.family === 4; })[0] || all[0]).address);
  });
}

function sentHeaders(given) {
  var out = {}, names = {};
  Object.keys(given && typeof given === 'object' ? given : {}).forEach(function (k) {
    if (OURS.test(k) || !/^[\w-]+$/.test(k) || /[^\t\x20-\x7e\x80-\xff]/.test(String(given[k])) || names[k.toLowerCase()]) return;
    names[k.toLowerCase()] = 1;
    out[k] = String(given[k]);
  });
  if (!names['user-agent']) out['User-Agent'] = BROWSER;
  out['Accept-Encoding'] = 'gzip';
  return { headers: out, has: names };
}

/** Asks for [q]; cb(err, answer) once. Gives { stop } for a caller that has gone. */
function ask(q, cb) {
  var req = null, over = false, hops = 0;
  var done = function (e, r) { if (over) return; over = true; clearTimeout(timer); cb(e, r); if (req) req.abort(); };
  var timer = setTimeout(function () { done(new Error('Timed out')); }, WAIT_MS);
  var method = String(q.method || 'GET').toUpperCase(), sent = sentHeaders(q.headers), headers = sent.headers;
  var body = q.kind === 'text' ? Buffer.from(String(q.body), 'utf8') : q.kind === 'base64' ? Buffer.from(String(q.body), 'base64') : null;
  if (!METHODS.test(method)) { done(new Error('Not a method a plugin may use')); return { stop: done }; }
  if (body && /^(GET|HEAD)$/.test(method)) body = null;
  if (body && !sent.has['content-type']) headers['Content-Type'] = 'application/x-www-form-urlencoded';

  (function go(url) {
    var u = urls.parse(url), host = (u.hostname || '').replace(/^\[|\]$/g, '');
    if (!/^https?:$/.test(u.protocol || '') || !host) return done(new Error('Not a web address'));
    vet(host, function (e, ip) {
      if (over) return;
      if (e) return done(e);
      var o = { host: ip, port: u.port || undefined, path: u.path || '/', method: method, auth: u.auth || undefined, agent: false, headers: { Host: u.host } };
      Object.keys(headers).forEach(function (k) { o.headers[k] = headers[k]; });
      if (body || /^(POST|PUT|PATCH)$/.test(method)) o.headers['Content-Length'] = body ? body.length : 0;
      if (u.protocol === 'https:') {
        if (!net.isIP(host)) o.servername = host; // whose certificate it must be, as the address says nothing of it
        if (ca()) o.ca = ca();
      }
      var mine;
      try { mine = req = (u.protocol === 'https:' ? https : http).request(o); } catch (x) { return done(x); }
      mine.on('error', function (x) { if (mine === req) done(x); });
      mine.on('response', function (res) {
        var to = res.headers.location, code = res.statusCode;
        if (q.follow !== false && to && /^(301|302|303|307|308)$/.test(String(code))) {
          if (++hops > HOPS) return done(new Error('Too many redirects'));
          var next = urls.resolve(url, to);
          if (code < 307 && method !== 'HEAD' && (code === 303 || method === 'POST')) { method = 'GET'; body = null; Object.keys(headers).forEach(function (k) { if (/^content-/i.test(k)) delete headers[k]; }); }
          // Meant for the site that was asked, not for where it points.
          if (urls.parse(next).host !== u.host) Object.keys(headers).forEach(function (k) { if (/^(authorization|cookie)$/i.test(k)) delete headers[k]; });
          req = null;
          mine.abort();
          return go(next);
        }
        read(res, url);
      });
      mine.end(body || undefined);
    });
  })(String(q.url || ''));

  function read(res, url) {
    var parts = [], n = 0;
    var finish = function () {
      var out = {};
      Object.keys(res.headers).forEach(function (k) { out[k] = [].concat(res.headers[k]).join(', '); });
      done(null, { ok: res.statusCode >= 200 && res.statusCode < 300, status: res.statusCode, statusText: res.statusMessage || '', url: url, headers: out, bodyBase64: Buffer.concat(parts).toString('base64') });
    };
    var from = res;
    if (/gzip/i.test(res.headers['content-encoding'] || '') && method !== 'HEAD' && res.statusCode !== 204 && res.statusCode !== 304) {
      from = res.pipe(zlib.createGunzip());
      from.on('error', function (e) { if (n) finish(); else done(e); });
    }
    // As much as a page is, and no more: counted unpacked, so a small file can't fill the TV's memory.
    from.on('data', function (d) { if (over) return; var room = BODY_MAX - n; parts.push(d.length > room ? d.slice(0, room) : d); n += Math.min(d.length, room); if (n >= BODY_MAX) finish(); });
    from.on('end', finish);
    res.on('aborted', function () { done(new Error('Cut off')); });
  }
  return { stop: function () { done(new Error('Stopped')); } };
}

/** The app's own requests: its page is a file on the TV (or this PC's test server), and a website open in the TV's browser is not. */
function fromApp(origin) { return !!origin && (!/^https?:/i.test(origin) || /^https?:\/\/(localhost|127\.0\.0\.1)(:\d+)?$/i.test(origin)); }

function serve(req, res) {
  var origin = req.headers.origin;
  if (req.method !== 'POST' || !fromApp(origin)) { res.writeHead(403); return res.end(); }
  var parts = [], n = 0, asked = null, gone = false;
  var reply = function (body) {
    if (gone) return;
    res.writeHead(200, { 'Content-Type': 'application/json', 'Access-Control-Allow-Origin': origin, 'Cache-Control': 'no-store' });
    res.end(JSON.stringify(body));
  };
  res.on('close', function () { gone = true; if (asked) asked.stop(); });
  req.on('data', function (d) { n += d.length; if (n > ASK_MAX) return req.destroy(); parts.push(d); });
  req.on('end', function () {
    var q;
    try { q = JSON.parse(Buffer.concat(parts).toString('utf8')) || {}; } catch (e) { q = {}; }
    asked = ask(q, function (e, r) { reply(r || { ok: false, status: 0, statusText: e.message, url: String(q.url || ''), headers: {}, bodyBase64: '' }); });
  });
}

module.exports = { serve: serve, ask: ask, isHome: isHome, fromApp: fromApp };
