// node test/browse.test.js — browse.js's pure pieces: what TMDB is asked for a studio, a dark logo made readable, two lists taken in turn.
'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const ctx = vm.createContext({ window: {}, ANIME_GENRE: 'Anime', tmdbImage: (size, p) => size + p, unwatched: l => l });
vm.runInContext(fs.readFileSync(path.join(__dirname, '..', 'app', 'browse.js'), 'utf8') + '\nthis.STUDIOS = STUDIOS;', ctx);

const netflix = ctx.STUDIOS[0], a24 = ctx.STUDIOS.find(s => s.name === 'A24');
assert.strictEqual(ctx.studioQuery(netflix, 'tv', 2), '/discover/tv?with_networks=213&sort_by=popularity.desc&include_adult=false&page=2');
assert.strictEqual(ctx.studioQuery(a24, 'movie', 1, 'Horror', 2010, 7),
  '/discover/movie?with_companies=41077&sort_by=popularity.desc&include_adult=false&page=1&with_genres=27&primary_release_date.gte=2010-01-01&primary_release_date.lte=2019-12-31&vote_average.gte=7&vote_count.gte=50');
assert.ok(/first_air_date\.lte=1989-12-31$/.test(ctx.studioQuery(netflix, 'tv', 1, null, 0)), 'before 1990');
assert.ok(/with_genres=16&with_original_language=ja$/.test(ctx.studioQuery(netflix, 'tv', 1, 'Anime')), 'anime is Japanese animation');
assert.ok(ctx.studioGenres('movie').includes('History') && !ctx.studioGenres('tv').includes('History'));

const shown = list => { const px = [].concat(...list); ctx.logoOnDark(px); return px; };
const black = [0, 0, 0, 255], white = [255, 255, 255, 255], red = [105, 0, 0, 255], clear = [0, 0, 0, 0];
assert.deepStrictEqual(shown([black, black, black, white, clear]), [].concat(white, white, white, black, clear), 'all black: turned about whole');
assert.deepStrictEqual(shown([red, black, white]), [210, 0, 0, 255].concat(white, white), 'with a colour: that lifted, the black white');
assert.deepStrictEqual(shown([white, white, black]), [].concat(white, white, black), 'white already: as it is');

const t = id => ({ id });
const ids = l => Array.from(l, m => m.id).join();
assert.strictEqual(ids(ctx.filmsAndSeries([t('f1'), t('s1'), t('f2'), t('f3')], [t('s1'), t('s2')])), 's1,f1,s2,f2,f3', 'in turn, a series never as a film');

// Home's shelves: the genres picked are its only genre rows, the rest of them there with none picked.
Object.assign(ctx, { kidsOn: () => false, serverShelves: () => [], addonShelves: () => [], shelfUrl: (type, g) => type + '/' + (g || ''), TRENDING: 'week', isImdb: id => /^tt/.test(id),
  SHELVES: [['Trending Movies', 'movie'], ['Popular Series', 'series'], ['Action', 'movie', 'Action']] });
const rows = genres => Array.from(ctx.homeShelves(genres), s => s.key).join();
assert.strictEqual(rows([]), 'shelf:movie:,shelf:series:,shelf:movie:Action');
assert.strictEqual(rows(['Drama', 'Anime']), 'shelf:movie:Drama,shelf:series:Anime,shelf:movie:,shelf:series:');

// The scores a search's answers came without: those asked for alone, and one with no answer left as it was.
const asked = [];
ctx.kept = key => { asked.push(key); return key === 'score:tt2' ? Promise.resolve('7.5') : Promise.reject(new Error('offline')); };
ctx.withScores([{ id: 'tt1', imdbRating: '8' }, { id: 'tt2' }, { id: 'tt3' }, { id: 'x' }]).then(l => {
  assert.strictEqual(Array.from(l, m => m.imdbRating || '-').join(), '8,7.5,-,-');
  assert.strictEqual(asked.join(), 'score:tt2,score:tt3');
  console.log('browse ok');
}).catch(e => { console.error(e); process.exit(1); });
