// node service/link.test.js — a link that wants headers, a film and an HLS list, through the service.
'use strict';
var assert = require('assert'), http = require('http');
process.env.WATCHLY_PORT = '6993';
var service = require('./server');
var body = Buffer.from('0123456789'), secret = { Referer: 'http://films.test/', 'User-Agent': 'Player 1' };
var host = http.createServer(function (q, r) {
  if (q.url === '/go') { r.writeHead(302, { Location: '/film.mp4' }); return r.end(); }
  if (q.headers.referer !== secret.Referer || q.headers['user-agent'] !== 'Player 1') { r.writeHead(403); return r.end(); }
  if (/m3u8/.test(q.url)) { r.writeHead(200, { 'Content-Type': 'application/x-mpegURL' }); return r.end('#EXTM3U\n#EXT-X-KEY:METHOD=AES-128,URI="key.bin"\n#EXTINF:4,\nseg/0.ts?a=1\n'); }
  if (q.url !== '/film.mp4' && q.url !== '/list/seg/0.ts?a=1') { r.writeHead(404); return r.end(); }
  var m = /bytes=(\d+)-(\d*)/.exec(q.headers.range || ''), a = m ? +m[1] : 0, b = m && m[2] ? +m[2] : 9;
  r.writeHead(m ? 206 : 200, Object.assign({ 'Content-Type': 'video/mp4', 'Content-Length': b - a + 1 }, m ? { 'Content-Range': 'bytes ' + a + '-' + b + '/10' } : {}));
  r.end(body.slice(a, b + 1));
});
function get(path, range) {
  return new Promise(function (ok) {
    http.get({ host: '127.0.0.1', port: 6993, path: path, agent: false, headers: range ? { Range: range } : {} }, function (r) {
      var t = ''; r.on('data', function (d) { t += d; }); r.on('end', function () { ok({ code: r.statusCode, text: t, headers: r.headers }); });
    });
  });
}
host.listen(0, '127.0.0.1', function () {
  var at = 'http://127.0.0.1:' + host.address().port, h = '&h=' + encodeURIComponent(JSON.stringify(secret));
  var link = function (p, more) { return '/link?url=' + encodeURIComponent(at + p) + (more == null ? h : more); };
  service.start(function () {
    Promise.all([get(link('/go')), get(link('/film.mp4'), 'bytes=3-5'), get(link('/film.mp4', '')), get(link('/list/a.m3u8')), get('/link?url=file%3A%2F%2Fx')]).then(function (r) {
      assert.deepStrictEqual([r[0].code, r[0].text], [200, '0123456789']);
      assert.deepStrictEqual([r[1].code, r[1].text, r[1].headers['content-range']], [206, '345', 'bytes 3-5/10']);
      assert.strictEqual(r[2].code, 403);
      assert.strictEqual(r[4].code, 400);
      var lines = r[3].text.split('\n');
      assert(/URI="\/link\?/.test(lines[1]), lines[1]);
      return get(lines[3]);
    }).then(function (r) {
      assert.deepStrictEqual([r.code, r.text], [200, '0123456789']);
      console.log('link ok');
      process.exit(0);
    }).catch(function (e) { console.error(e); process.exit(1); });
  });
});
