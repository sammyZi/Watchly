// node test/pick.test.js — pick.js against LibTest.kt's cases: which episode a name says it is, and which file of a pack plays.
'use strict';
const assert = require('assert');
const PICK = require('../app/pick.js');

const same = (f, cases) => cases.forEach(([name, want]) => assert.deepStrictEqual(f(name), want, name));
same(PICK.parseEpisode, [['Show.S01E02v2.mkv', { season: 1, episode: 2 }], ['Show.1x02.mkv', { season: 1, episode: 2 }], ['Show - 05.mkv', null]]);
same(PICK.parseAbsolute, [['Show - 723 [1080p].mkv', 723], ['Show E1071', 1071], ['Show S2 [29]', 29], ['Show_588_[720p]', 588], ['Show.S01E05.mkv', null],
  ['Show Season 12 [1080p]', null], ['Film.1080p.mkv', null], ['Film - 2019 (1080p)', null]]);
same(PICK.seasonsIn, [['Show S01-S03 1080p', [1, 2, 3]], ['Show Seasons 2-3', [2, 3]], ['Show S04 1080p', [4]], ['Show 1080p', []]]);

// files by name, each as long as its place says (the later the bigger) unless given one
const files = (...names) => names.map((n, i) => Array.isArray(n) ? { name: n[0], length: n[1] } : { name: n, length: 100 + i });
const pack = files('Show/Show.S01E01.mkv', 'Show/Show.S01E02.mkv', 'Show/Show.S01E03.mkv', 'Show/info.nfo');
assert.strictEqual(PICK.pick(pack, -1, 1, 2, 0), 1);
assert.strictEqual(PICK.pick(pack, -1, 0, 0, 0), 2, 'a film: the biggest video');
assert.strictEqual(PICK.pick(files('Film.sample.mkv', 'Film.mkv', ['Film-trailer.mkv', 900]), -1, 0, 0, 0), 1);
assert.strictEqual(PICK.pick(files('read.me', 'a.nfo'), -1, 1, 1, 0), -1);

// The addon's own place: kept while it is a video, unless another says it is this very episode and that one doesn't.
assert.strictEqual(PICK.pick(pack, 0, 1, 2, 0), 1, 'the one named this episode');
assert.strictEqual(PICK.pick(pack, 3, 1, 2, 0), 1, 'a text file is no episode');
assert.strictEqual(PICK.pick(files('Show - 722.mkv', 'Show - 723.mkv', 'Show - 724.mkv'), 1, 14, 5, 722), 1, 'numbers through the show are counted differently');
assert.strictEqual(PICK.pick(files('a.mkv', 'b.mkv'), 1, 1, 5, 0), 1);

// By the number through the show; a season said beside it decides.
assert.strictEqual(PICK.pick(files('Show - 10.mkv', 'Show - 11.mkv', 'Show - 03.mkv'), -1, 2, 3, 11), 1);
assert.strictEqual(PICK.pick(files('Season 1/Show - 05.mkv', 'Season 2/Show - 05.mkv'), -1, 2, 5, 17), 1);
assert.strictEqual(PICK.pick(files('Show - 04.mkv', 'Show - 05.mkv'), -1, 2, 5, 17), 1, 'one season, numbered from 1');

// Nothing to tell them by: the viewer is asked, rather than the biggest played. A single one is it.
assert.strictEqual(PICK.pick(pack, -1, 9, 9, 0), PICK.ASK);
assert.strictEqual(PICK.pick(files('one.mkv', 'two.mkv'), -1, 1, 1, 0), PICK.ASK);
assert.strictEqual(PICK.pick(files('one.mkv', 'one.sample.mkv'), -1, 1, 1, 0), 0);
console.log('pick ok');
