// Looking around, as Android TV's Search, StudioScreen and GenreScreen: popular titles, networks, studios and genres, each with filters.
// A studio everywhere: { id, name, logo, network } — logo a full address or '', network true for a TV network.
'use strict';

/* ---------- Studios (TmdbTitle.kt) ---------- */
// The best known, to browse from without a title of theirs open. TMDB's numbers for them.
const STUDIOS = [
  [213, 'Netflix', 'wwemzKWzjKYJFfCeiB57q3r4Bcm', true], [49, 'HBO', 'tuomPhY2UtuPTqqFnKMVHvSb724', true],
  [2739, 'Disney+', '1edZOYAfoyZyZ3rklNSiUpXX30Q', true], [1024, 'Prime Video', 'w7HfLNm9CWwRmAMU58udl2L7We7', true],
  [2552, 'Apple TV', 'bngHRFi794mnMq34gfVcm9nDxN1', true], [453, 'Hulu', 'pqUTCleNUiTLAVlelGxUgWn1ELh', true],
  [174, 'AMC', 'pmvRmATOCaDykE6JrVoeYxlFHw3', true], [4, 'BBC One', 'uJjcCg3O4DMEjM0xtno9OWFciRP', true],
  [420, 'Marvel Studios', 'mIkZDuulwMPzESbzF9lg3rD8CcO', false], [3, 'Pixar', '1TjvGVDMYsj6JBxOAkUHpPEwLf7', false],
  [41077, 'A24', '1ZXsGaFPgrgS6ZZGS37AqD5uU12', false], [10342, 'Studio Ghibli', 'uFuxPEZRUcBTEiYIxjHJq62Vr77', false],
  [174, 'Warner Bros. Pictures', 'zhD3hhtKB5qyv7ZeL4uLpNxgMVU', false], [33, 'Universal Pictures', '8lvHyhjr8oUKOOy2dKXoALWKdp0', false],
  [2, 'Walt Disney Pictures', 'wdrCwmRnLFJhEoH8GSfymY85KHT', false], [1, 'Lucasfilm Ltd.', 'tlVSws0RvvtPBwViUyOFAO0vcQS', false]
].map(s => ({ id: s[0], name: s[1], logo: tmdbImage('w300', '/' + s[2] + '.png'), network: s[3] }));
// TMDB's numbers for the app's genres, films' and series': it has none for sport, and fewer for series.
const FILM_GENRES = { Anime: 16, Action: 28, Adventure: 12, Animation: 16, Comedy: 35, Crime: 80, Documentary: 99, Drama: 18, Family: 10751, Fantasy: 14,
  History: 36, Horror: 27, Mystery: 9648, Romance: 10749, 'Sci-Fi': 878, Thriller: 53, War: 10752, Western: 37 };
const SERIES_GENRES = { Anime: 16, Action: 10759, Adventure: 10759, Animation: 16, Comedy: 35, Crime: 80, Documentary: 99, Drama: 18, Family: 10751, Fantasy: 10765,
  Mystery: 9648, 'Sci-Fi': 10765, War: 10768, Western: 37 };
function studioGenres(kind) { return Object.keys(kind === 'tv' ? SERIES_GENRES : FILM_GENRES); }
// What to ask TMDB for a page of a studio's, best known first; kind 'movie' or 'tv', least of TMDB's own score.
function studioQuery(studio, kind, page, genre, decade, least) {
  const tv = kind === 'tv', date = tv ? 'first_air_date' : 'primary_release_date', number = (tv ? SERIES_GENRES : FILM_GENRES)[genre];
  return '/discover/' + (tv ? 'tv' : 'movie') + '?' + (studio.network ? 'with_networks' : 'with_companies') + '=' + studio.id + '&sort_by=popularity.desc&include_adult=false&page=' + page +
    (number ? '&with_genres=' + number : '') + (genre === ANIME_GENRE ? '&with_original_language=ja' : '') +
    // 0 is everything before 1990.
    (decade == null ? '' : decade === 0 ? '&' + date + '.lte=1989-12-31' : '&' + date + '.gte=' + decade + '-01-01&' + date + '.lte=' + (decade + 9) + '-12-31') +
    // A ten from three voters is no ten.
    (least ? '&vote_average.gte=' + least + '&vote_count.gte=50' : '');
}

// A studio's logo, its RGBA pixels made to read on a dark plate: its colours stay its own, the dim ones lifted, and the black
// goes white. One with no colour, drawn mostly in black, is turned about whole, so what is white in it still shows.
function logoOnDark(px) {
  const most = i => Math.max(px[i], px[i + 1], px[i + 2]);
  const coloured = i => { const top = most(i); return top >= 60 && top - Math.min(px[i], px[i + 1], px[i + 2]) >= top * 0.3; };
  let solid = 0, colour = 0, dark = 0;
  for (let i = 0; i < px.length; i += 4) {
    if (px[i + 3] < 128) continue;
    solid++;
    if (coloured(i)) colour++; else if (most(i) < 128) dark++;
  }
  const hasColour = colour > Math.floor(solid / 20), turned = !hasColour && dark > Math.floor((solid - colour) / 2);
  for (let i = 0; i < px.length; i += 4) {
    if (!px[i + 3]) continue;
    const top = most(i), was = coloured(i);
    for (let k = i; k < i + 3; k++) {
      if (was) px[k] = Math.floor(px[k] * Math.max(top, 210) / top);
      else if (turned) px[k] = 255 - px[k];
      else if (hasColour && top < 128) px[k] = 255;
    }
  }
}
const readableLogos = {}; // by address, for as long as the app is open
function readableLogo(url) {
  url = url.replace(/(image\.tmdb\.org\/t\/p\/)\w+\//, '$1w300/'); // the widest one is drawn is 280px
  return readableLogos[url] || (readableLogos[url] = new Promise((done, fail) => {
    const img = new Image();
    img.crossOrigin = 'anonymous';
    img.onload = () => {
      const c = document.createElement('canvas'), by = Math.min(1, 300 / img.width, 130 / img.height);
      c.width = Math.max(1, Math.round(img.width * by));
      c.height = Math.max(1, Math.round(img.height * by));
      const x = c.getContext('2d');
      x.drawImage(img, 0, 0, c.width, c.height);
      const d = x.getImageData(0, 0, c.width, c.height);
      logoOnDark(d.data);
      x.putImageData(d, 0, 0);
      done(c.toDataURL());
    };
    img.onerror = () => { delete readableLogos[url]; fail(); };
    img.src = url;
  }));
}
// Its logo in its own colours on a dark plate, or its name when there is none to show. cls: one more class, for its size.
function studioPlate(s, cls) {
  const el = h('div.splate' + (cls ? '.' + cls.replace(/^\./, '') : ''));
  const named = () => swap(el, h('div.t-label.clamp2', { text: s.name }));
  if (s.logo) readableLogo(s.logo).then(src => swap(el, h('img', { src, alt: s.name })), named); else named();
  return el;
}
function studioCard(s) { return h('button.f.fx.ring.scard', { onclick: () => openStudio(s) }, studioPlate(s)); }

/* ---------- Cards ---------- */
// A card TMDB knows, as the app's own poster.
function tmdbPoster(c) {
  return posterCard({ name: c.name, poster: c.poster, type: c.kind === 'tv' ? 'series' : 'movie' }, { sub: c.year, card: c, onClick: () => openTmdbCard(c) });
}
// A card's IMDb score where its list came without one. Asked once the card has stayed in view a moment, so a walk past asks nothing.
const askScores = window.IntersectionObserver ? new IntersectionObserver(seen => seen.forEach(e => {
  const el = e.target;
  clearTimeout(el._score);
  if (e.intersectionRatio > 0) el._score = setTimeout(() => { askScores.unobserve(el); el._ask(); }, 300);
})) : null;
// Not through cached(): it would keep a series' every episode for one number.
function scoreOf(id, type) {
  return kept('score:' + id, 864e5, () => TV.getJSON(CINEMETA + '/meta/' + (type === 'series' ? 'series' : 'movie') + '/' + id + '.json').then(r => (r.meta && r.meta.imdbRating) || ''));
}
// The same titles with the scores their list came without, four asked for at a time: a search's answers carry none.
function withScores(list) {
  let at = 0;
  const out = list.slice();
  const next = () => {
    while (at < out.length && (out[at].imdbRating || !isImdb(out[at].id))) at++;
    if (at >= out.length) return Promise.resolve();
    const i = at++;
    return scoreOf(out[i].id, out[i].type).then(s => { out[i] = Object.assign({}, out[i], { imdbRating: s }); }, () => {}).then(next);
  };
  return Promise.all([0, 1, 2, 3].map(next)).then(() => out);
}
function scoreLater(el, m, card) {
  if (!askScores || !(card || isImdb(m.id))) return;
  el._ask = () => (card ? tmdbImdb({ kind: card.kind, id: card.tmdb }) : Promise.resolve(m.id)).then(id => isImdb(id) && scoreOf(id, m.type))
    .then(score => { add(el, imdbMark(score)); }, () => { /* none, then */ });
  askScores.observe(el);
}

/* ---------- Search before anything is asked: somewhere to look around ---------- */
// A film everyone knows for each genre's tile, by its IMDb id.
const GENRE_ART = { Anime: 'tt9335498', Action: 'tt2911666', Adventure: 'tt0082971', Animation: 'tt4633694', Comedy: 'tt2278388', Crime: 'tt0068646',
  Documentary: 'tt7775622', Drama: 'tt0111161', Family: 'tt0099785', Fantasy: 'tt0241527', History: 'tt15398776', Horror: 'tt1396484', Mystery: 'tt8946378',
  Romance: 'tt3783958', 'Sci-Fi': 'tt0816692', Sport: 'tt0075148', Thriller: 'tt0114369', War: 'tt8579674', Western: 'tt1853728' };
// The tiles a kids profile gets: none whose scene isn't for them.
const KIDS_GENRES = ['Animation', 'Family', 'Adventure', 'Fantasy'];
// One from each list in turn, each title once: no list crowds out the others.
function interleave(lists) {
  const out = [], seen = {};
  for (let i = 0; lists.some(l => i < l.length); i++) lists.forEach(l => { const m = l[i]; if (m && !seen[m.id]) { seen[m.id] = 1; out.push(m); } });
  return out;
}
// Cinemeta's film lists carry some series too: those go from the films.
function filmsAndSeries(films, shows) {
  const ids = {};
  shows.forEach(m => { ids[m.id] = 1; });
  return unwatched(interleave([shows, films.filter(m => !ids[m.id])]));
}
function lookAround() {
  const popular = h('div'), WEEKS = [TRENDING, TRENDING_TV];
  const rail = (heading, row) => [h('div.t-title.bold', { text: heading }), h('div.track.tall', null, row)];
  const fill = lists => {
    const l = unwatched(interleave(lists.map(x => x || []))).slice(0, 20);
    if (!l.length) return false;
    popular.className = 'brail';
    popular.setAttribute('data-row', '1');
    swap(popular, rail('Popular right now', feedRow(h('div.in'), l, m => posterCard(m, { sub: String(m.releaseInfo || m.year || '').slice(0, 4) }))));
    // Come in over the row in focus, it moved that one down.
    const at = document.activeElement;
    if (at && at.classList.contains('f') && popular.parentNode && popular.parentNode.contains(at)) TV.reveal(at);
    return true;
  };
  if (!fill(WEEKS.map(peekCatalog))) (kidsOn() ? loadFamily() : Promise.resolve()).then(() => Promise.all(WEEKS.map(u => catalog(u).catch(() => [])))).then(fill);
  // TMDB knows whose is whose, so not without it.
  const theirs = kidsOn() || !KEY.TMDB_KEY ? [] : [['Networks', true], ['Studios', false]];
  return h('div', null, [popular].concat(
    theirs.map(t => h('div.brail', { 'data-row': '1' }, rail(t[0], h('div.in', null, STUDIOS.filter(s => s.network === t[1]).map(studioCard))))),
    h('div.brail', null, [h('div.t-title.bold', { text: 'Genres' }), h('div.gtiles', null, (kidsOn() ? KIDS_GENRES : GENRES).map(g =>
      h('button.f.fx.ring.gtile.art', { bg: IMG + '/background/small/' + GENRE_ART[g] + '/img', onclick: () => openGenre(g) }, h('div.nm', null, h('div.one', { text: g }))))) ])
  ));
}

/* ---------- Posters under a line of filters, each with its list (TitleExtras.kt's NarrowedGrid) ---------- */
// A filter: { title, none, choices(), now(), pick(value) }. none: what it says with nothing picked; null where one always is.
const pairs = (values, label) => values.map(v => ({ value: v, label: label(v) }));
const FILMS_SERIES = [{ value: 'movie', label: 'Films' }, { value: 'tv', label: 'Series' }];
const DECADES = pairs([2020, 2010, 2000, 1990, 0], v => v ? v + 's' : 'Before 1990');
function focusedCell(grid) { return Array.prototype.filter.call(grid.children, c => c.contains(document.activeElement))[0]; }
// The line of them: { el, first, paint, touched }. touched: one was opened, so the remote is on them, and stays there.
function filterPills(filters, changed) {
  const line = { paint: paintPills, touched: false };
  const pills = filters.map(f => {
    const b = chip('', false, () => {
      line.touched = true;
      sheet(f.title, (f.none ? [{ value: null, label: f.none }] : []).concat(f.choices()), f.now(), v => { if (v !== f.now()) { f.pick(v); repaint(); } });
    });
    b.appendChild(icon('chevron-down', 16));
    return b;
  });
  const wipe = chip('Clear', false, () => {
    line.touched = true;
    TV.focus(pills[0]); // before this button goes
    filters.forEach(f => { if (f.none) f.pick(null); });
    repaint();
  }, { icon: 'x' });
  function paintPills() {
    let any = false;
    filters.forEach((f, i) => {
      const picked = f.none != null && f.now() != null, now = f.choices().filter(c => c.value === f.now())[0];
      pills[i].querySelector('span').textContent = tr(now ? now.label : f.none);
      pills[i].classList.toggle('on', picked);
      any = any || picked;
    });
    wipe.style.display = any ? '' : 'none';
  }
  function repaint() { paintPills(); changed(); }
  paintPills();
  line.first = pills[0];
  line.el = h('div.pills', { 'data-row': '1' }, pills.concat(wipe));
  return line;
}
function narrowedPage(head, filters, changed) {
  const grid = h('div.grid'), foot = h('div.nfoot'), pills = filterPills(filters, changed);
  const el = h('div.page.stop', null, vscroll(h('div.nbody', null, [head, pills.el, grid, foot])));
  const view = { el, first: () => grid.querySelector('.f') || pills.first, grid, foot,
    // The first poster once there is one, the filters until then.
    filled() { if (!pills.touched && view.layer && view.layer === topLayer()) viewFirst(view.layer); } };
  return view;
}

/* ---------- Home's shelves (Home.kt), and one of them whole, in any of four orders (Pages.kt's CatalogScreen) ---------- */
// { key, title, url, and of a list of Cinemeta's own its type and genre }. With genres picked, theirs are the only genre
// rows: trending, the popular series and the addons' and servers' lists stay.
function homeShelves(genres) {
  const shelf = (title, type, genre) => ({ key: 'shelf:' + type + ':' + (genre || ''), title, type, genre, url: shelfUrl(type, genre) });
  if (kidsOn()) return KIDS_SHELVES.map(x => shelf(x[0], x[1], x[2]));
  return genres.map(g => shelf(g, g === ANIME_GENRE ? 'series' : 'movie', g)).concat(serverShelves(), addonShelves(),
    SHELVES.filter(x => !genres.length || !x[2]).map(x => x[0] === 'Trending Movies' ? { key: 'shelf:movie:', title: x[0], url: TRENDING } : shelf(x[0], x[1], x[2])));
}
function shelfPage(sh) {
  let order = 'popular', asked = 0;
  const grid = h('div.grid'), orders = options(Object.keys(TITLE_ORDERS), order, k => TITLE_ORDERS[k], k => { order = k; paint(); });
  orders.style.margin = '18rem 0 20rem';
  function paint() {
    const n = ++asked;
    grid._feed = null;
    swap(grid, spinner(36));
    // Top rated is the genre's real best, not its fifty most popular in another order. An addon's list, or the week's trending, is only itself.
    (order === 'rated' && sh.type ? topRated(sh.type, sh.genre, true) : catalog(sh.url)).catch(() => []).then(l => {
      if (n !== asked) return;
      l = unwatched(l);
      if (l.length) feedGrid(grid, orderTitles(l, order), m => posterCard(m, { sub: kindYear(m) }));
      else swap(grid, h('div.note', { text: 'Nothing on this shelf right now.' }));
    });
  }
  paint();
  return { el: h('div.page.stop', null, vscroll(h('div.nbody', null, [h('div.t-display', { text: sh.title }), orders, grid]))), first: () => orders._last };
}

/* ---------- The calendar (CalendarPage.kt): a month at a time, what comes out on each day of what this profile follows ---------- */
const CALENDAR_MONTHS = 12;
// Six weeks on the left, their days with something out to be picked; on the right the month's dates, or the picked day's.
function calendarPage() {
  const today = dayOf(Date.now()), start = today.slice(0, 7), loc = languageTag();
  // Where the week starts on a Sunday; elsewhere it is a Monday.
  const firstDay = /-(US|CA|MX|BR|IN|JP|KR|TW|HK|IL|ZA|PH|SA|TH)$/i.test(navigator.language || '') ? 0 : 1;
  const said = (day, how) => { try { return new Date(day + 'T00:00:00Z').toLocaleDateString(loc, Object.assign({ timeZone: 'UTC' }, how)); } catch (e) { return day; } };
  let at = 0, picked = null, all = null;
  const name = h('div.t-title.bold.calname'), grid = h('div.calgrid'), side = h('div');
  const step = (n, label, pic) => { const b = h('button.f.fx.calstep', { 'aria-label': tr(label), onclick: () => { if (at + n < 0 || at + n >= CALENDAR_MONTHS) return; at += n; picked = null; paint(); } }, icon(pic, 20)); return b; };
  const back = step(-1, 'Previous month', 'arrow-left'), on = step(1, 'Next month', 'arrow-right');
  const month = () => monthAfter(start, at);
  function paint() {
    const m = month();
    name.textContent = said(m + '-01', { month: 'long', year: 'numeric' });
    back.classList.toggle('faint', at === 0);
    on.classList.toggle('faint', at === CALENDAR_MONTHS - 1);
    const by = {}, days = monthPage(m, firstDay);
    (all || []).forEach(c => { (by[c.date] = by[c.date] || []).push(c); });
    swap(grid, days.slice(0, 7).map(d => h('div.calweek', { text: said(d, { weekday: 'short' }) })).concat(days.map(d => {
      const here = by[d] || [], no = h('div.calno' + (d === today ? '.now' : ''), { text: String(Number(d.slice(8))) });
      if (d.slice(0, 7) !== m) return h('div.calday.other', null, no);
      if (!here.length) return h('div.calday' + (d < today ? '.past' : ''), null, no);
      const titles = here.map(c => c.meta.id).filter((id, i, l) => l.indexOf(id) === i).length;
      const b = h('button.f.fx.ring.calday.art' + (d < today ? '.past' : ''), { bg: posterOf(here[0].meta), onclick: () => {
        picked = picked === d ? null : d;
        Array.prototype.forEach.call(grid.children, x => x.classList.toggle('on', x._day === picked && !!picked));
        list();
      } }, [h('div.calfade'), no, titles > 1 ? h('div.calmore', { text: String(titles) }) : null]);
      b._day = d;
      return b;
    })));
    list();
  }
  function list() {
    const m = month(), of = (all || []).filter(c => picked ? c.date === picked : c.date.slice(0, 7) === m && c.date >= today);
    slideTo(side.parentNode, 'y', 0);
    if (!all) return swap(side, spinner(36));
    if (!of.length) return swap(side, h('div.note', { text: all.length ? 'Nothing more out this month.' : 'Watch a series or save a film, and its coming dates show here.' }));
    swap(side, of.map((c, i) => h('button.f.fx.calrow', { onclick: () => openTitle(c.meta) }, [
      h('div.calpic.art', { bg: posterOf(c.meta) }),
      h('div.calwords', null, [
        h('div.t-meta.calwhen', { text: (!at && !picked && !i ? tr('Up next') + '  ·  ' : '') + tr(upcomingLabel(c.date)) }),
        h('div.t-label.one', { text: c.meta.name }), h('div.t-meta.one', { text: upcomingWhat(c) })])])));
  }
  const el = h('div.page.stop', null, [
    h('div.calleft', null, [h('div.row', null, [back, name, on]), grid]),
    h('div.calright', null, vscroll(side))]);
  paint();
  const view = { el, first: () => side.querySelector('.f') || on };
  followedMetas().then(ms => { all = datesOf(ms, start + '-01', dayOf(Date.parse(monthAfter(start, CALENDAR_MONTHS) + '-01T00:00:00Z') - 864e5)); }, () => { all = []; }).then(() => {
    const waiting = document.activeElement === on || !el.contains(document.activeElement);
    paint();
    if (waiting && view.layer && view.layer === topLayer()) viewFirst(view.layer);
  });
  return view;
}

// What each studio's page has loaded this run, by studio and filters: opened again, it is all there at once.
const studioLists = {};
// Everything a studio made or a network shows, best known first.
function openStudio(studio) {
  let kind = studio.network ? 'tv' : 'movie', picked = null, decade = null, least = null, cur, asking = null, failed = false;
  // One films have and series don't is off while series show.
  const genre = () => studioGenres(kind).indexOf(picked) >= 0 ? picked : null;
  const filters = [
    { title: 'Genre', none: 'Any genre', choices: () => pairs(studioGenres(kind), g => g), now: genre, pick: v => { picked = v; } },
    { title: 'Year', none: 'Any year', choices: () => DECADES, now: () => decade, pick: v => { decade = v; } },
    // TMDB's score, as that is what it can narrow by: the cards' own come one at a time, after.
    { title: 'Top rated', none: 'Any rating', choices: () => pairs([6, 7, 8], v => 'TMDB ' + v + '+'), now: () => least, pick: v => { least = v; } }
  ];
  // A network has series alone.
  if (!studio.network) filters.unshift({ title: 'Films & series', none: null, choices: () => FILMS_SERIES, now: () => kind, pick: v => { kind = v; } });
  const view = narrowedPage(h('div.nhead', null, [studioPlate(studio, 'big'), h('div.t-display.one', { text: studio.name })]), filters, show), grid = view.grid;
  function show() {
    const slot = [studio.network, studio.id, kind, genre(), decade, least].join(':');
    cur = studioLists[slot] || (studioLists[slot] = { cards: [], page: 0, ended: false });
    failed = false;
    const at = cur;
    feedGrid(grid, at.cards, tmdbPoster);
    const build = grid._feed;
    grid._feed = cell => {
      build(cell);
      if (Array.prototype.indexOf.call(grid.children, cell) >= at.cards.length - GRID_AHEAD) more();
    };
    paintFoot();
    if (at.cards.length) grid._feed(grid.firstChild); else more();
  }
  function more() {
    const at = cur, n = at.page + 1, k = kind;
    if (asking === at || at.ended || failed) return;
    asking = at;
    tmdb(studioQuery(studio, k, n, genre(), decade, least)).then(j => {
      if (at.page !== n - 1) return;
      const next = (j.results || []).filter(o => !o.adult).map(o => tmdbCard(o, k)).filter(Boolean);
      if (next.length) at.page = n; else at.ended = true;
      next.forEach(c => { if (!at.cards.some(x => x.tmdb === c.tmdb)) at.cards.push(c); });
    }, () => { if (at === cur) failed = true; }).then(() => {
      if (asking === at) asking = null;
      if (at !== cur) return;
      paintFoot();
      if (grid.firstChild) grid._feed(focusedCell(grid) || grid.firstChild);
      else if (at.cards.length) { show(); view.filled(); }
    });
  }
  function paintFoot() {
    swap(view.foot, failed ? [h('div.note', { text: 'TMDB can’t be reached. Check the connection and try again.' }), tvButton('Try again', () => {
      failed = false;
      TV.focus(grid.lastChild ? grid.lastChild.querySelector('.f') : view.first()); // before this button goes
      paintFoot();
      more();
    })] : !cur.ended ? spinner(32) : cur.cards.length ? null : h('div.note', { text: 'Nothing here.' }));
  }
  show();
  openPage(view);
}

// A genre's films and series, most watched first, narrowed by kind, years and IMDb score.
function openGenre(genre) {
  let kind = null, decade = null, least = null, all = null, shown = [];
  const view = narrowedPage(h('div.t-display', { text: genre }), [
    { title: 'Films & series', none: 'Films & series', choices: () => FILMS_SERIES, now: () => kind, pick: v => { kind = v; } },
    { title: 'Year', none: 'Any year', choices: () => DECADES, now: () => decade, pick: v => { decade = v; } },
    { title: 'Top rated', none: 'Any rating', choices: () => pairs([6, 7, 8, 9], v => 'IMDb ' + v + '+'), now: () => least, pick: v => { least = v; } }
  ], paint), grid = view.grid;
  function paint() {
    const on = shown[Array.prototype.indexOf.call(grid.children, focusedCell(grid))];
    shown = (all || []).filter(m => (!kind || (m.type === 'series') === (kind === 'tv')) && pressFits(m, least, decade));
    const at = on ? Math.max(0, shown.findIndex(m => m.id === on.id)) : 0;
    feedGrid(grid, shown, m => posterCard(m, { sub: kindYear(m) }), at + GRID_AHEAD);
    swap(view.foot, !all ? spinner(36) : shown.length ? null : h('div.note', { text: all.length ? 'Nothing matches the filters' : 'Nothing here.' }));
    if (on && grid.children[at]) TV.focus(grid.children[at].querySelector('.f')); else if (shown.length) view.filled();
  }
  const urls = ['movie', 'series'].map(t => shelfUrl(t, genre)), known = urls.map(u => peekCatalog(u) || []);
  if (known[0].length || known[1].length) all = filmsAndSeries(known[0], known[1]);
  paint();
  openPage(view);
  Promise.all(urls.map(u => catalog(u).catch(() => []))).then(l => {
    const fresh = filmsAndSeries(l[0], l[1]), ids = x => x.map(m => m.id).join();
    if (all && (!fresh.length || ids(fresh) === ids(all))) return;
    all = fresh;
    paint();
  });
}
