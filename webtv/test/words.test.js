// node test/words.test.js — core.js's tr with the real lists: a phrase is found whichever way its apostrophes are typed.
'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const app = path.join(__dirname, '..', 'app');
const ctx = vm.createContext({ TV: {}, window: {}, navigator: {}, document: { getElementById: () => null } });
vm.runInContext(fs.readFileSync(path.join(app, 'core.js'), 'utf8') + '\nthis.api = { tr, useLanguage };', ctx);
const { tr, useLanguage } = ctx.api;
const lines = t => fs.readFileSync(path.join(app, 'i18n', t + '.txt'), 'utf8').replace(/\r/g, '').replace(/\n$/, '').split('\n');
const en = lines('en'), fr = lines('fr'), of = s => fr[en.indexOf(s)];

useLanguage(en, fr);
assert.strictEqual(tr('Who’s watching?'), of('Who\'s watching?'));
assert.strictEqual(tr('Who\'s watching?'), of('Who\'s watching?'));
assert.strictEqual(tr('This TV can’t play {} sound.'.replace('{}', 'DTS')), of('This TV can’t play {} sound.').replace('{1}', 'DTS')); // curly in the list
assert.strictEqual(tr('This TV can\'t play DTS sound.'), tr('This TV can’t play DTS sound.'));
assert.strictEqual(tr('Couldn’t find Ocean’s Eleven — check the link and your connection'), of('Couldn\'t find {} — check the link and your connection').replace('{1}', 'Ocean’s Eleven')); // the name as it was
assert.strictEqual(tr('Ocean’s Eleven'), 'Ocean’s Eleven');
console.log('words ok');
