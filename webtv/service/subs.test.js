// node service/subs.test.js — an MKV's own subtitles, read from the bytes as they stream: from the start, then
// from a jump into the middle (a new range, as the player asks for after a seek).
'use strict';
var assert = require('assert');
var PassThrough = require('stream').PassThrough;
var server = require('./server');

function el(id, payload) {
  if (typeof payload === 'string') payload = Buffer.from(payload);
  var size = Buffer.alloc(8); size[0] = 1; size.writeUIntBE(payload.length, 2, 6); // 8-byte size
  return Buffer.concat([Buffer.from(id, 'hex'), size, payload]);
}
function uint(n, bytes) { var b = Buffer.alloc(bytes || 4); b.writeUIntBE(n, 0, bytes || 4); return b; }
function cluster(ms, text, dur) {
  var block = Buffer.concat([Buffer.from([0x81]), uint(0, 2), Buffer.from([0]), Buffer.from(text)]);
  return el('1f43b675', Buffer.concat([el('e7', uint(ms)), el('a0', Buffer.concat([el('a1', block), el('9b', uint(dur))]))]));
}
var head = Buffer.concat([
  el('1a45dfa3', Buffer.concat([el('4282', 'matroska'), el('4287', uint(4, 1)), el('4285', uint(2, 1))])),
  Buffer.from('1853806701ffffffffffffff', 'hex'), // Segment, size unknown
  el('1549a966', el('2ad7b1', uint(1000000))),
  el('1654ae6b', Buffer.concat([
    el('ae', Buffer.concat([el('d7', uint(1, 1)), el('83', uint(0x11, 1)), el('86', 'S_TEXT/UTF8'), el('536e', 'Full Subtitles')])), // no Language: English
    el('ae', Buffer.concat([el('d7', uint(2, 1)), el('83', uint(2, 1)), el('86', 'A_AAC'), el('22b59c', 'jpn')])),
    el('ae', Buffer.concat([el('d7', uint(3, 1)), el('83', uint(2, 1)), el('86', 'A_AAC'), el('536e', 'Dub')]))
  ]))
]);
var first = cluster(1000, 'Hello there', 500), filler = cluster(30000, 'In between', 800), later = cluster(60000, 'Much later', 700);

function serve(bytes, done) {
  var s = new PassThrough();
  server.tapSubtitles('f', s);
  s.resume();
  s.on('end', function () { setTimeout(done, 50); });
  s.end(bytes);
}

serve(Buffer.concat([head, first]), function () {
  var got = server.subsOf('f');
  assert.deepStrictEqual(got.tracks, [{ number: 1, language: 'eng', name: 'Full Subtitles', type: 'utf8', def: true }]);
  assert.deepStrictEqual(got.audio, [{ number: 2, language: 'jpn', name: '' }, { number: 3, language: 'eng', name: 'Dub' }]);
  assert.deepStrictEqual(got.cues[1][1000], [1000, 500, 'Hello there']);
  // A jump: the next range starts partway through a cluster before the one wanted.
  serve(Buffer.concat([filler.slice(5), later]), function () {
    assert.deepStrictEqual(got.cues[1][60000], [60000, 700, 'Much later']);
    console.log('ok: tracks and cues, from the start and after a jump');
    checksum();

  });
});

// A Blu-ray (PGS) track, zlib-compressed as mkvmerge writes it: its pictures kept once asked for, and drawn by
// app/pgs.js — a 2×2 object at (1, 0) of a 4×2 frame, its top row white, its bottom row clear.
function pgs() {
  var seg = function (type, data) { return Buffer.concat([Buffer.from([type]), uint(data.length, 2), Buffer.from(data)]); };
  var rle = [0, 0x82, 1, 0, 0, 0, 2, 0, 0];
  var set = Buffer.concat([
    seg(0x16, [0, 4, 0, 2, 0x10, 0, 0, 0x80, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0]),
    seg(0x14, [0, 0, 1, 235, 128, 128, 255]),
    seg(0x15, [0, 0, 0, 0xC0, 0, 0, 4 + rle.length, 0, 2, 0, 2].concat(rle)),
    seg(0x80, [])
  ]);
  var compressed = el('6d80', el('6240', el('5034', el('4254', uint(0, 1)))));
  var pgsHead = Buffer.concat([head, el('1654ae6b',
    el('ae', Buffer.concat([el('d7', uint(4, 1)), el('83', uint(0x11, 1)), el('86', 'S_HDMV/PGS'), el('536e', 'SDH'), compressed])))]);
  var block = Buffer.concat([Buffer.from([0x84]), uint(250, 2), Buffer.from([0x80]), require('zlib').deflateSync(set)]);
  var clusterPgs = el('1f43b675', Buffer.concat([el('e7', uint(5000)), el('a3', block)]));
  var s = new PassThrough();
  server.tapSubtitles('g', s);
  s.resume();
  s.write(pgsHead);
  setTimeout(function () {
    var got = server.subsOf('g');
    assert.deepStrictEqual(got.tracks.filter(function (x) { return x.type === 'pgs'; }), [{ number: 4, language: 'eng', name: 'SDH', type: 'pgs', def: true }]);
    got.pgs[4].want = true; // the app picked it (GET /subs?track=4)
    s.end(clusterPgs);
    setTimeout(function () {
      assert.strictEqual(got.pgs[4].sets.length, 1);
      assert.strictEqual(got.pgs[4].sets[0][0], 5250);
      var pic = require('../app/pgs.js').decode(Buffer.from(got.pgs[4].sets[0][1], 'base64'));
      assert.deepStrictEqual([pic.w, pic.h, pic.objects.length, pic.objects[0].x, pic.objects[0].y, pic.objects[0].w, pic.objects[0].h], [4, 2, 1, 1, 0, 2, 2]);
      assert.deepStrictEqual(Array.from(pic.objects[0].pixels), [235, 235, 235, 255, 235, 235, 235, 255, 0, 0, 0, 0, 0, 0, 0, 0]);
      console.log('ok: a PGS track kept and drawn');
    }, 50);
  }, 50);
}

// FFmpeg's Clusters start with a checksum, and their name may fall where two chunks meet.
function checksum() {
  var c = cluster(90000, 'With a checksum', 600), size = Buffer.alloc(8), rest = c.slice(12), s = new PassThrough(), got = server.subsOf('f');
  size[0] = 1; size.writeUIntBE(rest.length + 6, 2, 6);
  var whole = Buffer.concat([filler.slice(5), Buffer.from('1f43b675', 'hex'), size, Buffer.from('bf8401020304', 'hex'), rest]), cut = filler.length - 5 + 2;
  server.tapSubtitles('f', s);
  s.resume();
  s.write(whole.slice(0, cut));
  setTimeout(function () { s.end(whole.slice(cut)); }, 20);
  s.on('end', function () { setTimeout(function () {
    assert.deepStrictEqual(got.cues[1][90000], [90000, 600, 'With a checksum']);
    console.log('ok: a Cluster with a checksum, cut in two');
    pgs();
  }, 50); });
}
