// Message Stream Encryption, our end dialling out, as libtorrent on Android speaks it. Many peers hang up on a plain
// hello: of 260 that answered one film's calls, 177 did, so the web TV played on a third of the peers Android had.
// patch.js calls a peer back with this once it has hung up like that.
// Plain or RC4 after the hello is the peer's choice (we offer both). ES5: the Tizen 5.5 service runs Node 4.
'use strict';
var crypto = require('crypto');
var Transform = require('stream').Transform;

var PRIME = Buffer.from('ffffffffffffffffc90fdaa22168c234c4c6628b80dc1cd129024e088a67cc74020bbea63b139b22514a08798e3404dd' +
  'ef9519b3cd3a431b302b0a6df25f14374fe1356d6d51c245e485b576625e7ec6f44c42e9a63a36210000000000090563', 'hex');
var LEN = 96, PAD = 512;

function sha(parts) { var h = crypto.createHash('sha1'); parts.forEach(function (p) { h.update(p); }); return h.digest(); }
function wide(b) { return b.length < LEN ? Buffer.concat([Buffer.alloc(LEN - b.length), b]) : b; }
/** RC4, its first 1024 bytes thrown away as MSE says. In JS: OpenSSL 3 no longer has it. */
function rc4(key) {
  var s = new Uint8Array(256), i, j = 0, a = 0, b = 0, t;
  for (i = 0; i < 256; i++) s[i] = i;
  for (i = 0; i < 256; i++) { j = (j + s[i] + key[i % key.length]) & 255; t = s[i]; s[i] = s[j]; s[j] = t; }
  var run = function (d) {
    var out = Buffer.alloc(d.length);
    for (var n = 0; n < d.length; n++) { a = (a + 1) & 255; t = s[a]; b = (b + t) & 255; s[a] = s[b]; s[b] = t; out[n] = d[n] ^ s[(s[a] + t) & 255]; }
    return out;
  };
  run(Buffer.alloc(1024));
  return run;
}
function through(run) { return new Transform({ transform: function (d, enc, cb) { cb(null, run(d)); } }); }

// One key pair for every peer: it hides the stream from a passer-by, nothing more, and each peer then costs one sum, not two.
var dh = null, mine = null;
function own() {
  if (dh) return;
  dh = crypto.createDiffieHellman(PRIME, Buffer.from([2]));
  dh.setPrivateKey(crypto.randomBytes(20));
  mine = wide(dh.generateKeys());
}

/** Joins [wire] to [connection] once the hello is done; any slip ends the connection, as a peer that never answered. */
function secure(connection, wire, infoHash) {
  var buf = Buffer.alloc(0), step = 1, enc, dec, vc, picked, pad;
  own();
  connection.once('connect', function () { connection.write(Buffer.concat([mine, crypto.randomBytes(Math.floor(Math.random() * PAD))])); });
  connection.once('close', function () { if (step) wire.resume(); }); // never joined: its end is still heard
  connection.on('data', hear);
  function hear(d) {
    buf = Buffer.concat([buf, d]);
    try { while (step && next()) { /* as far as these bytes go */ } } catch (e) { connection.destroy(); }
  }
  function next() {
    if (step === 1) {
      if (buf.length < LEN) return false;
      var s = wide(dh.computeSecret(buf.slice(0, LEN)));
      buf = buf.slice(LEN);
      enc = rc4(sha(['keyA', s, infoHash]));
      dec = rc4(sha(['keyB', s, infoHash]));
      vc = dec(Buffer.alloc(8));
      var a = sha(['req2', infoHash]), b = sha(['req3', s]);
      for (var i = 0; i < 20; i++) a[i] ^= b[i];
      var hello = wire.read() || Buffer.alloc(0), head = Buffer.alloc(16); // 8 zeros, what we take, no padding, the hello's length
      head[11] = 3;
      head.writeUInt16BE(hello.length, 14);
      connection.write(Buffer.concat([sha(['req1', s]), a, enc(Buffer.concat([head, hello]))]));
      step = 2;
    } else if (step === 2) {
      var at = buf.indexOf(vc);
      if (at < 0 && buf.length < PAD + 8) return false;
      if (at < 0 || at > PAD) throw new Error('not MSE');
      buf = buf.slice(at + 8);
      step = 3;
    } else if (step === 3) {
      if (buf.length < 6) return false;
      var h = dec(buf.slice(0, 6));
      picked = h.readUInt32BE(0);
      pad = h.readUInt16BE(4);
      if ((picked !== 1 && picked !== 2) || pad > PAD) throw new Error('not MSE');
      buf = buf.slice(6);
      step = 4;
    } else {
      if (buf.length < pad) return false;
      dec(buf.slice(0, pad));
      buf = buf.slice(pad);
      step = 0;
      connection.removeListener('data', hear);
      if (buf.length) wire.write(picked === 2 ? dec(buf) : buf);
      if (picked === 1) connection.pipe(wire).pipe(connection);
      else connection.pipe(through(dec)).pipe(wire).pipe(through(enc)).pipe(connection);
      return false;
    }
    return true;
  }
}

module.exports = { secure: secure, rc4: rc4, sha: sha, PRIME: PRIME };
