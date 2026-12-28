// node service/chapters.test.js — a film's chapters out of its first bytes: PlayerExtrasTest.kt's cases, and out of the
// bytes a player streams.
'use strict';
var assert = require('assert');
var PassThrough = require('stream').PassThrough;
var chaptersOf = require('./audio/mkv').chaptersOf;
var server = require('./server');

function el(id) {
  var body = Buffer.concat([].slice.call(arguments, 1));
  return Buffer.concat([Buffer.from(id, 'hex'), Buffer.from([0x40 | body.length >> 8, body.length & 255]), body]); // sizes in two bytes
}
function num(n) { var b = Buffer.alloc(8); b.writeUInt32BE(Math.floor(n / 4294967296), 0); b.writeUInt32BE(n % 4294967296, 4); return b; }
function chapter(s, name, more) { return el('b6', el('91', num(s * 1e9)), name == null ? Buffer.alloc(0) : el('80', el('85', Buffer.from(name))), more || Buffer.alloc(0)); }

var list = el('1043a770', el('45b9', chapter(0, 'Opening'), chapter(95), chapter(600, 'Hidden', el('98', Buffer.from([1]))), chapter(1300, 'Épilogue')));
// A segment that doesn't say its size, as a stream's does, with other things before and film after.
var head = Buffer.concat([el('1a45dfa3', num(1)), Buffer.from('1853806701ffffffffffffff', 'hex'), el('1549a966', num(5)), list, el('1f43b675', num(9))]);
var want = [{ at: 0, name: 'Opening' }, { at: 95, name: 'Chapter 2' }, { at: 1300, name: 'Épilogue' }];
assert.deepStrictEqual(chaptersOf(head), want);
// Cut short, no chapters, one alone, and not a Matroska file at all.
assert.deepStrictEqual(chaptersOf(head.slice(0, head.length - 60)), []);
assert.deepStrictEqual(chaptersOf(el('18538067', el('1549a966', num(5)))), []);
assert.deepStrictEqual(chaptersOf(el('18538067', el('1043a770', el('45b9', chapter(0, 'All'))))), []);
assert.deepStrictEqual(chaptersOf(Buffer.from('not a film')), []);
assert.deepStrictEqual(chaptersOf(Buffer.alloc(64)), []);
console.log('ok: chapters');

// As it streams: kept from the read of the start, and not lost to a later one of less, or of the middle.
var a = new PassThrough(), b = new PassThrough(), c = new PassThrough();
server.tapSubtitles('f', a, 0);
server.tapSubtitles('f', b, 0);
server.tapSubtitles('f', c, 5000);
a.write(head.slice(0, 40)); a.write(head.slice(40));
b.write(head.slice(0, 30));
c.write(Buffer.alloc(9000));
setTimeout(function () {
  assert.deepStrictEqual(server.chaptersIn('f'), want);
  assert.deepStrictEqual(server.chaptersIn('g'), []);
  console.log('ok: chapters from the bytes the player reads');
}, 50);
