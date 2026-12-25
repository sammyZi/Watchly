// node test/layers.test.js — core.js's closeLayer: the player closed with panels open in it takes them along, and the page
// under it has the remote again; a sheet that isn't in it stays.
'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const did = [];
const make = name => ({ name, kids: [], parentNode: null, getClientRects: () => [1], querySelector() { return this.kids[0] || this; },
  appendChild(c) { c.parentNode = this; this.kids.push(c); }, removeChild(c) { c.parentNode = null; this.kids.splice(this.kids.indexOf(c), 1); },
  contains(x) { for (let n = x; n; n = n.parentNode) if (n === this) return true; return false; } });
const app = make('app');
const document = { activeElement: null, getElementById: () => app };
const ctx = vm.createContext({ TV: { focus: el => { document.activeElement = el; } }, window: {}, navigator: {}, document });
vm.runInContext(fs.readFileSync(path.join(__dirname, '..', 'app', 'core.js'), 'utf8') + '\nthis.api = { layers, openLayer, closeLayer };', ctx);
const { layers, openLayer, closeLayer } = ctx.api;
const open = (name, parent) => openLayer({ el: make(name), onClose: () => did.push(name), onShow: () => did.push(name + ' shown') }, parent);

const page = open('page'), player = open('player'), panel = open('panel', player.el);
open('sheet', panel.el);
did.length = 0;
closeLayer(player);
assert.deepStrictEqual(Array.from(layers, l => l.el.name), ['page']);
assert.deepStrictEqual(did.filter(x => !/shown/.test(x)), ['sheet', 'panel', 'player'], 'each closed once, the top one first');
assert.strictEqual(did.filter(x => x === 'page shown').length, 1);
assert.ok(page.el.contains(document.activeElement));

const again = open('player');
open('offer'); // over everything, not in the player
closeLayer(again);
assert.deepStrictEqual(Array.from(layers, l => l.el.name), ['page', 'offer']);
console.log('layers ok');
