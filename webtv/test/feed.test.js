// node test/feed.test.js — core.js's feed(): a row or grid built as it is walked, never short of the cells ahead, never doubled.
'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const ctx = vm.createContext({ TV: {}, window: {}, navigator: {}, document: {} });
vm.runInContext(fs.readFileSync(path.join(__dirname, '..', 'app', 'core.js'), 'utf8') + '\nthis.feed = feed;', ctx);

function fakeBox() {
  const box = { children: [], get firstChild() { return box.children[0]; }, removeChild(c) { box.children.splice(box.children.indexOf(c), 1); }, appendChild(c) { c.box = box; box.children.push(c); } };
  return box;
}
const make = (x, i) => ({ x, i, get nextElementSibling() { return this.box.children[this.box.children.indexOf(this) + 1] || null; } });
const list = Array.from({ length: 40 }, (_, i) => 'm' + i);

const box = ctx.feed(fakeBox(), list, make, 8, 7);
assert.strictEqual(box.children.length, 8, 'only the first cells at once');
box._feed(box.children[0]);
assert.strictEqual(box.children.length, 8, 'the first has its 7 ahead already');
for (let i = 1; i < 40; i++) {
  box._feed(box.children[i]);
  assert.strictEqual(box.children.length, Math.min(40, i + 8), '7 ahead of cell ' + i);
}
assert.deepStrictEqual(box.children.map(c => c.x + c.i), list.map((x, i) => x + i), 'each once, in order');
assert.strictEqual(ctx.feed(fakeBox(), list.slice(0, 3), make, 8, 7).children.length, 3, 'a short list is all there');
assert.strictEqual(ctx.feed(box, ['z'], make, 8, 7).children.length, 1, 'filled again: the old cells go');
console.log('feed ok');
