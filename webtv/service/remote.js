// A phone as this TV's remote: the sockets of it, as Android TV's Remote.kt, RemoteLink.kt and RemoteAsk.kt have them,
// line for line the same, so Watchly on the phone needn't know which TV it is on. What a key press or a typed word does
// is the app's (app/remote.js), which asks for them over the loopback.
// ES5 and Node 4, as the rest of the service.
'use strict';
var crypto = require('crypto');
var net = require('net');
var mdns = require('./mdns');

var FIRST_PORT = 6891; // tried first, so a phone finds the TV where it left it
var MOST = 64 * 1024; // a line
var QUIET_MS = 12000; // the phone says something every 4 seconds
var CALLERS = 8;
var TRIES = 3, WRONG_MOST = 12, PATIENCE_MS = 120000;
var APP_GONE_MS = 60000; // the app asks for what is new at least every 25 s

function sha(kind, s) { return crypto.createHash(kind).update(s).digest(); }
function mac(key, s) { return crypto.createHmac('sha256', key).update(s).digest(); }
function hex(s) { return Buffer.from(s, 'hex'); }
function same(a, b) { // in a time that tells nothing of where they differ
  if (a.length !== b.length) return false;
  for (var i = 0, d = 0; i < a.length; i++) d |= a.charCodeAt(i) ^ b.charCodeAt(i);
  return d === 0;
}
/** Which pairing a phone means, told in the clear: nothing of the key can be had from it. */
function keyId(key) { return sha('sha256', 'id:' + key).toString('hex').slice(0, 16); }

/* ------------------------------------------------------------ RemoteLink */

function seal(key, text) {
  var iv = crypto.randomBytes(12), c = crypto.createCipheriv('aes-256-gcm', key, iv);
  return Buffer.concat([iv, c.update(text, 'utf8'), c.final(), c.getAuthTag()]).toString('hex');
}
/** Null for anything not sealed with [key]. */
function unseal(key, sealed) {
  try {
    var b = hex(sealed);
    if (b.length < 28) return null;
    var d = crypto.createDecipheriv('aes-256-gcm', key, b.slice(0, 12));
    d.setAuthTag(b.slice(b.length - 16));
    return Buffer.concat([d.update(b.slice(12, b.length - 16)), d.final()]).toString('utf8');
  } catch (e) { return null; }
}

/* ------------------------------------------------------------- RemoteAsk */

/** RFC 3526's 2048-bit prime. */
var P = hex('FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74020BBEA63B139B22514A08798E3404DD' +
  'EF9519B3CD3A431B302B0A6DF25F14374FE1356D6D51C245E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7ED' +
  'EE386BFB5A899FA5AE9F24117C4B1FE649286651ECE45B3DC2007CB8A163BF0598DA48361C55D39A69163FA8FD24CF5F' +
  '83655D23DCA3AD961C62F356208552BB9ED529077096966D670C354E4ABC9804F1746C08CA18217C32905E462E36CE3B' +
  'E39E772C180E86039B2783A2EC07A28FB5C55DF06F4C52C9DE2BCBF6955817183995497CEA956AE515D2261898FA0510' +
  '15728E5A8AACAA68FFFFFFFFFFFFFFFF');

/** A number as Java writes it in hex: no noughts before it. */
function plain(b) { return b.toString('hex').replace(/^0+(?=.)/, ''); }
function whole(b) { return Buffer.concat([Buffer.alloc(Math.max(0, P.length - b.length), 0), b]); }
/** [base] to the power [exponent], modulo P: what Diffie-Hellman makes of the other side's number. */
function pow(base, exponent) {
  var dh = crypto.createDiffieHellman(P, 2);
  dh.setPrivateKey(exponent);
  return dh.computeSecret(whole(base));
}
/** The other side's number: not one of the few that give the same key whatever the digits are. Null when it won't do. */
function number(text) {
  if (!/^[0-9a-f]{1,512}$/i.test(text)) return null;
  var n = whole(hex(text.length % 2 ? '0' + text : text)), top = Buffer.from(P);
  top[top.length - 1] -= 1;
  return plain(n) === '0' || plain(n) === '1' || Buffer.compare(n, top) >= 0 ? null : n;
}
/** [b] times itself: of 512 bits it stays below P, and Diffie-Hellman takes no number that isn't a square to begin with. */
function squared(b) {
  var out = Buffer.alloc(b.length * 2, 0);
  for (var i = b.length - 1; i >= 0; i--) {
    for (var j = b.length - 1, carry = 0; j >= 0; j--) {
      carry += out[i + j + 1] + b[i] * b[j];
      out[i + j + 1] = carry & 255;
      carry >>= 8;
    }
    out[i] = carry;
  }
  return out;
}
function base(code, id) { return squared(sha('sha512', 'watchly:' + id + ':' + code)); }
function shared(secret, phone, tv) { return sha('sha256', plain(phone) + ':' + plain(tv) + ':' + plain(secret)); }
function proof(s, whose) { return mac(s, whose).toString('hex'); }

/* ---------------------------------------------------------------- the TV */

var on = null; // { id, name, phones, server, port, ip, links, state, … } while Watchly is on screen
var wrong = 0; // ponytail: past WRONG_MOST no phone can ask until the service is started again; the QR still pairs

/** Tells the app; kept until it asks. */
function tell(what) {
  if (!on) return;
  on.news.push(what);
  hand();
}
function hand() {
  if (!on || !on.waiting || !on.news.length) return;
  var res = on.waiting;
  on.waiting = null;
  clearTimeout(on.waitT);
  json(res, { news: on.news.splice(0) });
}
function json(res, body) {
  res.writeHead(200, { 'Content-Type': 'application/json', 'Access-Control-Allow-Origin': '*', 'Cache-Control': 'no-store' });
  res.end(JSON.stringify(body));
}

/** [socket] a line at a time: each goes to whichever onLine is set. A line too long, or silence, ends it. */
function lines(socket, quiet) {
  var rest = '', it = { onLine: null, say: function (s) { if (!socket.destroyed) socket.write(s + '\n'); } };
  socket.setEncoding('binary'); // hex and plain words: nothing here is past ASCII
  socket.setTimeout(quiet, function () { socket.destroy(); });
  socket.on('data', function (d) {
    rest += d;
    for (var at; !socket.destroyed && (at = rest.indexOf('\n')) >= 0;) {
      var line = rest.slice(0, at).replace(/\r$/, '');
      rest = rest.slice(at + 1);
      if (line.length > it.most) return socket.destroy();
      it.onLine(line);
    }
    if (rest.length > it.most) socket.destroy();
  });
  return it;
}

function answer(socket) {
  if (!on || on.callers.length >= CALLERS) return socket.destroy();
  var mine = on;
  mine.callers.push(socket);
  socket.setNoDelay(true);
  socket.on('error', function () { /* close follows */ });
  socket.on('close', function () { mine.callers.splice(mine.callers.indexOf(socket), 1); });
  var line = lines(socket, 5000);
  line.most = 512;
  line.onLine = function (first) {
    if (/^GET /.test(first)) return page(socket, line, first);
    var asks = /^WATCHLYPAIR ((?:[0-9a-f]{2})*)$/.exec(first);
    if (asks) return pair(socket, line, clean(hex(asks[1]).toString('utf8')));
    var hello = /^WATCHLY1 (\S+) (\S{32})$/.exec(first);
    if (!hello) return socket.destroy();
    link(socket, line, hello[1], hello[2]);
  };
}
function clean(s) { return String(s || '').replace(/[\x00-\x1f\x7f-\x9f]/g, '').trim().slice(0, 40) || 'Phone'; }

/** A phone that knows a key: what it sends, for as long as it stays. */
function link(socket, line, which, theirs) {
  var mine = on, known = mine.phones.map(function (p) { return p.key; }).concat(mine.offer ? [mine.offer] : []);
  var key = known.filter(function (k) { return same(keyId(k), which); })[0];
  if (!key) return socket.end('no\n');
  var ours = crypto.randomBytes(16).toString('hex'), sent = 0, got = 0, me = null;
  var session = function (from) { return mac(hex(key), theirs + ':' + ours + ':' + from); };
  var sending = session('tv'), reading = session('phone');
  line.most = MOST;
  line.say(ours);
  line.onLine = function (s) {
    var text = unseal(reading, s), at = text === null ? -1 : text.indexOf(':'), m = null;
    // Counted: one repeated, dropped or out of order ends it.
    if (at < 1 || text.slice(0, at) !== String(got++)) return socket.destroy();
    try { m = JSON.parse(text.slice(at + 1)); } catch (e) { /* below */ }
    if (!m || typeof m !== 'object' || on !== mine) return socket.destroy();
    if (!me) { // read, so sealed with the key: only now is it the phone it says it is
      me = { id: ++mine.made, key: key, name: clean(m.name), socket: socket, send: function (t) { line.say(seal(sending, sent++ + ':' + t)); } };
      if (!mine.phones.some(function (p) { return p.key === key; })) {
        if (mine.offer !== key) return socket.destroy(); // the code was taken off the screen in the meantime
        mine.offer = null;
        paired(key, me.name, true);
      }
      socket.setTimeout(QUIET_MS);
      mine.links.push(me);
      if (mine.links.length > 1) me.send(mine.state); // else it is from the last time a phone was here: the app says anew
      return tell({ on: me.id, name: me.name, aside: m.aside === true ? true : undefined });
    }
    if (m.t !== 'ping') tell({ from: me.id, m: m });
  };
  socket.on('close', function () {
    var at = me ? mine.links.indexOf(me) : -1;
    if (at < 0) return;
    mine.links.splice(at, 1);
    if (on === mine) tell({ off: me.id });
  });
}
function paired(key, name, code) {
  on.phones = on.phones.concat([{ key: key, name: name }]);
  tell({ paired: { key: key, name: name }, code: !!code });
}

/** The digits on the screen for [name] to type, until it has, gives up or takes too long. One phone at a time. */
function pair(socket, line, name) {
  var mine = on;
  if (mine.asking || wrong >= WRONG_MOST) return socket.destroy();
  // Even among all ten thousand: two bytes run to 65536, and what is past 60000 would favour the low ones.
  var n;
  do n = crypto.randomBytes(2).readUInt16BE(0); while (n >= 60000);
  var code = ('000' + n % 10000).slice(-4), left = TRIES, waited = null;
  mine.asking = socket;
  tell({ ask: { name: name, code: code } });
  var over = setTimeout(function () { socket.destroy(); }, PATIENCE_MS * 2);
  socket.on('close', function () {
    clearTimeout(over);
    if (mine.asking === socket) mine.asking = null;
    if (on === mine) tell({ asked: true });
  });
  socket.setTimeout(PATIENCE_MS);
  line.most = 600;
  line.say('code');
  line.onLine = function (s) {
    if (on !== mine) return socket.destroy();
    if (!waited) {
      var theirs = number(s);
      if (!theirs) return socket.destroy();
      var secret = crypto.randomBytes(32), ours = pow(base(code, mine.id), secret);
      waited = shared(pow(theirs, secret), theirs, ours);
      return line.say(plain(ours));
    }
    var mix = waited;
    waited = null;
    if (same(s, proof(mix, 'phone'))) {
      wrong = 0;
      paired(proof(mix, 'key').slice(0, 32), name);
      return socket.end(proof(mix, 'tv') + '\n');
    }
    wrong++;
    if (--left) return line.say('no');
    socket.end('over\n');
  };
}

/** What the camera's browser opens: a way into Watchly on the phone. */
function page(socket, line, request) {
  var mine = on, open = !!mine.offer && request.split(' ')[1] === '/r';
  line.most = 8192;
  line.onLine = function (header) {
    if (header) return; // read to their end: closed with some unread, the answer can be lost
    line.onLine = function () {};
    var to = 'watchly://tv-remote?at=' + mine.ip + ':' + mine.port + '&id=' + mine.id + '&name=' + encodeURIComponent(mine.name).replace(/'/g, '%27') + '&key=';
    // The link is percent-encoded throughout, so it can't end the string it is in.
    var body = open ? '<h1>Phone remote</h1><p>Use this phone as the remote for Watchly on your TV.</p><a id=a>Open Watchly on this phone</a>' +
      '<p><small>Watchly needs to be installed on this phone, and up to date.</small></p>' +
      '<script>document.getElementById(\'a\').href=\'' + to + '\'+location.hash.slice(1,33)</script>'
      : '<h1>Nothing here</h1><p>This code isn\'t open on the TV any more. Open Settings, then Phone remote, on the TV and scan it again.</p>';
    var html = Buffer.from('<!doctype html><html><head><meta charset=utf-8><meta name=viewport content="width=device-width,initial-scale=1"><title>Watchly TV</title><style>' +
      'body{margin:0;padding:28px 20px;background:#0b0b0d;color:#f2f2f2;font:16px/1.45 system-ui,sans-serif}h1{font-size:22px;margin:0 0 6px}small{color:#8a8a90}' +
      'a{display:block;margin-top:18px;padding:14px;border-radius:10px;background:#e50914;color:#fff;font-weight:600;text-align:center;text-decoration:none}</style></head><body>' + body + '</body></html>');
    socket.write('HTTP/1.1 ' + (open ? '200 OK' : '404 Not Found') + '\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: ' + html.length + '\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n');
    socket.end(html);
  };
}

/* --------------------------------------------------------------- the app */

/** Listens on the home network at [ip], for { id, name, phones }. Again with other phones: one no longer among them is cut off. */
function open(ip, want, cb) {
  if (on && on.ip === ip && on.id === want.id) {
    // One paired a moment ago the app may not have heard of yet.
    on.phones = want.phones.concat(on.news.map(function (n) { return n.paired; }).filter(Boolean));
    on.name = want.name;
    on.links.slice().forEach(function (l) { if (!on.phones.some(function (p) { return p.key === l.key; })) l.socket.destroy(); });
    return cb(null, on.port);
  }
  close();
  var mine = { id: want.id, name: want.name, phones: want.phones, ip: ip, links: [], callers: [], news: [], state: '{}', offer: null, asking: null, made: 0, askedAt: Date.now() };
  var server = net.createServer(answer), any = false;
  server.on('error', function (e) {
    if (any) return cb(e);
    any = true;
    server.listen(0, ip);
  });
  server.on('listening', function () {
    close(); // asked twice at once: the later one stays
    on = mine;
    mine.server = server;
    mine.port = server.address().port;
    mine.unlist = mdns.announce({ type: '_watchly-tv._tcp', name: 'Watchly-' + mine.id, port: mine.port, ip: ip, text: { name: mine.name.slice(0, 60) } });
    // Said again every 2 seconds, so the phone can tell a quiet TV from one that has gone.
    mine.beat = setInterval(function () {
      if (Date.now() - mine.askedAt > APP_GONE_MS) return close();
      mine.links.forEach(function (l) { l.send(mine.state); });
    }, 2000);
    cb(null, mine.port);
  });
  server.listen(FIRST_PORT, ip);
}
function close() {
  var was = on;
  on = null;
  if (!was) return;
  clearInterval(was.beat);
  clearTimeout(was.waitT);
  if (was.unlist) was.unlist();
  if (was.waiting) json(was.waiting, { closed: true });
  was.callers.slice().forEach(function (s) { s.destroy(); });
  try { was.server.close(); } catch (e) { /* shut already */ }
}

/** /remote/…, from the app: the body, where there is one, is JSON. [ip]: this TV on the home network, or null. */
function serve(req, res, what, ip) {
  if (req.method !== 'POST') return json(res, { error: 'post' });
  var parts = [], size = 0;
  req.on('data', function (d) { size += d.length; if (size <= 262144) parts.push(d); });
  req.on('end', function () {
    var body = {};
    try { body = JSON.parse(Buffer.concat(parts).toString('utf8') || '{}') || {}; } catch (e) { /* nothing said */ }
    if (what === 'open') {
      if (!ip) { close(); return json(res, { error: 'no network' }); }
      if (!/^[0-9a-f]{16}$/.test(body.id)) return json(res, { error: 'no id' });
      var phones = (body.phones || []).filter(function (p) { return p && /^[0-9a-f]{32}$/.test(p.key); });
      return open(ip, { id: body.id, name: clean(body.name === undefined ? 'TV' : body.name), phones: phones }, function (e, port) { json(res, e ? { error: e.message } : { port: port }); });
    }
    if (what === 'close') { close(); return json(res, { ok: true }); }
    if (!on) return json(res, { closed: true });
    on.askedAt = Date.now();
    if (what === 'next') {
      if (on.waiting) json(on.waiting, {});
      clearTimeout(on.waitT);
      on.waiting = res;
      var mine = on;
      mine.waitT = setTimeout(function () { if (mine.waiting === res) { mine.waiting = null; json(res, {}); } }, 25000);
      return hand();
    }
    if (what === 'state') {
      on.state = JSON.stringify(body);
      on.links.forEach(function (l) { l.send(on.state); });
      return json(res, { ok: true });
    }
    if (what === 'offer') {
      on.offer = crypto.randomBytes(16).toString('hex');
      // After the #, which a browser keeps to itself: the key is read off the screen, and never sent.
      // The id is for Watchly's own scanner, which has no page to tell it.
      return json(res, { url: 'http://' + on.ip + ':' + on.port + '/r#' + on.offer + on.id });
    }
    if (what === 'withdraw') { on.offer = null; return json(res, { ok: true }); }
    json(res, { error: 'not found' });
  });
}

module.exports = { serve: serve, close: close, keyId: keyId, seal: seal, unseal: unseal, number: number };
