// node test/player.test.js — PlayerExtrasTest.kt's cases on data.js: when credits are skipped, what a film holds,
// subtitles without their sounds.
'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const ctx = vm.createContext({ console, setTimeout, clearTimeout, navigator: { language: 'en' }, localStorage: { getItem: () => null, setItem() {}, removeItem() {} }, TV: {} });
ctx.window = ctx;
const read = f => fs.readFileSync(path.join(__dirname, '../app', f), 'utf8');
vm.runInContext(read('core.js') + read('data.js') + '\nObject.assign(this, { skipsOf, skipAt, toTheEnd, onBar, parseContentGuide, withoutSounds });', ctx);
const plain = x => JSON.parse(JSON.stringify(x)), yes = () => true, no = () => false;

(async () => {
  // Skips: IntroDB's first, TheIntroDB's for what it lacks. An end of null is the end of the film, for credits alone.
  const answers = { theintro: {}, own: {} };
  ctx.TV.getJSON = u => Promise.resolve(/theintrodb/.test(u) ? answers.theintro : answers.own);
  answers.theintro = { credits: [{ start_ms: 2400000, end_ms: null }], intro: [{ start_ms: 1000, end_ms: null }] };
  const [toEnd] = await ctx.skipsOf('tt1', 1, 1);
  assert.deepStrictEqual([toEnd.start, toEnd.end, toEnd.span], [2400, Infinity, 'Skip credits']);
  answers.theintro = { credits: [{ start_ms: null, end_ms: 5000 }] }; // no start is no credits: they can't begin the film
  assert.strictEqual((await ctx.skipsOf('tt1', 1, 2)).length, 0);
  answers.own = { outro: { start_sec: 2400, end_sec: 2500 } };
  const [before] = await ctx.skipsOf('tt1', 1, 3);
  assert.deepStrictEqual(plain(before), { start: 2400, end: 2500, span: 'Skip credits' });

  assert.strictEqual(ctx.skipAt([toEnd], 2410, 2600, yes), toEnd);
  assert.strictEqual(ctx.skipAt([toEnd], 2410, 2600, no), null);
  // A scene after them: worth skipping to in a film too.
  assert.ok(!ctx.toTheEnd(before, 2600));
  assert.strictEqual(ctx.skipAt([before], 2410, 2600, no), before);
  // Not over the last line before them, and never in the first half: that is a wrong time.
  assert.strictEqual(ctx.skipAt([before], 2399, 2600, yes), null);
  assert.strictEqual(ctx.skipAt([before], 2410, 6000, yes), null);
  const intro = { start: 60, end: 90, span: 'Skip intro' };
  assert.strictEqual(ctx.skipAt([intro, before], 58.5, 2600, no), intro);
  assert.strictEqual(ctx.skipAt([intro], 70, 92, yes), null, 'to the video’s end: someone else’s cut');
  // On the bar: to its end and no further, nothing past it, no credits in the first half, and none while the length isn't known.
  assert.deepStrictEqual(plain(ctx.onBar([{ start: 0, end: 250, span: 'Skip intro' }, toEnd], 2500)), [{ left: 0, width: 10, colour: '#FFC93C' }, { left: 96, width: 4, colour: '#A970FF' }]);
  assert.deepStrictEqual([ctx.onBar([before], 6000).length, ctx.onBar([before], 2000).length, ctx.onBar([before], 0).length, ctx.onBar([before], NaN).length], [0, 0, 0, 0]);
  console.log('ok: skips');

  const votes = o => Object.keys(o).map(k => ({ severityLevel: k, voteCount: o[k] }));
  const kind = (category, o) => ({ category, severityBreakdowns: votes(o) });
  assert.deepStrictEqual(plain(ctx.parseContentGuide({ parentsGuide: [kind('SEXUAL_CONTENT', { none: 90, mild: 20 }), kind('PROFANITY', { mild: 30, moderate: 9 }),
    kind('VIOLENCE', { moderate: 3, severe: 80 }), kind('ALCOHOL_DRUGS', { severe: 2 }), kind('NEW_ONE', { severe: 200 })] })),
  [{ what: 'Violence', level: 3, word: 'Severe' }, { what: 'Strong language', level: 1, word: 'Mild' }]);
  assert.strictEqual(ctx.parseContentGuide({}).length, 0);
  console.log('ok: content guide');

  assert.strictEqual(ctx.withoutSounds('[door creaks]\nJOHN: Come in.'), 'Come in.');
  assert.strictEqual(ctx.withoutSounds('- MAN 2: Who is it?\n- (sighs) Me.'), '- Who is it?\n- Me.');
  assert.strictEqual(ctx.withoutSounds('[tense music\ncontinues]'), '');
  assert.strictEqual(ctx.withoutSounds('♪ ♪'), '');
  // Words of the film: a time, a word and a colon, a song's lines.
  assert.strictEqual(ctx.withoutSounds('It\'s 10:30.\nNote: run.'), 'It\'s 10:30.\nNote: run.');
  assert.strictEqual(ctx.withoutSounds('♪ Hello darkness ♪'), '♪ Hello darkness ♪');
  assert.strictEqual(ctx.withoutSounds('ÉLOÏSE: Oui.\n中文: 好'), 'Oui.\n中文: 好');
  console.log('ok: sounds left out');
})().catch(e => { console.error(e); process.exit(1); });
