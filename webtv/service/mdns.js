// Tells phones on the home network where this TV's Watchly is, as Android TV does through its NSD: one service answered
// for over multicast DNS (RFC 6762), beside whatever else on the TV does the same on that port.
// ES5 and Node 4, as the rest of the service.
'use strict';
var dgram = require('dgram');

var GROUP = '224.0.0.251', PORT = 5353;
var A = 1, PTR = 12, TXT = 16, SRV = 33, ANY = 255;

function name(s) {
  return Buffer.concat(s.split('.').map(function (part) { var b = Buffer.from(part); return Buffer.concat([Buffer.from([b.length]), b]); }).concat([Buffer.from([0])]));
}
function u16(n) { return Buffer.from([n >> 8 & 255, n & 255]); }
/** One answer; [own]: nobody else answers for this name, so what was known of it before goes. */
function record(of, type, own, ttl, data) {
  return Buffer.concat([name(of), u16(type), u16(own ? 0x8001 : 1), u16(0), u16(ttl), u16(data.length), data]);
}

/** The names asked for in [m], as [{ name, type, unicast }]; none when it is an answer, or isn't whole. */
function questions(m) {
  var out = [], at = 12;
  if (m.length < 12 || m[2] & 0x80) return out;
  function read(i) {
    var parts = [], end = 0, jumps = 0;
    for (;;) {
      var n = m[i];
      if (n === undefined) return null;
      if (!n) { if (!end) end = i + 1; break; }
      if ((n & 0xc0) === 0xc0) { // the rest of it stands earlier in the message
        if (++jumps > 10 || i + 1 >= m.length) return null;
        if (!end) end = i + 2;
        i = (n & 0x3f) << 8 | m[i + 1];
        continue;
      }
      if (i + 1 + n > m.length) return null;
      parts.push(m.toString('utf8', i + 1, i + 1 + n));
      i += 1 + n;
    }
    return { name: parts.join('.'), end: end };
  }
  for (var left = Math.min(m.readUInt16BE(4), 32); left > 0; left--) {
    var q = read(at);
    if (!q || q.end + 4 > m.length) break;
    out.push({ name: q.name, type: m.readUInt16BE(q.end), unicast: (m.readUInt16BE(q.end + 2) & 0x8000) !== 0 });
    at = q.end + 4;
  }
  return out;
}

/**
 * Answers for [s]: { type: '_watchly-tv._tcp', name, port, ip, text: { key: value } }, until what it returns is called.
 * A network that takes no multicast leaves the TV unlisted; its QR code still works.
 */
function announce(s) {
  var type = s.type + '.local', full = s.name + '.' + type, host = s.name + '.local', timers = [], open = false;
  var socket = dgram.createSocket({ type: 'udp4', reuseAddr: true });

  function answer(ttl, id, asked) {
    var text = Object.keys(s.text).map(function (k) { var b = Buffer.from(k + '=' + s.text[k]).slice(0, 255); return Buffer.concat([Buffer.from([b.length]), b]); });
    var all = [
      record(type, PTR, false, ttl, name(full)),
      record(full, SRV, true, ttl, Buffer.concat([u16(0), u16(0), u16(s.port), name(host)])),
      record(full, TXT, true, ttl, Buffer.concat(text)),
      record(host, A, true, ttl, Buffer.from(s.ip.split('.').map(Number)))
    ];
    var q = asked ? Buffer.concat([name(asked.name), u16(asked.type), u16(1)]) : Buffer.alloc(0);
    return Buffer.concat([u16(id || 0), u16(0x8400), u16(asked ? 1 : 0), u16(all.length), u16(0), u16(0), q].concat(all));
  }
  function send(m, port, to, done) {
    if (!open) return done && done();
    try { socket.send(m, 0, m.length, port, to, function () { if (done) done(); }); } catch (e) { if (done) done(); }
  }

  socket.on('error', function (e) { open = false; console.warn('not listed for phones: ' + e.message); try { socket.close(); } catch (x) { /* closed */ } });
  socket.on('message', function (m, from) {
    var mine = questions(m).filter(function (q) {
      var n = q.name.toLowerCase(), t = q.type;
      return n === type.toLowerCase() ? t === PTR || t === ANY : n === full.toLowerCase() ? t === SRV || t === TXT || t === ANY : n === host.toLowerCase() && (t === A || t === ANY);
    });
    if (!mine.length) return;
    send(answer(120), PORT, GROUP);
    // Asked from another port, by one that hears no multicast; or to be told alone.
    if (from.port !== PORT) send(answer(10, m.readUInt16BE(0), mine[0]), from.port, from.address);
    else if (mine[0].unicast) send(answer(120), from.port, from.address);
  });
  socket.bind(PORT, function () {
    try {
      socket.addMembership(GROUP, s.ip);
      if (socket.setMulticastInterface) socket.setMulticastInterface(s.ip); // Node 8.6 on; before, the system's own choice
      socket.setMulticastTTL(255);
    } catch (e) { console.warn('not listed for phones: ' + e.message); }
    open = true;
    // Said unasked, for a phone that is looking already; again, as either may be lost.
    [0, 1000, 3000].forEach(function (ms) { timers.push(setTimeout(function () { send(answer(120), PORT, GROUP); }, ms)); });
  });
  return function () {
    timers.forEach(clearTimeout);
    // Gone, said with no time left to live, so a phone takes it off its list.
    send(answer(0), PORT, GROUP, function () { open = false; try { socket.close(); } catch (e) { /* closed */ } });
  };
}

module.exports = { announce: announce, questions: questions };
