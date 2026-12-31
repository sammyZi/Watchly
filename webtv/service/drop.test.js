// node service/drop.test.js — a subtitle ZIP unpacked, and a key sent from a "phone" through the KeyDrop page:
// the page, the app's long poll, its answer back to the phone, and a wrong token turned away.
'use strict';
var assert = require('assert');
var http = require('http');
var zlib = require('zlib');
process.env.WATCHLY_PORT = '6991';
process.env.WATCHLY_NO_UPNP = '1';
var server = require('./server');

// A ZIP of a readme and a deflated .srt, as SubDL's are.
function zip(files) {
  var locals = [], central = [], at = 0;
  files.forEach(function (f) {
    var raw = Buffer.from(f.text), data = f.deflate ? zlib.deflateRawSync(raw) : raw, name = Buffer.from(f.name);
    var lh = Buffer.alloc(30); lh.writeUInt32LE(0x04034b50, 0); lh.writeUInt16LE(f.deflate ? 8 : 0, 8);
    lh.writeUInt32LE(data.length, 18); lh.writeUInt32LE(raw.length, 22); lh.writeUInt16LE(name.length, 26);
    var ch = Buffer.alloc(46); ch.writeUInt32LE(0x02014b50, 0); ch.writeUInt16LE(f.deflate ? 8 : 0, 10);
    ch.writeUInt32LE(data.length, 20); ch.writeUInt32LE(raw.length, 24); ch.writeUInt16LE(name.length, 28); ch.writeUInt32LE(at, 42);
    locals.push(lh, name, data); central.push(ch, name);
    at += 30 + name.length + data.length;
  });
  var cd = Buffer.concat(central), end = Buffer.alloc(22);
  end.writeUInt32LE(0x06054b50, 0); end.writeUInt16LE(files.length, 8); end.writeUInt16LE(files.length, 10);
  end.writeUInt32LE(cd.length, 12); end.writeUInt32LE(at, 16);
  return Buffer.concat(locals.concat([cd, end]));
}
var srt = '1\n00:00:01,000 --> 00:00:02,000\nHello\n';
var z = zip([{ name: 'readme.txt', text: 'nothing' }, { name: 'Film.2020.srt', text: srt, deflate: true }]);
assert.strictEqual(server.unzipFirst(z).toString(), srt);
assert.strictEqual(server.unzipFirst(zip([{ name: 'a.txt', text: 'x' }])), null);

function get(url, body, cb) {
  var u = require('url').parse(url);
  var req = http.request({ host: u.hostname, port: u.port, path: u.path, method: body ? 'POST' : 'GET', headers: body ? { 'Content-Type': 'application/x-www-form-urlencoded' } : {} }, function (r) {
    var s = '';
    r.on('data', function (d) { s += d; });
    r.on('end', function () { cb(r.statusCode, s); });
  });
  req.end(body || undefined);
}
var api = 'http://127.0.0.1:6991';
server.start(function (err) {
  if (err) throw err;
  get(api + '/drop/open?what=TorBox%20key', null, function (code, s) {
    var open = JSON.parse(s);
    if (open.error) { console.log('skipped KeyDrop: ' + open.error); return done(); }
    var url = open.url;
    get(url, null, function (c1, page) {
      assert.strictEqual(c1, 200);
      assert.ok(/Paste your TorBox key/.test(page));
      get(url.replace(/[0-9a-f]{24}$/, '000000000000000000000000'), null, function (c2) {
        assert.strictEqual(c2, 404);
        // The app waits; the phone sends; the app answers; the phone hears it.
        get(api + '/drop/next', null, function (c3, next) {
          var got = JSON.parse(next);
          assert.strictEqual(got.key, 'abc def');
          get(api + '/drop/answer?id=' + got.id + '&said=' + encodeURIComponent('Connected as sam'), null, function () {});
        });
        setTimeout(function () {
          get(url, 'key=abc+def%20', function (c4, reply) {
            assert.strictEqual(c4, 200);
            assert.ok(/Connected as sam/.test(reply));
            signIn(done);
          });
        }, 100);
      });
    });
  });
});
// A media server's sign-in: three fields, handed to the app as JSON; refused, they are there to try again but the password.
function signIn(then) {
  get(api + '/drop/open?what=media%20server%20sign-in&login=1', null, function (code, s) {
    var url = JSON.parse(s).url;
    get(url, null, function (c1, page) {
      assert.ok(/name=address/.test(page) && /type=password/.test(page) && !/name=key/.test(page));
      get(api + '/drop/next', null, function (c2, next) {
        var got = JSON.parse(next);
        assert.deepStrictEqual(JSON.parse(got.key), { address: 'nas:8096', user: '"sam', password: ' p&w+' });
        get(api + '/drop/answer?id=' + got.id + '&said=Wrong', null, function () {});
      });
      setTimeout(function () {
        get(url, 'address=nas%3A8096+&user=%22sam&password=+p%26w%2B', function (c3, reply) {
          assert.ok(/Wrong/.test(reply) && /value="nas:8096"/.test(reply) && /value="&quot;sam"/.test(reply) && !/p&amp;w/.test(reply));
          // One by email, Nuvio's: no server address asked.
          get(api + '/drop/open?what=Nuvio%20sign-in&login=email', null, function (c4, s2) {
            get(JSON.parse(s2).url, null, function (c5, form) {
              assert.ok(!/name=address/.test(form) && /type=email placeholder=Email/.test(form) && /type=password/.test(form));
              backup(then);
            });
          });
        });
      }, 100);
    });
  });
}
// The whole library: the TV's to save on the phone, behind the page's own address alone, and a file to choose; no other page has either.
function backup(then) {
  get(api + '/drop/open?what=backup&all=1', null, function (code, s) {
    var url = JSON.parse(s).url, file = JSON.stringify({ app: 'watchly', data: { searches: '["é"]' } });
    get(url, null, function (c1, before) {
      assert.ok(/type=file/.test(before) && !/Save a backup/.test(before));
      get(api + '/drop/backup', file, function () {
        get(url, null, function (c2, page) {
          assert.ok(page.indexOf('href="' + require('url').parse(url).path + '/backup"') > 0);
          get(url + '/backup', null, function (c3, got) {
            assert.deepStrictEqual([c3, got], [200, file]);
            get(url.replace(/[0-9a-f]{24}$/, '000000000000000000000000') + '/backup', null, function (c4) {
              assert.strictEqual(c4, 404);
              get(api + '/drop/open?what=TorBox%20key', null, function (c5, s2) {
                get(JSON.parse(s2).url, null, function (c6, other) {
                  assert.ok(!/type=file|Save a backup/.test(other));
                  get(api + '/drop/close', null, function () { then(); });
                });
              });
            });
          });
        });
      });
    });
  });
}
function done() { console.log('drop ok'); process.exit(0); }
