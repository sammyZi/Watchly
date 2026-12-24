// A link whose server wants headers with every request (an addon's proxyHeaders): a TV's player can't send them, so it
// asks here and this asks there. /link?url=&h=<headers, JSON>. An HLS list's own links are made to come this way too.
'use strict';
var resolve = require('url').resolve;
var open = require('./audio/mkv').open;

// Of ours, or of this one connection: never the addon's to say.
var OURS = /^(host|range|connection|content-length|transfer-encoding|accept-encoding)$/i;
function wanted(text) {
  var h = {}, given = {};
  try { given = JSON.parse(text || '{}') || {}; } catch (e) { /* none, then */ }
  Object.keys(given).forEach(function (k) { if (!OURS.test(k) && /^[\w-]+$/.test(k) && !/[\r\n]/.test(given[k])) h[k] = String(given[k]); });
  return h;
}
/** An HLS list with every link in it, on a line of its own or as URI="…", going through [way]. */
function relink(list, base, way) {
  var to = function (u) { return /^data:/i.test(u) ? u : way(resolve(base, u)); };
  return list.split(/\r?\n/).map(function (l) {
    if (/^\s*$/.test(l)) return l;
    return l[0] === '#' ? l.replace(/URI="([^"]+)"/g, function (_, u) { return 'URI="' + to(u) + '"'; }) : to(l.trim());
  }).join('\n');
}

function serve(req, res, query) {
  var fail = function (code) { if (!res.headersSent) res.writeHead(code, { 'Access-Control-Allow-Origin': '*' }); res.end(); };
  if (!/^https?:\/\//i.test(query.url || '')) return fail(400);
  var ctx = { requests: new Set(), headers: wanted(query.h) }, closed = false, asked = null;
  res.on('close', function () { closed = true; if (asked) asked.abort(); });
  open(query.url, req.headers.range, ctx, function (e, from, url, sent) {
    if (e) return fail(502);
    if (closed) return sent.abort();
    asked = sent;
    sent.setTimeout(0); // a paused film reads nothing for as long as it is paused
    var type = String(from.headers['content-type'] || '');
    if (from.statusCode < 300 && (/mpegurl/i.test(type) || /\.m3u8?$/i.test(url.split(/[?#]/)[0]))) {
      var parts = [], n = 0;
      from.on('data', function (d) { n += d.length; if (n > 8 * 1024 * 1024) { sent.abort(); return fail(502); } parts.push(d); });
      return from.on('end', function () {
        res.writeHead(200, { 'Content-Type': 'application/vnd.apple.mpegurl', 'Access-Control-Allow-Origin': '*' });
        res.end(relink(String(Buffer.concat(parts)), url, function (u) {
          return '/link?h=' + encodeURIComponent(query.h || '') + '&url=' + encodeURIComponent(u);
        }));
      });
    }
    var out = { 'Access-Control-Allow-Origin': '*' };
    ['content-type', 'content-length', 'content-range', 'accept-ranges'].forEach(function (k) { if (from.headers[k]) out[k] = from.headers[k]; });
    res.writeHead(from.statusCode, out);
    if (req.method === 'HEAD') { sent.abort(); return res.end(); }
    from.on('aborted', function () { res.destroy ? res.destroy() : res.end(); });
    from.pipe(res);
  });
}

module.exports = { serve: serve, relink: relink, wanted: wanted };
