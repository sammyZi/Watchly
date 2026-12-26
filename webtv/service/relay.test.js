// node service/relay.test.js — what a plugin may ask of the web: never the home network, by any name or redirect; and only
// for the app.
'use strict';
var assert = require('assert'), http = require('http'), zlib = require('zlib');
process.env.WATCHLY_PORT = '6994';
process.env.WATCHLY_NO_UPNP = '1';
var relay = require('./relay'), service = require('./server');

['127.0.0.1', '10.1.2.3', '192.168.1.2', '172.31.0.1', '169.254.169.254', '100.64.0.1', '0.0.0.0', '224.0.0.1', '255.255.255.255', '::1', '::', 'fe80::1%eth0', 'fd12::1', 'ff02::1',
  '::ffff:192.168.1.2', '::ffff:c0a8:102', '::7f00:1', '64:ff9b::10.0.0.1', '64:ff9b:1::1', '2002:c0a8:0102::1', '2001:0:1::1', 'nonsense', ''].forEach(function (ip) { assert.ok(relay.isHome(ip), ip); });
['8.8.8.8', '172.32.0.1', '100.128.0.1', '192.0.2.1', '2606:4700::1111', '64:ff9b::8.8.8.8', '2002:0808:0808::1'].forEach(function (ip) { assert.ok(!relay.isHome(ip), ip); });
assert.ok(relay.fromApp('file://') && relay.fromApp('null') && relay.fromApp('http://localhost:5173'));
assert.ok(!relay.fromApp(undefined) && !relay.fromApp('https://a.example') && !relay.fromApp('http://localhost.a.example') && !relay.fromApp('http://192.168.1.9'));

var big = Buffer.alloc(9 * 1024 * 1024, 65), seen = [];
var site = http.createServer(function (q, r) {
  var t = '';
  q.on('data', function (d) { t += d; });
  q.on('end', function () {
    seen.push([q.method, q.url, q.headers, t]);
    if (q.url === '/home') r.writeHead(302, { Location: 'http://127.0.0.2:' + site.address().port + '/secret' });
    else if (q.url === '/name') r.writeHead(302, { Location: 'http://localhost:' + site.address().port + '/secret' });
    else if (q.url === '/round') r.writeHead(302, { Location: '/round' });
    else if (q.url === '/post') r.writeHead(302, { Location: '/page' });
    else if (q.url === '/big') { r.writeHead(200, { 'Content-Encoding': 'gzip' }); return r.end(zlib.gzipSync(big)); }
    else r.writeHead(200, { 'Content-Type': 'text/html', 'Set-Cookie': ['a=1', 'b=2'] });
    r.end('page');
  });
});
function ask(q) { return new Promise(function (ok) { relay.ask(q, function (e, r) { ok(e ? { fail: e.message } : r); }); }); }
function post(origin, body) {
  return new Promise(function (ok) {
    var req = http.request({ host: '127.0.0.1', port: 6994, path: '/plugin/fetch', method: 'POST', headers: origin ? { Origin: origin } : {} }, function (r) {
      var t = ''; r.on('data', function (d) { t += d; }); r.on('end', function () { ok({ code: r.statusCode, allow: r.headers['access-control-allow-origin'], body: t && JSON.parse(t) }); });
    });
    req.end(JSON.stringify(body));
  });
}
site.listen(0, '0.0.0.0', function () {
  var at = 'http://127.0.0.1:' + site.address().port, home = relay.isHome;
  ask({ url: at + '/page' }).then(function (r) {
    assert.ok(/Not an address/.test(r.fail) && !seen.length, 'nothing is sent to this machine');
    // This one address counts as the internet for the rest.
    relay.isHome = function (ip) { return ip !== '127.0.0.1' && home(ip === '127.0.0.1' ? '8.8.8.8' : ip); };
    return Promise.all([ask({ url: at + '/page', headers: { Referer: 'http://x/', Host: 'evil', 'X-A': 'b\r\nc: d', 'Accept-Encoding': 'br' } }), ask({ url: at + '/home' }), ask({ url: at + '/round' }), ask({ url: at + '/big' }),
      ask({ url: at + '/home', follow: false }), ask({ url: at + '/post', method: 'POST', kind: 'text', body: 'q=é' }), ask({ url: 'file:///etc/passwd' }), ask({ url: at, method: 'CONNECT' })]);
  }).then(function (r) {
    assert.deepStrictEqual([r[0].ok, r[0].status, Buffer.from(r[0].bodyBase64, 'base64').toString(), r[0].headers['set-cookie']], [true, 200, 'page', 'a=1, b=2']);
    var got = seen.filter(function (s) { return s[1] === '/page' && s[2].referer; })[0][2];
    assert.ok(got.host === at.slice(7) && !got['x-a'] && got['accept-encoding'] === 'gzip' && /Chrome/.test(got['user-agent']));
    assert.ok(/Not an address/.test(r[1].fail));
    assert.ok(/redirects/.test(r[2].fail));
    assert.strictEqual(Buffer.from(r[3].bodyBase64, 'base64').length, 2 * 1024 * 1024);
    assert.ok(r[4].status === 302 && /secret/.test(r[4].headers.location));
    assert.ok(r[5].ok && seen.some(function (s) { return s[0] === 'POST' && s[3] === 'q=é' && s[2]['content-type']; }) && seen.some(function (s) { return s[0] === 'GET' && s[1] === '/page' && !s[2]['content-type'] && !s[2].referer; }));
    assert.ok(r[6].fail && r[7].fail);
    relay.isHome = function (ip) { return ip !== '127.0.0.1' || seen.length > 1e6; };
    return ask({ url: at + '/name' });
  }).then(function (r) {
    // "localhost" is ::1 too on most machines, refused for that; where it is 127.0.0.1 alone the stand-in lets it by.
    assert.ok(r.fail ? /Not an address|No such/.test(r.fail) : r.ok);
    assert.ok(!seen.some(function (s) { return s[1] === '/secret' && s[2].host.indexOf('127.0.0.2') === 0; }));
    relay.isHome = home;
    service.start(function () {
      Promise.all([post('file://', { url: at + '/page' }), post('https://a.example', { url: at + '/page' }), post(null, {}), post('null', {})]).then(function (p) {
        assert.ok(p[0].code === 200 && p[0].allow === 'file://' && p[0].body.status === 0 && /Not an address/.test(p[0].body.statusText));
        assert.deepStrictEqual([p[1].code, p[2].code, p[3].code], [403, 403, 200]);
        console.log('relay ok');
        process.exit(0);
      }).catch(fail);
    });
  }).catch(fail);
});
function fail(e) { console.error(e); process.exit(1); }
