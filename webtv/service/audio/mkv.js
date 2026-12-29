// What the sound converter needs of a Matroska file: its elements, its tracks, its index, and byte ranges of it over
// HTTP. Cut down from NuvioTVSmart's services/webos/src/bitmapSubtitles.js (GPL 3.0), see README.md.
'use strict';
var urls = require('url');
var http = require('http');
var https = require('https');
var fs = require('fs');
var path = require('path');

var MAX_REDIRECTS = 4;
// A torrent's bytes come when a peer sends them: our own server is waited on much longer than a web host.
var WAIT_WEB_MS = 15000, WAIT_OWN_MS = 180000;
function isOwn(url) { return /^http:\/\/(127\.0\.0\.1|localhost)[:/]/.test(url); }

// Samsung's Tizen 5.5 runs Node 4, whose own list of certificate authorities is from 2016: hosts signed since
// (Let's Encrypt) failed there. build.mjs puts Mozilla's list beside the Samsung service.
var authorities;
function ca() {
  if (Number(process.versions.node.split('.')[0]) > 5) return null;
  if (authorities === undefined) {
    try { authorities = fs.readFileSync(path.join(__dirname, 'ca.pem'), 'utf8').match(/-----BEGIN CERTIFICATE-----[\s\S]+?-----END CERTIFICATE-----/g); }
    catch (e) { authorities = null; }
  }
  return authorities;
}

function fault(code) { var e = new Error(code); e.code = code; return e; }

function createRangeRequestContext() {
  var keep = { keepAlive: true, maxSockets: 4, maxFreeSockets: 2, keepAliveMsecs: 1000 };
  return { cancelled: false, requests: new Set(), agents: { 'http:': new http.Agent(keep), 'https:': new https.Agent(keep) } };
}
function cancelRequestContext(ctx) {
  ctx.cancelled = true;
  ctx.requests.forEach(function (r) { r.abort(); });
  ctx.requests.clear();
  if (ctx.agents) Object.keys(ctx.agents).forEach(function (k) { ctx.agents[k].destroy(); });
  ctx.agents = null;
}

/** GET [url] from [range] ("bytes=…"), redirects followed: cb(err, response, the url that answered, request). */
function open(url, range, ctx, cb, hops) {
  var u = urls.parse(url);
  if (!/^https?:$/.test(u.protocol || '')) return cb(fault('source-url'));
  var options = {
    protocol: u.protocol, hostname: u.hostname, port: u.port || undefined, path: u.path, auth: u.auth || undefined,
    headers: { 'Accept-Encoding': 'identity', 'User-Agent': 'Watchly' }
  };
  if (ctx && ctx.headers) Object.keys(ctx.headers).forEach(function (k) { options.headers[k] = ctx.headers[k]; });
  if (range) options.headers.Range = range;
  if (ctx && ctx.agents) options.agent = ctx.agents[u.protocol];
  if (u.protocol === 'https:' && ca()) options.ca = ca();
  var done = function (e, res) {
    if (!cb) return;
    var f = cb;
    cb = null;
    f(e, res, url, req);
  };
  var req = (u.protocol === 'https:' ? https : http).request(options, function (res) {
    if (res.statusCode >= 300 && res.statusCode < 400 && res.headers.location) {
      res.resume();
      if (ctx) ctx.requests.delete(req);
      var next = cb;
      cb = null;
      if (!next) return;
      if ((hops || 0) >= MAX_REDIRECTS) return next(fault('redirects'));
      return open(urls.resolve(url, res.headers.location), range, ctx, next, (hops || 0) + 1);
    }
    done(null, res);
  });
  if (ctx) {
    ctx.requests.add(req);
    req.on('close', function () { ctx.requests.delete(req); });
  }
  req.setTimeout(isOwn(url) ? WAIT_OWN_MS : WAIT_WEB_MS, function () { req.abort(); done(fault('range-timeout')); });
  req.on('error', function (e) { done(e); });
  req.end();
  return req;
}

/** Bytes start–end of [url]: { buffer, totalSize, finalUrl }. */
function requestRange(url, start, end, maxBytes, redirects, ctx) {
  return new Promise(function (resolve, reject) {
    if (ctx && ctx.cancelled) return reject(fault('REQUEST_SUPERSEDED'));
    open(url, 'bytes=' + start + '-' + end, ctx, function (e, res, finalUrl, req) {
      if (e) return reject(ctx && ctx.cancelled ? fault('REQUEST_SUPERSEDED') : e);
      if (res.statusCode !== 206 && !(res.statusCode === 200 && start === 0)) {
        res.resume();
        return reject(fault('range-http-' + res.statusCode));
      }
      var parts = [], n = 0;
      var broken = function () { if (ctx) ctx.requests.delete(req); reject(fault(ctx && ctx.cancelled ? 'REQUEST_SUPERSEDED' : 'range-aborted')); };
      res.on('data', function (d) {
        n += d.length;
        // A host that ignores the range sends the whole film: what was asked for is enough.
        parts.push(d);
        if (n > maxBytes) {
          if (res.statusCode === 200) resolve({ buffer: Buffer.concat(parts).slice(0, maxBytes), totalSize: Number(res.headers['content-length']) || null, finalUrl: finalUrl });
          else reject(fault('range-size'));
          return req.abort();
        }
      });
      res.on('aborted', broken);
      res.on('error', broken);
      res.on('end', function () {
        if (ctx) ctx.requests.delete(req);
        var m = /\/(\d+)\s*$/.exec(res.headers['content-range'] || '');
        resolve({ buffer: Buffer.concat(parts), totalSize: m ? Number(m[1]) : res.statusCode === 200 ? Number(res.headers['content-length']) || null : null, finalUrl: finalUrl });
      });
    });
  });
}

/* ---------- Elements ---------- */
function width(first) {
  for (var w = 1; first && w <= 8; w++) if (first & (1 << (8 - w))) return w;
  return 0;
}
/** The element at [at]; allowCut: also one that goes on past [limit]. */
function readElement(b, at, limit, allowCut) {
  var iw = width(b[at]), i;
  if (!iw || iw > 4 || at + iw > b.length) return null;
  var id = 0;
  for (i = 0; i < iw; i++) id = id * 256 + b[at + i];
  var p = at + iw, sw = width(b[p]);
  if (!sw || p + sw > b.length) return null;
  var size = b[p] & ((1 << (8 - sw)) - 1);
  for (i = 1; i < sw; i++) size = size * 256 + b[p + i];
  var open = size === Math.pow(2, sw * 7) - 1; // "size unknown"
  var from = p + sw, to = open ? limit : from + size;
  if (from > limit || (!allowCut && to > limit)) return null;
  return { id: id, start: at, dataStart: from, dataEnd: Math.min(to, limit), declaredDataEnd: to, totalSize: open ? null : to - at, truncated: to > limit, unknownSize: open };
}
function children(b, parent) {
  var out = [], at = parent.dataStart;
  while (at < parent.dataEnd) {
    var e = readElement(b, at, parent.dataEnd, false);
    if (!e || e.declaredDataEnd <= at) break;
    out.push(e);
    at = e.declaredDataEnd;
  }
  return out;
}
function child(b, parent, id) { return parent ? children(b, parent).filter(function (e) { return e.id === id; })[0] || null : null; }
function uint(b, e) {
  if (!e || e.dataEnd <= e.dataStart || e.dataEnd - e.dataStart > 8) return null;
  for (var n = 0, i = e.dataStart; i < e.dataEnd; i++) n = n * 256 + b[i];
  return n;
}
function text(b, e) { return e ? b.slice(e.dataStart, e.dataEnd).toString('utf8').replace(/\0+$/, '').trim() : ''; }

function parseTracks(b, tracks) {
  return children(b, tracks).filter(function (e) { return e.id === 0xae; }).map(function (e) {
    var sound = child(b, e, 0xe1), def = uint(b, child(b, e, 0x88)), hz = child(b, sound, 0xb5), wide = hz && hz.dataEnd - hz.dataStart;
    return {
      number: uint(b, child(b, e, 0xd7)),
      type: uint(b, child(b, e, 0x83)),
      codecId: text(b, child(b, e, 0x86)),
      language: text(b, child(b, e, 0x22b59d)) || text(b, child(b, e, 0x22b59c)) || 'eng', // unsaid is English
      name: text(b, child(b, e, 0x536e)),
      channels: uint(b, child(b, sound, 0x9f)) || 1,
      rate: wide === 4 ? b.readFloatBE(hz.dataStart) : wide === 8 ? b.readDoubleBE(hz.dataStart) : 0, // Hz; 0: unsaid
      def: def !== 0, // unsaid is yes
      // The converter reads plain blocks only; it says no to a track packed in any way.
      compression: { type: child(b, e, 0x6d80) ? 'packed' : 'none' }
    };
  });
}

/** The Segment and what of its head is whole in [b]: { segment, parts }. */
function headOf(b) {
  var at = 0, segment = null;
  while (at < b.length && !segment) {
    var top = readElement(b, at, b.length, true);
    if (!top) break;
    if (top.id === 0x18538067) segment = top;
    else if (top.truncated) break;
    at = top.declaredDataEnd;
  }
  if (!segment) throw fault('not-matroska');
  var parts = [];
  for (at = segment.dataStart; at < b.length;) {
    var e = readElement(b, at, b.length, true);
    if (!e || e.truncated || e.id === 0x1f43b675) break; // the film itself starts
    parts.push(e);
    at = e.declaredDataEnd;
  }
  return { segment: segment, parts: parts };
}

/** Its tracks and where its index is; throws when either isn't in [b]. */
function parseHeader(b, totalSize) {
  var head = headOf(b), spots = {}, scale = 1000000, tracks = [];
  head.parts.forEach(function (e) {
    if (e.id === 0x114d9b74) children(b, e).forEach(function (s) {
      var id = child(b, s, 0x53ab), pos = uint(b, child(b, s, 0x53ac));
      if (s.id === 0x4dbb && id && pos != null) spots[uint(b, id)] = pos;
    });
    if (e.id === 0x1549a966) scale = uint(b, child(b, e, 0x2ad7b1)) || scale;
    if (e.id === 0x1654ae6b) tracks = parseTracks(b, e);
  });
  if (!tracks.length) throw fault('no-tracks');
  if (spots[0x1c53bb6b] == null) throw fault('no-index');
  return { totalSize: totalSize, segmentDataStart: head.segment.dataStart, cuesOffset: head.segment.dataStart + spots[0x1c53bb6b], timecodeScaleNs: scale, tracks: tracks };
}

/** Its chapters, [{ at (seconds), name }], when they are whole in [b], its first bytes (Chapters.kt); else none. */
function chaptersOf(b) {
  try {
    var list = headOf(b).parts.filter(function (e) { return e.id === 0x1043a770; }).pop(), out = [];
    // The first edition that has any: a disc's other cuts are further editions.
    (list ? children(b, list) : []).forEach(function (edition) {
      if (edition.id !== 0x45b9 || out.length) return;
      children(b, edition).forEach(function (atom) {
        if (atom.id !== 0xb6 || uint(b, child(b, atom, 0x98)) === 1) return; // hidden
        out.push({ at: (uint(b, child(b, atom, 0x91)) || 0) / 1e9, name: text(b, child(b, child(b, atom, 0x80), 0x85)) || 'Chapter ' + (out.length + 1) });
      });
    });
    // One chapter is the whole film: nothing to go to.
    return out.length > 1 ? out.sort(function (x, y) { return x.at - y.at; }) : [];
  } catch (e) { return []; }
}

/** The index: every place a jump can land, in time order. */
function parseCues(b, scale) {
  var cues = readElement(b, 0, b.length, false), out = [];
  if (!cues || cues.id !== 0x1c53bb6b) throw fault('no-index');
  children(b, cues).forEach(function (point) {
    var at = point.id === 0xbb ? uint(b, child(b, point, 0xb3)) : null;
    if (at == null) return;
    children(b, point).forEach(function (p) {
      var track = p.id === 0xb7 ? uint(b, child(b, p, 0xf7)) : null, pos = track == null ? null : uint(b, child(b, p, 0xf1));
      if (pos != null) out.push({ timeMs: at * scale / 1000000, track: track, clusterPosition: pos });
    });
  });
  if (!out.length) throw fault('no-index');
  return out.sort(function (a, c) { return a.timeMs - c.timeMs || a.clusterPosition - c.clusterPosition; });
}

module.exports = {
  createRangeRequestContext: createRangeRequestContext, cancelRequestContext: cancelRequestContext, requestRange: requestRange, open: open, isOwn: isOwn, ca: ca,
  readElement: readElement, parseHeader: parseHeader, parseCues: parseCues, parseTracks: parseTracks, headOf: headOf, chaptersOf: chaptersOf
};
