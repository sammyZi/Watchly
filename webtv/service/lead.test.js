// node service/lead.test.js — the newest read is fetched first; older reads wait behind it and are let go of on close.
'use strict';
const assert = require('assert');
const { EventEmitter } = require('events');
const { lead } = require('./server');

const engine = { selection: [] };
function read(name) {
  const before = engine.selection.slice(), s = new EventEmitter();
  engine.selection.push({ name, priority: 1 }); // as torrent-stream's select does
  lead(engine, before, s);
  return s;
}
const names = () => engine.selection.map(x => x.name + x.priority).join(' ');

const start = read('start');
assert.strictEqual(names(), 'start1');
const resume = read('resume');
assert.strictEqual(names(), 'resume1 start0'); // the resume point leads
read('jump');
assert.strictEqual(names(), 'jump1 resume0 start0');
resume.emit('close'); // put back, so torrent-stream can't let go of it: lead does
assert.strictEqual(names(), 'jump1 start0');
start.emit('end');
assert.strictEqual(names(), 'jump1');
console.log('ok: the newest read leads, older ones let go of');
process.exit(0);
