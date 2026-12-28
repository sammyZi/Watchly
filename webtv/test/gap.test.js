// node test/gap.test.js — gap.js over the real style.css and scripts: no flex gap is left without its margins.
'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const { gapCss, rulesOf, gapsOf } = require('../gap.js');

const app = path.join(__dirname, '..', 'app');
const css = fs.readFileSync(path.join(app, 'style.css'), 'utf8');
const scripts = fs.readdirSync(app).filter(f => /\.js$/.test(f) && f !== 'keys.js').map(f => fs.readFileSync(path.join(app, f), 'utf8')).join('\n');
const made = gapCss(css, scripts), has = sel => made.indexOf('\n' + sel + ' > * ') >= 0 || made.indexOf(sel + ' > * ') === 0;

// Every rule with a gap has its margins; counted in the text itself too, so that a rule the reader misses is noticed.
const spaced = rulesOf(css).filter(r => gapsOf(r[1]).some(Boolean));
spaced.forEach(r => assert.ok(/grid/.test(r[1].display || '') || has(r[0]), r[0] + ' has a gap and no margins'));
const bodies = css.replace(/\/\*[\s\S]*?\*\//g, '').match(/\{[^{}]*[{;\s](?:row-|column-)?gap:[^{}]*\}/g).length;
assert.strictEqual(new Set(spaced.map(r => r[1])).size, bodies, 'a gap in @media or in a rule that was not read');
// A box is turned (wrapped, made a column) in the rule that gives its gap: here the margins would go by the other.
const names = sel => sel.split(/[\s>]+/).pop().match(/\.[\w-]+/g) || [], gapped = spaced.reduce((l, r) => l.concat(names(r[0])), []);
rulesOf(css).filter(r => !gapsOf(r[1]).some(Boolean) && (r[1]['flex-wrap'] || r[1]['flex-direction']) && !r[1].display).forEach(r =>
  assert.ok(!names(r[0]).some(n => gapped.indexOf(n) >= 0), r[0] + ' turns a box without giving its gap'));
// A wrapped box takes its last margins back with its own: one of its own to the right or below would be lost.
spaced.filter(r => /^wrap/.test(r[1]['flex-wrap'] || '')).forEach(r =>
  assert.ok(!Object.keys(r[1]).some(k => /^margin(-right|-bottom)?$/.test(k)), r[0] + ' is wrapped and has a margin of its own'));

// The scripts' own gaps: each is a plain text, not put together, and has its class.
(scripts.match(/(?<!-)\bgap:(?!\\).{0,12}/g) || []).forEach(s => {
  const m = /^gap: ?([\d.]+rem)[;'"`]/.exec(s);
  assert.ok(m, 'a gap core.js cannot name a class by: ' + s);
  assert.ok(made.indexOf('.g' + m[1].replace(/\W/g, '_')) >= 0, s);
});

// What it makes.
const one = (c, js) => gapCss(c, /function gapClass[\s\S]*?\n\}/.exec(scripts)[0] + (js || '')).trim();
assert.strictEqual(one('.a { display: flex; gap: 8rem; }'), '.a > * + * { margin-left: 8rem; }');
assert.strictEqual(one('.a { display: flex; flex-direction: column; gap: 8rem 2rem; }'), '.a > * + * { margin-top: 8rem; }');
assert.strictEqual(one('.a { display: flex; flex-wrap: wrap; gap: 20rem 16rem; }'),
  '.a > * { margin-right: 16rem; margin-bottom: 20rem; }\n.a { margin-right: calc(-1 * 16rem); margin-bottom: calc(-1 * 20rem); }');
assert.strictEqual(one('.a { display: flex; flex-wrap: wrap; gap: 9rem; } .b .a { gap: 0; }').split('\n').slice(2).join(''),
  '.b .a > * { margin-right: 0; margin-bottom: 0; }.b .a { margin-right: 0; margin-bottom: 0; }');
assert.strictEqual(one('.a { display: grid; gap: 8rem; } @media (x) { .b { display: flex; gap: 1rem; } }'), '');
assert.strictEqual(one('', " h('div', { style: 'display:flex;flex-direction:column;gap:12rem' })"), '.g12remc > * + * { margin-top: 12rem; }');
console.log('gap: ' + spaced.length + ' rules ok');
