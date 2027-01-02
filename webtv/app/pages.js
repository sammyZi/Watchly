// The pages: Home, a chart's full list, a title, Search, Library, Notifications and Settings —
// laid out as the Android TV app lays them out (Home.kt, Detail.kt, Pages.kt, Notifications.kt).
'use strict';

/* ---------- Cards ---------- */
// 16:9 art with the name set over a fade, the way Netflix's boxart reads.
function landscapeCard(m, o) {
  o = o || {};
  return h('button.f.fx.ring.lcard.art', { bg: cardArt(o.art || wideOf(m)), onclick: o.onClick || (() => openTitle(m)), onfocus: o.onFocus, 'data-first': o.first }, [
    imdbMark(o.noRating ? null : m.imdbRating),
    h('div.scrim-bottom'),
    h('div.words', null, [
      h('div.name.one', { text: o.name || m.name }),
      o.stamp ? h('div.stamp.one', { text: o.stamp }) : null,
      o.progress != null ? progressLine(o.progress) : null
    ]),
    o.rank ? h('div.rank', { text: String(o.rank) }) : null,
    o.badge ? h('div.arttag', { text: o.badge }) : null
  ]);
}
// o.card: what TMDB knows it by, where its IMDb id is still to be asked for.
function posterCard(m, o) {
  o = o || {};
  const face = h('button.f.fx.ring.poster.art', { bg: posterOf(m), onclick: o.onClick || (() => openTitle(m)), 'data-first': o.first }, imdbMark(m.imdbRating));
  if (!m.imdbRating) scoreLater(face, m, o.card);
  return h('div.pcard', null, [
    face,
    h('div.name.one', { text: m.name }),
    o.sub ? h('div.sub.one', { text: o.sub }) : null
  ]);
}
function kindYear(m) { return [m.type === 'series' ? 'Series' : 'Film', String(m.releaseInfo || m.year || '').slice(0, 4)].filter(Boolean).join('  ·  '); }
// One release: what it is, how big, and how well it will stream — in words, not a seed count.
function sourceRow(hit, onClick, o) {
  o = o || {};
  const g = health(hit.seeders);
  const right = hit.external ? ['Opens app', 'muted'] : hit.direct ? ['Direct', 'good'] : g;
  const meta = [hit.type === 'series' || hit.scope !== 'Episode' ? hit.scope : null, hit.size ? bytes(hit.size) : null,
    !hit.direct && !hit.external ? hit.seeders + ' seeds' : null, hit.addon || null].filter(Boolean).join('   ·   ');
  // A pack's size is many episodes; only a single file's size over the runtime is a bitrate.
  const mbps = o.runtime > 0 && hit.size > 0 && hit.scope === 'Episode' ? hit.size * 8 / o.runtime / 1e6 : 0;
  const slow = choppy(hit.release);
  const rt = h('div.rt');
  // Cached on TorBox: it plays from TorBox's servers, so the swarm's health says nothing.
  const paintRt = () => {
    const instant = torboxInstant(hit);
    swap(rt, [h('div.' + (instant ? 'good' : right[1]), { text: instant ? 'Instant' : right[0] }), instant ? h('div.sub', { text: 'TorBox' }) : null,
      o.playing ? h('div.sub', { text: 'Playing' }) : null,
      mbps >= 40 ? h('div.' + (mbps >= 80 ? 'danger' : 'warn'), { text: 'Needs ' + Math.floor(mbps) + ' Mb/s' }) : null,
      slow ? h('div.danger', { text: 'Choppy here (' + slow + ')' }) : null]);
  };
  paintRt();
  if (!hit.direct && !hit.external) torboxCheck(hit.id, paintRt);
  return h('button.f.fx.source', { onclick: onClick, 'data-first': o.first }, [
    hit.quality ? h('div.q', { text: hit.quality }) : null,
    h('div.mid', null, [h('div.nm', { text: hit.name }), h('div.mt', { text: meta })]),
    rt
  ]);
}

/* ---------- Home: the billboard over rows of landscape cards ---------- */
// The billboard's picture, over the one before it.
function turnArt(art, m) {
  const pic = h('div.pic.fade', { bg: wideOf(m) });
  art.appendChild(pic);
  while (art.children.length > 2) art.removeChild(art.firstChild);
  // Covered once the new one has faded in: a full picture is 8 MB of a TV's memory.
  setTimeout(() => { while (pic.previousSibling) art.removeChild(pic.previousSibling); }, 700);
}
function homePage() {
  const s = settings();
  const kids = kidsOn();
  const art = h('div.bbart.heroscrims');
  const words = h('div.bbwords');
  const list = h('div.in');
  const rowsBox = h('div.homerows', null, list);
  const el = h('div.home', null, [h('div.billboard', null, [art, words]), rowsBox]);
  let hero = null, heroTimer, heroWant = null;
  function setHero(m, now) {
    if (!m || (hero && hero.id === m.id)) return;
    heroWant = m;
    clearTimeout(heroTimer);
    heroTimer = setTimeout(() => {
      hero = m;
      turnArt(art, m);
      const paint = w => swap(words, [titleMark(m, 86, 380, 't-hero'), facts(w, '.gap14'), w.description ? h('div.t-body.plot.clamp3', { text: w.description }) : null]);
      paint(m);
      words.classList.remove('rise'); void words.offsetWidth; words.classList.add('rise');
      // A resume entry or a synced item carries no plot, year or rating: the title's own meta fills them in.
      if (!m.description && isImdb(m.id)) getMeta(m.type === 'series' ? 'series' : 'movie', m.id.split(':')[0]).then(full => { if (hero === m && full) paint(full); }).catch(() => {});
    }, now ? 0 : 160);
  }
  const rows = [];
  function rail(key, name, heading, fill) { rows.push({ key, name, heading, fill }); }

  // Home.kt: 8 started here, then 8 left part-way on another app or device.
  let cw, paused, resumeBox = null, resumeShown = '';
  function leftOff() {
    cw = continueWatching().slice(0, 8);
    // AniList's next episodes come after the apps': they carry no picture of their own.
    paused = kidsOnly(syncedPaused().concat(AniList.lib.upNext.filter(u => !syncedPaused().some(p => p.id === u.id))))
      .filter(p => !latestPerTitle().some(e => e.id === p.id && !(finishedSince(e) && p.mtime > e.at))).slice(0, 8); // gone on with there
    return cw.map(e => e.videoId + '@' + e.t).concat(paused.map(p => p.id)).join();
  }
  leftOff();
  // Always one of the rows, though it hides while empty: it is there to place in Edit Home, and to fill after the first film.
  rail('resume', 'Continue Watching', 'Continue Watching', (into) => {
    resumeBox = into;
    resumeShown = leftOff();
    cw.forEach(e => into.appendChild(landscapeCard(e, {
      art: e.background || wideOf(e), stamp: resumeStamp(e), progress: e.t / e.d, noRating: true,
      name: e.season != null ? e.name : e.name, onClick: () => resumeEntry(e), onFocus: () => setHero(e)
    })));
    paused.forEach(p => into.appendChild(landscapeCard(p, {
      noRating: true, progress: p.progress / 100, onFocus: () => setHero(p),
      stamp: p.upNext ? 'Up next  ·  ' + epCode(p.ep.season, p.ep.episode) : [p.ep ? epCode(p.ep.season, p.ep.episode) : null, Math.round(p.progress) + '%'].filter(Boolean).join('  ·  ')
    })));
  });
  const seeAll = open => h('button.f.fx.ring.seeall', { onclick: open }, [icon('list', 24), h('div.t-label', { text: 'See all' })]);
  // Followed series with episodes out since their page was last opened; opened, each goes from the row.
  let fresh = [], freshBox = null;
  const freshCard = f => landscapeCard(f.meta, { noRating: true, badge: 'NEW', stamp: f.count === 1 ? '1 new episode' : f.count + ' new episodes', onFocus: () => setHero(f.meta) });
  rail('fresh', 'New Episodes', 'New Episodes', into => newEpisodes().then(l => { freshBox = into; feedRow(into, fresh = l, freshCard); }));
  // Library.kt's Upcoming: the next episodes of followed series and saved films, the next 60 days.
  rail('upcoming', 'Upcoming', 'Upcoming', into => upcoming().then(list => {
    clear(into);
    list.forEach(c => into.appendChild(landscapeCard(c.meta, { noRating: true, stamp: tr(upcomingLabel(c.date)) + '  ·  ' + upcomingWhat(c), onFocus: () => setHero(c.meta) })));
    if (list.length) into.appendChild(seeAll(() => openPage(calendarPage())));
  }));
  const card = m => landscapeCard(m, { onFocus: () => setHero(m) });
  // My List and what is liked. For kids each waits for its titles' genres: what isn't a family one isn't shown, not on the billboard either.
  const saved = [['list', 'My List', shownList], ['liked', 'Liked', liked]].map(k => ({ key: k[0], name: k[1], of: k[2], shown: kids ? [] : k[2](), box: null }));
  saved.forEach(v => {
    if (v.of().length) rail(v.key, v.name, v.name, into => {
      v.box = into;
      if (!kids) return feedRow(into, v.shown, card);
      return kidsList(v.of()).then(l => { v.shown = l; feedRow(into, l, card); });
    });
  });
  const listed = saved[0].shown.concat(saved[1].shown);
  // What TMDB suggests for the titles this profile last played or saved: not for kids, whose rows are the family ones.
  const played = latestPerTitle().map(e => [e.id, e.type === 'series' ? 'series' : 'movie']);
  const seeds = played.concat(listed.map(m => [m.id, m.type === 'series' ? 'series' : 'movie'])).filter((s, i, a) => isImdb(s[0]) && a.findIndex(x => x[0] === s[0]) === i);
  // Nothing already played, watched or saved is a suggestion, nor a series watched only on an account.
  const known = {}, far = watchedEverywhere();
  played.concat(listed.map(m => [m.id])).forEach(s => { known[s[0]] = 1; });
  // A title shows once on Home (Home.kt): watched ones never, and what a row above showed, the shelves skip.
  // ponytail: claimed in the order rows finish, three at a time, not strictly top-down.
  const onHome = {};
  [far.films, far.episodes].forEach(l => Object.keys(l).forEach(id => { known[id] = onHome[id] = 1; }));
  latestPerTitle().forEach(e => { if (e.type !== 'series' && e.t / e.d >= WATCHED_AT) onHome[e.id] = 1; });
  const claim = (l, n) => l.filter(m => !onHome[m.id]).slice(0, n || 40).filter(m => (onHome[m.id] = 1));
  const you = !kids && KEY.TMDB_KEY && seeds.length ? forYou(seeds.slice(0, 4)) : null;
  if (you) rail('picks', 'Picked for you', 'Picked for you', into => you.then(y => {
    clear(into);
    y.picks.filter(p => !known[p[0].id] && !onHome[p[0].id]).slice(0, 15).forEach(p => { onHome[p[0].id] = 1; into.appendChild(landscapeCard(p[0], { stamp: 'Because you watched ' + p[1], onFocus: () => setHero(p[0]) })); });
  }));
  if (!kids) {
    const word = { movie: 'movies', series: 'series' };
    ['movie', 'series'].forEach(type => {
      const heading = s.genres.length ? 'Top IMDb ' + word[type] + ' in your genres' : 'Top ' + word[type] + ' on IMDb';
      rail('chart:' + type, heading, heading, into => {
        const genres = s.genres.length ? s.genres : [''];
        // The whole list where some may be left out, for fifteen all the same.
        return Promise.all(genres.map(g => topRated(type, g || null, s.hideWatched).then(unwatched))).then(lists => {
          const seen = {};
          const out = [];
          for (let i = 0; i < 15; i++) lists.forEach(l => { const m = l[i]; if (m && !seen[m.id]) { seen[m.id] = 1; out.push(m); } });
          clear(into);
          out.sort((a, b) => Number(b.imdbRating) - Number(a.imdbRating)).slice(0, 15).forEach((m, i) => { onHome[m.id] = 1; into.appendChild(landscapeCard(m, { rank: i + 1, onFocus: () => setHero(m) })); });
          into.appendChild(seeAll(() => openPage(topPage(type, heading))));
        });
      });
    });
  }
  // One switch for them all: which titles they name changes with every film played.
  if (you) rail('because', 'Because you watched…', 'Because you watched…', into => you.then(y => {
    const row = into.closest('.trow');
    const rails = y.rails.map(r => [r[0], claim(r[1].filter(m => !known[m.id]))]).filter(r => r[1].length >= 3);
    let last = row;
    clear(into);
    rails.forEach((r, i) => {
      const target = i ? h('div.in') : into;
      if (!i) row.firstChild.textContent = tr('Because you watched ' + r[0]);
      else { const nr = h('div.trow', { 'data-row': '1' }, [h('div.rowh.t-title.bold', { text: 'Because you watched ' + r[0] }), h('div.track.tall', null, target)]); last.parentNode.insertBefore(nr, last.nextSibling); last = nr; }
      feedRow(target, r[1], card);
    });
  }));
  // Shelves inferred from what has been watched, when no genres were chosen to lead.
  if (!kids && !s.genres.length && played.length) rail('watchedGenres', 'Because you watched (genres)', 'Because you watched…', into => watchedGenres(played.slice(0, 30)).then(gs => {
    const row = into.closest('.trow');
    let last = row;
    return Promise.all(gs.map((g, i) => {
      const target = i ? h('div.in') : into;
      const heading = (i ? 'More ' : 'Because you watched ') + g[0].toLowerCase();
      if (!i) row.firstChild.textContent = tr(heading);
      else { const r = h('div.trow', { 'data-row': '1' }, [h('div.rowh.t-title.bold', { text: heading }), h('div.track.tall', null, target)]); last.parentNode.insertBefore(r, last.nextSibling); last = r; }
      return catalog(shelfUrl(g[1], g[0])).then(list => { feedRow(target, claim(list.filter(m => !known[m.id])), card); }, () => {});
    }));
  }));
  const shelves = homeShelves(s.genres);
  // A shelf's cards, and after its last the way to all of it.
  const ALL = {}, whole = l => l.length ? l.concat(ALL) : l;
  const taken = {}, follow = [];
  shelves.forEach(sh => {
    if (taken[sh.key]) return;
    taken[sh.key] = 1;
    rail(sh.key, sh.title, sh.title, into => {
      const known = peekCatalog(sh.url);
      let shown = [], asked = 0, from = '';
      const ids = l => l.map(x => x.id).join(), cell = m => m === ALL ? seeAll(() => openPage(shelfPage(sh))) : card(m);
      const fill = metas => { from = ids(metas); shown = claim(metas); feedRow(into, whole(shown), cell); if (!heroWant && shown[0]) setHero(shown[0], true); };
      const ask = () => { const p = catalog(sh.url); asked = Date.now(); return p; };
      if (known && known.length) fill(known);
      // A row follows what is new, not only at the next start: an addon's or a media server's all day, the others once a day.
      const turn = m => {
        if (!m.length || ids(m) === from) return;
        const was = shown;
        from = ids(m);
        was.forEach(x => { delete onHome[x.id]; });
        shown = claim(m);
        if (ids(shown) !== ids(was)) refill(into, was, shown, at => feed(into, whole(shown), cell, Math.max(ROW_FIRST, at + 1), ROW_AHEAD));
      };
      follow.push(() => { if (Date.now() - asked >= RENEW) ask().then(turn, () => {}); });
      return ask().then(m => { if (!shown.length) fill(m); else if (/^(addon|server):/.test(sh.key)) turn(m); });
    });
  });

  // Search's two rows, for who wants them here too: off until switched on in Edit Home. TMDB knows whose is whose, so not without it.
  // Right under the row the remote starts on, Continue Watching mostly: a row over that one is scrolled off, unseen.
  if (!kids && KEY.TMDB_KEY) {
    const own = [['networks', 'Networks'], ['studios', 'Studios']].map(t => ({ key: t[0], name: t[1], heading: t[1],
      fill: into => swap(into, STUDIOS.filter(x => x.network === (t[0] === 'networks')).map(studioCard)) }));
    const at = rows.findIndex(r => r.key === 'resume' ? cw.length + paused.length > 0 : /^(list$|liked$|picks$|chart:|shelf:)/.test(r.key));
    rows.splice.apply(rows, [at + 1, 0].concat(own));
  }

  const byKey = {};
  rows.forEach(r => { byKey[r.key] = r; });
  const order = arrangeRows(rows.map(r => r.key), s.homeOrder);
  const shown = order.filter(k => !hidesRow(s.homeHidden, k));
  const jobs = [], rowEls = [];
  shown.forEach(k => {
    const r = byKey[k];
    const into = h('div.in');
    for (let i = 0; i < 5; i++) into.appendChild(h('div.placeholder'));
    const row = h('div.trow', { 'data-row': '1' }, [h('div.rowh.t-title.bold', { text: r.heading }), h('div.track.tall', null, into)]);
    list.appendChild(row);
    rowEls.push(row);
    const none = () => { row.style.display = 'none'; reach++; };
    jobs.push(() => {
      if (r.key === 'resume' || r.key === 'list') clear(into);
      return Promise.resolve(r.fill(into)).then(() => { if (!into.querySelector('.f')) none(); refocus(view); }, none);
    });
  });
  // At the end of the rows, so it waits for them: with some still empty, Down would land on it over their heads.
  const edit = h('div', { style: 'padding: 6rem 0 0 var(--gutter);display:none' }, tvButton('Edit Home', () => editHome(), { icon: 'settings-2' }));
  list.appendChild(edit);
  // Top-down, a few at a time — a 2 GB television and a burst of parallel fetches do not mix — and only as far as a few
  // rows past the one in focus: two dozen rows were fetched and built for the two in sight.
  const ROWS_AHEAD = 4;
  let next = 0, running = 0, reach = ROWS_AHEAD;
  function pump() {
    while (running < 3 && next < jobs.length && next <= reach) {
      running++;
      const done = () => {
        running--;
        // A row above that came in late, or came to nothing, moves the one in focus: kept in its place.
        if (rowsBox.contains(document.activeElement)) TV.reveal(document.activeElement);
        pump();
      };
      Promise.resolve(jobs[next++]()).then(done, done);
    }
    if (next >= jobs.length && !running) edit.style.display = '';
  }
  pump();
  rowsBox._reach = row => {
    while (row && rowEls.indexOf(row) < 0) row = row.previousElementSibling; // one put in under its own ("Because you watched…")
    const to = row ? rowEls.indexOf(row) + ROWS_AHEAD : jobs.length;
    if (to > reach) { reach = to; setTimeout(pump, 50); } // the step is drawn before the next rows are built
  };
  if (!online) el.appendChild(h('div.offline', { text: 'You’re offline — showing what was saved' }));
  // As on the TV, where focus starts on the first Continue Watching card: its title leads, wherever it was left.
  const lead = cw[0] || paused[0] || listed[0];
  if (lead) setHero(lead, true);

  // OK picks a row up, Up and Down carry it, OK puts it down; with a pointer, a second row clicked is where it goes. Home
  // is built again once, as the panel closes: it was at every step, the panel closed with it, back at the top each time.
  function editHome() {
    const lines = {};
    let ord = order.slice(), held = null, changed = false;
    const l = sheet('Edit Home', [], undefined, () => {}, { onDismiss() { if (changed) refreshTab(); } });
    const inn = l.root.querySelector('.in');
    l.root.insertBefore(h('div.t-meta.muted', { text: 'Press OK on a row to pick it up, move it with up and down, then press OK again.', style: 'margin:-8rem 0 16rem;flex:none' }), l.root.lastChild);
    function hold(k) {
      if (held) { lines[held].classList.remove('held'); clear(lines[held].querySelector('.chk')); }
      held = k;
      if (k) { lines[k].classList.add('held'); swap(lines[k].querySelector('.chk'), [icon('chevron-up', 14), icon('chevron-down', 14)]); }
    }
    function place(to) {
      if (to < 0 || to >= ord.length) return;
      const from = ord.indexOf(held);
      ord.splice(from, 1);
      ord.splice(to, 0, held);
      // One step: the neighbour goes round the row in hand, which keeps the focus.
      const line = lines[held];
      if (to === from - 1) inn.insertBefore(line.previousSibling, line.nextSibling);
      else if (to === from + 1) inn.insertBefore(line.nextSibling, line);
      else inn.insertBefore(line, to + 1 < ord.length ? lines[ord[to + 1]] : inn.lastChild);
      changed = true;
      setSettings({ homeOrder: ord });
      TV.focus(line.firstChild);
    }
    function onOff(k, b) {
      const off = hidesRow(settings().homeHidden, k);
      lines[k].classList.toggle('off', off);
      swap(b, h('span', { text: off ? 'Off' : 'On' }));
    }
    swap(inn, order.map(k => {
      const b = h('button.f.fx.chip', { onclick: () => {
        const hid = settings().homeHidden;
        changed = true;
        setSettings({ homeHidden: hid.indexOf(k) >= 0 ? hid.filter(x => x !== k) : hid.concat([k]) });
        onOff(k, b);
      } });
      lines[k] = h('div.erow', null, [h('button.f.fx.opt', { onclick: () => {
        if (held && held !== k) { place(ord.indexOf(k)); hold(null); } else hold(held ? null : k);
      } }, [h('div.chk'), h('div.tx', null, h('div.lbl.clamp2', { text: byKey[k].name }))]), b]);
      onOff(k, b);
      return lines[k];
    }).concat([h('button.f.fx.opt', { onclick: () => { setSettings({ homeOrder: [], homeHidden: [] }); refreshTab(); } },
      [h('div.chk', null, icon('rotate-ccw', 18)), h('div.tx', null, h('div.lbl', { text: 'Reset Home to default' }))])]));
    l.onKey = key => {
      if (!held || key === 'ok') return false;
      if (key === 'up' || key === 'down') place(ord.indexOf(held) + (key === 'up' ? -1 : 1));
      else if (key === 'back') hold(null);
      return true;
    };
    focusFirst(l);
  }
  // A row filled again, [to] its titles now. Focus in it stays on the same title's card, wherever that is, or else on the first.
  function refill(box, was, to, fill) {
    const had = box.contains(document.activeElement), on = had && was[Array.prototype.indexOf.call(box.children, document.activeElement)];
    const at = on ? to.findIndex(x => x.id === on.id) : 0;
    clear(box);
    slideTo(box, 'x', 0);
    fill(at);
    const first = box.querySelector('.f');
    box.closest('.trow').style.display = first ? '' : 'none';
    if (had) { if (first) TV.focus(box.children[at] || first); else viewFirst(view.layer); }
    else if (rowsBox.contains(document.activeElement)) TV.reveal(document.activeElement);
  }
  // Back on Home, from a film or a page over it: what was just watched is in Continue Watching, or gone from it and My List.
  function onShow() {
    const left = cw.concat(paused), ids = l => l.map(m => m.id).join();
    const relist = (v, l) => {
      const list = v.shown;
      v.shown = l;
      if (v.box && ids(l) !== ids(list)) refill(v.box, list, l, at => feed(v.box, l, card, Math.max(ROW_FIRST, at + 1), ROW_AHEAD));
    };
    if (resumeBox && leftOff() !== resumeShown) refill(resumeBox, left, cw.concat(paused), () => byKey.resume.fill(resumeBox));
    saved.forEach(v => { if (kids) kidsList(v.of()).then(l => relist(v, l)); else relist(v, v.of()); });
    const counts = airedCounts(), metas = l => l.map(f => f.meta), still = fresh.filter(f => !(counts[f.meta.id] >= f.aired));
    if (still.length !== fresh.length) {
      const was = fresh;
      fresh = still;
      refill(freshBox, metas(was), metas(still), at => feed(freshBox, still, freshCard, Math.max(ROW_FIRST, at + 1), ROW_AHEAD));
    }
    follow.forEach(f => f());
  }
  const view = { el, first: () => list.querySelector('.lcard, .seeall'), waits: true, onShow, edit: editHome };
  return view;
}

// A chart's whole list, as posters.
// TopScreen.kt: films or series, a lowest rating, a genre — "Your genres" being all the profile picked.
function topPage(type, heading) {
  const s = settings();
  let kind = type, least = 0, genre = s.genres.length ? '*' : '';
  const grid = h('div.grid'), filters = h('div', { style: 'display:flex;flex-direction:column;gap:12rem;margin-bottom:24rem' });
  const page = h('div.page.stop', null, vscroll(h('div.pagebody', null, [h('div.t-display', { text: 'Top on IMDb', style: 'margin-bottom:18rem' }), filters, grid])));
  const genres = options((s.genres.length ? ['*'] : []).concat([''], GENRES), genre, v => v === '*' ? 'Your genres' : v || 'All genres', v => { genre = v; paint(); });
  genres.classList.add('chips');
  swap(filters, [
    options(['movie', 'series'], kind, v => v === 'movie' ? 'Films' : 'Series', v => { kind = v; paint(); }),
    options([0, 7, 8, 9], least, v => v ? 'IMDb ' + v + '+' : 'Any rating', v => { least = v; paint(); }),
    genres
  ]);
  let asked = 0;
  function paint() {
    const n = ++asked;
    swap(grid, spinner(40));
    Promise.all((genre === '*' ? s.genres : [genre]).map(g => topRated(kind, g || null, true))).then(lists => {
      if (n !== asked) return;
      const seen = {};
      const out = unwatched([].concat.apply([], lists)).filter(m => !seen[m.id] && (seen[m.id] = 1) && Number(m.imdbRating) >= least).sort((a, b) => b.imdbRating - a.imdbRating);
      if (out.length) feedGrid(grid, out, (m, i) => posterCard(m, { sub: '#' + (i + 1) + '  ·  ' + kindYear(m) }));
      else { grid._feed = null; swap(grid, h('div.note', { text: 'Nothing that high here.' })); }
      refocus(view);
    });
  }
  const view = { el: page };
  paint();
  return view;
}

// PressMe.kt: a title at random, its own picture filling the page. The four filters are one line of buttons, each with its list.
// Focus stays on the button under the words: OK again skips to another.
function pressPage() {
  const a = pressAsked, art = h('div.bbart.heroscrims'), words = h('div');
  const lists = {
    kind: ["Can't decide?", () => pairs(['movie', 'series', 'anime'], v => ({ movie: 'Films', series: 'Series', anime: 'Anime' })[v])],
    genres: ['Genre', () => pairs([''].concat(pressGenres(a.kind)), v => v || 'Any genre')],
    least: ['IMDb rating', () => pairs([0, 6, 7, 8, 9], v => v ? 'IMDb ' + v + '+' : 'Any rating')],
    decade: ['Year', () => pairs([null, 2020, 2010, 2000, 1990, 0], v => v == null ? 'Any year' : v ? v + 's' : 'Before 1990')]
  };
  const pills = Object.keys(lists).map(key => {
    const b = chip('', false, key === 'genres' ? pickGenres : () => sheet(lists[key][0], lists[key][1](), a[key], v => {
      a[key] = v;
      a.genres = a.genres.filter(g => pressGenres(a.kind).indexOf(g) >= 0);
      paintPills();
      press();
    }));
    b.appendChild(icon('chevron-down', 16));
    return { key, b };
  });
  // Several can be ticked: looked for once the list goes, not at every tick.
  function pickGenres() {
    const ticked = a.genres.length ? a.genres.slice() : [''], was = a.genres.join();
    sheet('Genre', lists.genres[1](), ticked, v => {
      const at = ticked.indexOf(v);
      if (!v) ticked.splice(0, ticked.length);
      else if (at >= 0) ticked.splice(at, 1);
      else ticked.push(v);
      if (ticked.length > 1 && !ticked[0]) ticked.shift();
      if (!ticked.length) ticked.push('');
      a.genres = ticked.filter(Boolean);
      paintPills();
    }, { many: true, onDismiss() { if (a.genres.join() !== was) press(); } });
  }
  // Red: a filter that leaves something out.
  function paintPills() {
    pills.forEach(p => {
      if (p.key === 'genres') {
        const n = a.genres.length;
        p.b.querySelector('span').textContent = tr(n > 1 ? a.genres[0] + ' +' + (n - 1) : a.genres[0] || 'Any genre');
        p.b.classList.toggle('on', n > 0);
        return;
      }
      const all = lists[p.key][1](), now = all.filter(o => o.value === a[p.key])[0];
      p.b.querySelector('span').textContent = tr(now.label);
      p.b.classList.toggle('on', p.key !== 'kind' && now !== all[0]);
    });
  }
  let busy = false, found = null;
  const button = tvButton('Press me', press, { icon: 'dices', primary: true }), open = tvButton('Details', () => openTitle(found));
  function show(r) {
    const m = found = r.found;
    button.lastChild.textContent = tr(m ? 'Skip' : 'Press me');
    open.style.display = m ? '' : 'none';
    if (m) turnArt(art, m); else clear(art);
    swap(words, m ? [titleMark(m, 86, 380, 't-hero'), facts(m, '.gap14'), m.description ? h('div.t-body.plot.clamp3', { text: m.description }) : null] : r.note ? h('div.note', { text: r.note }) : spinner(36));
    words.className = 'presswords'; void words.offsetWidth; words.className = 'presswords rise';
  }
  function press() {
    if (busy) return;
    busy = true;
    if (!found) show({});
    pressMe().catch(() => ({ note: 'Check the connection and try again.' })).then(r => { busy = false; show(r); });
  }
  paintPills();
  const el = h('div.page.stop', null, [art, h('div.pressbar', null, pills.map(p => p.b)), words, h('div.pressfoot', null, [button, open])]);
  press(); // pressed in the rail already: that press is answered
  return { el, first: () => button };
}

/* ---------- A title ---------- */
function siteIcon(domain) { return 'https://www.google.com/s2/favicons?sz=64&domain=' + domain; }
// One site's score with its logo; the viewers' own score apart from the critics', by popcorn or a few people.
function siteScore(r) {
  const corn = r.audience && r.domain === 'rottentomatoes.com';
  return h('div', null, [corn ? icon('popcorn', 16) : h('div.sitemark', { bg: siteIcon(r.domain) }), r.audience && !corn ? icon('users', 12) : null, h('span', { text: r.score })]);
}
// want: { ep, at } — a phone's "Play on TV" (remote.js): played once the page is up, as if Play was pressed on that episode.
function detailPage(preview, want) {
  const type = preview.type === 'series' || preview.type === 'tv' ? 'series' : preview.type || 'movie';
  const listIn = h('div.in');
  const foot = h('div.tintfoot');
  // The foot's gradient lies over the picture: one fade across the art and the bare colour beside it, no seam.
  // The card's small picture, here already, under the full one until that comes in — or if it never does.
  const wide = wideOf(preview), art = [wide, cardArt(wide)].filter(Boolean).map(x => 'url(' + JSON.stringify(x) + ')').join(',');
  const el = h('div.page.stop.detail', null, [h('div.bgart', art ? { style: 'background-image:' + art } : null), foot, vscroll(listIn)]);
  listIn.appendChild(h('div.dhead', null, [titleMark(preview, 110, 440), h('div.gap14', null, spinner(40))]));
  const page = { el, onShow: () => { if (page.repaint) page.repaint(); }, onClose: letCool };

  // From the copy kept here at once, and then with what is new since.
  const show = m => {
    if (!m.background && preview.background) m.background = preview.background;
    if (!m.imdbRating && preview.imdbRating) m.imdbRating = preview.imdbRating;
    markSeen(m);
    if (page.renew) return page.renew(m);
    build(m);
    refocus(page);
    if (settings().cinematic) cineWash(cardArt(wideOf(m)) || posterOf(m)).then(two => {
      if (!two || page.locked) return;
      el.insertBefore(two[0], el.firstChild);
      el.insertBefore(two[1], foot);
      el.classList.add('cine');
    });
    else if (settings().artTint) artTone(cardArt(wideOf(m)) || posterOf(m)).then(rgb => {
      if (!rgb || page.locked) return;
      const t = pageTones(rgb), top = 'rgb(' + t[0] + ')';
      el.style.setProperty('--page', top);
      el.style.setProperty('--page85', 'rgba(' + t[0] + ',.85)');
      el.style.backgroundColor = top;
      foot.style.background = 'linear-gradient(to bottom, rgba(' + t[0] + ',0), rgb(' + t[1] + '))';
      foot.style.opacity = 1;
    });
  };
  getMeta(type, preview.id, show).then(show, e => page.renew || swap(listIn, h('div.dhead', null, [titleMark(preview, 110, 440), h('div.note.gap14', { text: e.message })])));

  function build(m) {
    const series = m.type === 'series' && episodesOf(m).length > 0;
    let eps = episodesOf(m);
    let lang = '';
    let section = series ? 'episodes' : 'sources';
    let qual = null, addonPick = null, showAll = false, hitOrder = 'best';
    // picked: the episode chosen here, which Play is then for. wants: the one whose first source the remote goes on to.
    let hits = null, busy = false, forEp = null, soon = null, whole = null, picked = null, wants = null;
    // The seasons, specials last; a long-running anime a hundred at a time, by its episodes' numbers through the show.
    let through, numbers, groups;
    const split = () => { through = numberedThrough(m, eps); numbers = through ? absoluteNumbers(eps) : {}; groups = episodeGroups(eps, through); };
    split();
    const num = v => numbers[v.id] || v.episode, called = v => through ? tr('episode ' + num(v)) : epCode(v.season, v.episode);
    let group = 0; // the one on show
    const toGroup = v => { group = Math.max(0, groups.findIndex(g => g.indexOf(v) >= 0)); };
    const head = h('div.dhead', { 'data-pin': '999' });
    const tabsBlock = h('div.dsec', { 'data-pin': '24' });
    const srcBlock = h('div.dsec');
    swap(listIn, [head, tabsBlock, srcBlock]);
    // Below the header the tabs, seasons and episodes lie over the art: it dims there, so grey words stay readable.
    el.addEventListener('focusin', e => el.classList.toggle('low', !head.contains(e.target)));
    // What the parts below are painted again under: this page's focus, or with the player or a sheet over it, where it
    // goes back to. What is painted in its place takes it on (land); else it fell to Play.
    const covered = () => page.layer && topLayer() !== page.layer;
    function inFocus() { return covered() ? page.layer.last : document.activeElement; }
    function land(to) { if (to && covered()) page.layer.last = to; else TV.focus(to); }

    // What the big button plays; null for a film.
    const upNext = () => series ? picked || continueAt(m, eps) : null;
    function ctxFor(v) {
      return v ? { meta: m, videoId: v.id, season: v.season, episode: v.episode, epTitle: v.name || v.title || '', still: v.thumbnail }
        : { meta: m, videoId: m.id };
    }
    function resumeAt(v) { const at = leftOffAt(m, v); return at ? at.t : 0; }
    const bestHit = () => listedHits().filter(x => !x.external)[0] || null;
    // Resume goes on with the release it was left in, whose pieces may be on this TV still — unless a language was asked
    // for since. A link may have run out: that one is looked for again.
    function leftHit(ctx) {
      const e = ctx.start > 0 && !lang ? spotOf(ctx.videoId) : null;
      const hit = e && e.stream ? toHits([e.stream], m.type, { name: '' })[0] : null;
      return hit && !hit.direct && !hit.external ? hit : null;
    }
    function playBest(v, from) {
      const ctx = ctxFor(v);
      ctx.start = from;
      const left = leftHit(ctx);
      if (left) return playHit(ctx, left, forEp === ctx.videoId ? shownHits() : []);
      if (!hits || forEp !== ctx.videoId || (v && play.none)) loadSources(v); // a grey one looks once more
      waiting = busy;
      paintPlay();
      // A second after the first addon answers, not once the slowest has: pressed before any had, it said there were none.
      soon.then(() => bestHit() || !busy ? null : whole).then(() => {
        waiting = false;
        paintPlay();
        if (page.locked || forEp !== ctx.videoId || topLayer() !== page.layer) return; // gone elsewhere meanwhile
        const best = bestHit(), what = v ? epCode(v.season, v.episode) : m.name;
        if (best) return playHit(ctx, best, shownHits());
        toast(!hasStreams() ? NO_ADDONS
          : lang && !filtersHidAll ? 'No ' + what + ' in ' + langName(lang) + ' — change the language and try again.' : noSourcesFor(what));
      });
    }
    // Watch.kt's warm: what Play or Resume would open, made ready while its page is on show. The first sources reorder
    // as more land, so not each one in turn.
    let warmT = 0;
    function warm() {
      clearTimeout(warmT);
      warmT = setTimeout(() => {
        if (playing || page.locked || topLayer() !== page.layer) return;
        const v = upNext(), ctx = ctxFor(v);
        ctx.start = resumeAt(v);
        const hit = leftHit(ctx) || (forEp === ctx.videoId ? bestHit() : null);
        if (hit) keepWarm(ctx, hit);
      }, 400);
    }

    // Play as things stand, in place: the remote may be on it. [found]: what each episode looked for has, by its id.
    // Grey when nothing was found for it, and OK says so.
    const found = {};
    let play = null, waiting = false;
    function paintPlay() {
      const v = upNext(), ctx = ctxFor(v), left = leftOffAt(m, v), word = tr((left ? 'Resume' : 'Play') + (v ? ' ' + called(v) : '')) + (left ? '  ·  ' + tr(leftLabel(left.left)) : '');
      ctx.start = left ? left.t : 0;
      const has = (forEp === ctx.videoId ? !!bestHit() : (found[ctx.videoId] || []).some(x => !x.external && langMatch(x, lang))) || !!leftHit(ctx);
      play.none = !has && !!found[ctx.videoId];
      play.lastChild.textContent = play.none ? tr('No sources') : has || (series && !waiting) ? word : tr('Finding sources…');
      ['primary', 'ring'].forEach(c => play.classList.toggle(c, !play.none));
      play.classList.toggle('faint', play.none);
    }
    // Made once: painted again with the rest, the logo blinked.
    let studiosIn;
    const mark = markAndStudio(m, new Promise(ok => { studiosIn = ok; }));
    let story = null; // in the viewer's language
    const told = s => { if (s && s !== story) { story = s; paintHead(); } };
    tmdbPlot(m.id, m.type, told).then(told);

    // With MDBList connected every site's score, IMDb's among them; and an anime's line from AniList, for the season on show.
    let scores = [], ani = null, aniFor;
    siteRatings(m.id, m.type).then(l => { if (l.length && !page.locked) { scores = l; paintHead(); } });
    function askAni() {
      const season = series ? groups[group][0].season : null;
      if (season === aniFor || !(m.genres || m.genre || []).some(g => g === ANIME_GENRE || g === 'Animation')) return;
      aniFor = season;
      aniInfo(m.id, season).then(i => { if (aniFor === season && ani !== i && !page.locked) { ani = i; paintHead(); } });
    }

    // Nothing on this TV to ask for sources: the page says how to add some. Not to a kids profile, which can't.
    const noSources = () => !kidsOn() && !shownHits().length && !hasStreams();
    function paintHead() {
      askAni();
      const next = upNext(), vid = next ? next.id : m.id, at = resumeAt(next), bare = noSources();
      const done = ratioOf(vid) >= WATCHED_AT, watched = !series && done;
      const seen = watched && spotOf(m.id), when = seen && seen.t / seen.d >= WATCHED_AT && new Date(seen.at);
      const day = when ? when.getDate() + ' ' + when.toLocaleDateString(languageTag(), { month: 'short' }) + ' ' + when.getFullYear() : '';
      const cert = m.certification || m.certificate;
      const row = h('div.in'), buttons = h('div.track.tall.dbuttons', { 'data-row': '1' }, row), old = head.querySelector('.dbuttons');
      const put = (key, label, onClick, o) => { const b = tvButton(label, onClick, o); b._key = key; row.appendChild(b); return b; };
      play = put('play', 'Play', () => playBest(next, at), { icon: 'play', first: true });
      paintPlay();
      if (at) put('over', 'Start over', () => playBest(next, 0), { icon: 'rotate-ccw' });
      if (bare) put('addon', 'Add an addon', () => openPage(settingsPage('Addons')), { icon: 'puzzle', primary: true }).classList.add('whole');
      const listed = inList(m.id), trailer = trailerOf(m) || (tm && tm.trailer);
      put('list', listed ? 'In My List' : 'My List', () => { toggleList(m); paintHead(); }, { icon: listed ? 'check' : 'plus' });
      put('like', isLiked(m.id) ? 'Liked' : 'Like', () => { toggleLiked(m); paintHead(); }, { icon: 'heart' }).classList.toggle('lit', isLiked(m.id));
      if (trailer) put('trailer', 'Trailer', () => openTrailer(trailer), { icon: 'film' });
      // Watched here and on every account, or off them all. A series' is the episode Play is on, which then goes on to the next.
      put('seen', done ? 'Watched' : next ? 'Mark ' + called(next) + ' watched' : 'Mark watched', () => {
        setMarked(m, [vid], !done);
        marked();
      }, { icon: 'circle-check' }).classList.toggle('lit', done);
      put('lang', 'Language: ' + (lang ? langName(lang) : 'Any'), () => {
        sheet('Release language', [{ value: '', label: 'Any language' }].concat(LANGS.map(l => ({ value: l[0], label: l[1] }))), lang, v => { lang = v; paintHead(); paintSources(); });
      }, { icon: 'languages' }).classList.toggle('lit', !!lang);
      // The remote stays on its button, by what it is: others come in beside it.
      const on = inFocus(), held = on && head.contains(on), was = held && on._key ? on : old && old._last;
      const twin = (el, of) => of && Array.prototype.filter.call(el.children, b => b._key && b._key === of._key)[0];
      if (twin(row, was)) buttons._last = twin(row, was);
      const crew = m.director && m.director.length ? crewLine(series ? 'Creators' : 'Director', [].concat(m.director).slice(0, 2), !kidsOn() && tm ? tm.directors : []) : null;
      swap(head, [
        mark,
        scores.length ? h('div.scores', null, [m.imdbRating ? h('div', null, imdbBadge(m.imdbRating)) : null].concat(scores.map(siteScore))) : null,
        facts(scores.length ? Object.assign({}, m, { imdbRating: null }) : m, '.gap14'),
        ani ? h('div.row', { style: 'margin-top:8rem' }, [h('div.sitemark', { bg: siteIcon('anilist.co') }), h('div.t-meta.one', { text: aniLine(ani, !!aniTokens(), Date.now()) })]) : null,
        cert || watched ? h('div.row', { style: 'margin-top:12rem' }, [cert ? h('div.cert', { text: cert }) : null, watched ? h('div.watchedbadge', null, [h('div.dot', null, icon('check', 13)), 'Watched', day ? h('span.day', { text: '  ·  ' + day }) : null]) : null]) : null,
        // Shorter by the lines over it: the buttons under it were off the screen.
        story || m.description ? h('div.t-body.plot.' + (bare || (scores.length && ani) ? 'clamp2' : scores.length || ani ? 'clamp3' : 'clamp4'), { text: story || m.description }) : null
      ].concat(bare ? [
        // In the place of the people, or the buttons under it were off the screen. Names no addon, and points to none: which
        // one is the viewer's own choice.
        h('div.t-label.semi', { text: 'No sources added yet', style: 'margin-top:16rem' }),
        h('div.t-meta.muted.gap4', { text: 'Watchly is only a player and comes with no sources. Check the internet for a streaming addon you trust, then add its link here. Only watch what you have the right to watch.' })
      ] : [
        m.cast && m.cast.length ? h('div.people.one', null, [h('b', { text: 'Starring: ' }), m.cast.slice(0, 4).join(', ')]) : null,
        crew,
        m.awards && !scores.length && !ani ? h('div.people.one', null, [h('b', { text: 'Awards: ' }), m.awards]) : null
      ], [buttons]));
      if (held) land(mark.contains(on) ? on : twin(row, on) || (crew && twin(crew, on)) || play);
    }

    // TMDB's cast, makers and recommendations, and a film's collection: they come in after the page.
    let tm = null, order = null;
    const stills = {}, words = {}; // by season
    function paintTabs() {
      const tabs = [series ? ['episodes', 'Episodes'] : ['sources', 'Sources']];
      if (order) tabs.push(['collection', 'Collection']);
      if ((tm && tm.cast.length) || (m.cast || []).length) tabs.push(['cast', 'Cast']);
      if (!kidsOn()) {
        tabs.push(['similar', 'More like this']);
        if (tm && tm.reviews.length) tabs.push(['reviews', 'Reviews']);
        if (tm && tm.studios.length) tabs.push(['studios', series ? 'Network' : 'Studios']);
      }
      const row = h('div.tabs', { 'data-row': '1' });
      const on = inFocus(), was = on && tabsBlock.contains(on);
      tabs.forEach(t => {
        const b = h('button.f.fx.stab' + (t[0] === section ? '.on' : ''), {
          onfocus() { if (section !== t[0]) { section = t[0]; paintSection(); Array.prototype.forEach.call(row.children, c => c.classList.toggle('on', c === b)); } },
          onclick() {}
        }, [h('div.lbl', { text: t[1] }), h('div.bar')]);
        if (t[0] === section) row._last = b;
        row.appendChild(b);
      });
      const body = h('div');
      swap(tabsBlock, [row, body]);
      tabsBlock.body = body;
      paintSection();
      if (was) land(row._last);
    }
    // Repainted for what came in, unless the viewer is inside the tab's body.
    function arrived() { if (!tabsBlock.body || !tabsBlock.body.contains(inFocus() || null)) paintTabs(); }
    const toldAll = t => {
      if (!t || page.locked || JSON.stringify(t) === JSON.stringify(tm)) return;
      studiosIn(kidsOn() ? [] : t.studios);
      if (kidsOn() && tooOldForKids(t.cert)) {
        // The whole page, from wherever it was opened: nothing on it plays or goes on looking.
        page.locked = true;
        page.repaint = null;
        letCool();
        ['background-color', '--page', '--page85'].forEach(p => el.style.removeProperty(p));
        swap(el, tooOldNote(m.name, t.cert, () => closePage(page.layer)));
        if (covered()) page.layer.last = null; else TV.focus(el.querySelector('.tvbtn'));
        return;
      }
      tm = t;
      if (!m.certification && t.cert) m.certification = t.cert;
      paintHead();
      arrived();
    };
    tmdbTitle(m.id, m.type, toldAll).then(toldAll);
    const ordered = o => { if (o && JSON.stringify(o) !== JSON.stringify(order)) { order = o; arrived(); } };
    if (!series) orderOf(m.id, ordered).then(ordered);

    function paintSection() {
      const body = tabsBlock.body, on = inFocus(), ep = episodeOn(), inChips = on && body.contains(on) && on.closest('.seasons > .in');
      const chipAt = inChips ? Array.prototype.indexOf.call(inChips.children, on) : -1, was = body.querySelectorAll('.seasons > .in, .eps > .in');
      const inOrder = section === 'collection' ? Array.prototype.slice.call(body.querySelectorAll('.f')) : [], orderAt = inOrder.indexOf(on);
      clear(body);
      if (section === 'episodes') paintEpisodes(body, was[0], was[1]);
      else if (section === 'cast') paintCast(body);
      else if (section === 'collection') paintCollection(body, inOrder.length);
      else if (section === 'similar') paintSimilar(body);
      else if (section === 'reviews') body.appendChild(reviewRail(tm.reviews));
      else if (section === 'studios') body.appendChild(studioRail(tm.studios));
      paintSources();
      if (orderAt >= 0) land(body.querySelectorAll('.f')[orderAt]);
      if (ep) toEpisode(ep); else if (inChips) land(body.querySelector('.seasons > .in').children[chipAt]);
    }
    // The episode whose card is in focus, by its id; null: none is.
    function episodeOn() { const on = inFocus(), card = on && tabsBlock.contains(on) && on.closest('.epcard'); return card ? card._ep : null; }
    // To an episode's card; in another season than the one shown, to the row's own.
    function toEpisode(id) {
      const row = tabsBlock.querySelector('.eps');
      if (!row) return;
      const card = Array.prototype.filter.call(row.querySelectorAll('.epcard'), c => c._ep === id)[0];
      land(card ? card.firstChild : row._last || row.querySelector('.f'));
    }

    // WatchOrder.kt's FranchiseRail: the films in the order to watch them, opened at the one before this. [built]: how many stood there.
    function paintCollection(body, built) {
      const seen = filmsSeen(), at = order.films.indexOf(m.id), done = order.films.filter(seen).length;
      const row = feed(h('div.in'), order.films, (id, i) => {
        const here = id === m.id, was = seen(id);
        return h('button.f.fx.ring.oposter.art', { bg: posterOf({ id }), onclick: here ? null : () => openTitle({ id, type: 'movie' }) }, [
          h('div.fade'), was && !here ? h('div.dim') : null, h('div.no', { text: String(i + 1) }),
          here ? h('div.arttag', { text: 'this film' }) : null, was ? h('div.dot', null, icon('check', 13)) : null]);
      }, Math.max(at + 1 + ROW_FIRST, built), ROW_AHEAD);
      // A row to the remote too: behind a long name the chip lay under none of the tabs, and no arrow came to it.
      add(body, [h('div.row', { 'data-row': '1', style: 'gap:24rem;margin-top:18rem' }, [
        h('div', null, [h('div.t-title.bold.one', { text: order.name }), h('div.t-meta.faint', { text: tr('Film ' + (at + 1) + ' of ' + order.films.length) + (done ? '  ·  ' + tr(done + ' watched') : '') })]),
        chip('Watch order', false, () => openPage(orderPage(order)), { icon: 'list' })]),
        h('div.track.prow.tall', { 'data-row': '1' }, row)]);
      rowAt(row, row.children[Math.max(0, at - 1)]);
    }

    // [chipsWas] and [rowWas]: the rows this one takes the place of; it stands where they stood.
    function paintEpisodes(body, chipsWas, rowWas) {
      const chipsIn = h('div.in'), inGroup = groups[group], season = inGroup[0].season;
      // Another season: what was picked and is looked for belongs to the one being left.
      groups.forEach((g, i) => chipsIn.appendChild(chip(through ? num(g[0]) + '–' + num(g[g.length - 1]) : g[0].season ? 'Season ' + g[0].season : 'Specials', i === group,
        () => { group = i; picked = forEp = hits = wants = null; busy = false; paintSection(); paintPlay(); askAni(); })));
      // A whole season, or the series: what is out of it reaches every service signed in, so it is asked first (BulkMarkSheet).
      const markAll = (of, was, mark, ask, unask) => {
        const ids = of.filter(v => v.season > 0 && isOut(v)).map(v => v.id), done = ids.every(id => ratioOf(id) >= WATCHED_AT);
        if (ids.length) chipsIn.appendChild(chip(done ? was : mark, done, () => {
          sheet(done ? unask : ask, [
            { value: 'yes', label: done ? 'Unmark ' + ids.length + ' episodes' : 'Mark ' + ids.length + ' episodes watched', hint: 'Stremio, Nuvio, AniList, Simkl and MDBList too' },
            { value: 'no', label: 'Cancel' }], undefined, v => {
            if (v !== 'yes') return;
            setMarked(m, ids, !done);
            toast(ids.length + (done ? ' episodes unmarked' : ' episodes marked watched'));
            marked();
          });
        }));
      };
      if (!through) markAll(inGroup, 'Season ' + season + ' watched', 'Mark season ' + season + ' watched', 'Mark season ' + season + ' watched?', 'Unmark season ' + season + '?');
      markAll(eps, 'Series watched', 'Mark series watched', 'Mark all of ' + m.name + ' watched?', 'Unmark all of ' + m.name + '?');
      const chips = h('div.track.seasons', { 'data-row': '1' }, chipsIn);
      chips.firstChild._last = null;
      const row = h('div.in');
      const sel = forEp;
      const shownGroup = group, at = inGroup.findIndex(v => v.id === sel);
      feed(row, inGroup, v => {
        const r = ratioOf(v.id);
        const isSel = v.id === sel, hidden = spoils(v.id), pic = (stills[v.season] || {})[v.episode] || cardArt(v.thumbnail || wideOf(m));
        const card = h('div.epcard', null, [
          h('button.f.fx.ring.still.art', { bg: hidden ? null : pic, onclick: () => { picked = v; wants = v.id; loadSources(v); paintHead(); paintSection(); } }, [
            hidden ? h('div.spoiler.art', { bg: pic }) : null,
            busy && isSel ? h('div.busy', null, spinner(30)) : null,
            isSel && !busy ? h('div.bar4.sel') : r >= WATCHED_AT ? h('div.bar4.done') : r > 0.02 ? h('div.bar4', null, h('i', { style: 'width:' + Math.round(r * 100) + '%' })) : null
          ]),
          h('div', null, epWords(v))
        ]);
        card._ep = v.id;
        return card;
      }, Math.max(at + 1 + ROW_FIRST, rowWas && rowWas._group === shownGroup ? rowWas.children.length : 0), ROW_AHEAD);
      row._group = shownGroup;
      if (chipsWas) slideTo(chipsIn, 'x', chipsWas._x);
      if (rowWas && rowWas._group === shownGroup) slideTo(row, 'x', rowWas._x);
      const epsRow = h('div.track.eps.tall', { 'data-row': '1' }, row);
      const remembered = at >= 0 ? row.children[at].querySelector('.still') : null;
      if (remembered) epsRow._last = remembered;
      chips._last = chipsIn.querySelector('.chip.on');
      add(body, [chips, epsRow]);
      // TMDB's stills, where metahub has none (much of anime past season 1): laid on in place, focus kept.
      const cards = (sn, then) => { if (body.contains(row)) Array.prototype.forEach.call(row.children, (c, i) => { if (inGroup[i].season === sn) then(c, inGroup[i]); }); };
      inGroup.map(v => v.season).filter((sn, i, all) => all.indexOf(sn) === i).forEach(sn => {
        const drawn = map => {
          stills[sn] = map;
          cards(sn, (c, v) => { const b = c.firstChild, u = map[v.episode]; if (u) (b.querySelector('.spoiler') || b).style.backgroundImage = 'url(' + JSON.stringify(u) + ')'; });
        };
        if (!stills[sn] && sn > 0) tmdbStills(m.id, sn, drawn).then(drawn);
        // The names and stories in the viewer's language, the same way.
        const worded = map => { words[sn] = map; cards(sn, (c, v) => swap(c.lastChild, epWords(v))); };
        if (!words[sn]) episodeWords(m.id, sn, worded).then(worded);
      });
    }
    // Under an episode's picture: its number, name and story; one that would spoil keeps them to itself.
    function epWords(v) {
      const hidden = spoils(v.id), here = (words[v.season] || {})[v.episode] || {}, story = hidden ? 'Hidden until you watch it.' : here.story || v.overview || v.description;
      return [h('div.line', null, [hidden ? null : h('div.num', { text: String(num(v)) }), h('div.epname.one', { text: !hidden && (here.name || v.name || v.title) || 'Episode ' + num(v) }), ratioOf(v.id) >= WATCHED_AT ? h('div.tick', null, icon('circle-check', 18)) : null]),
        story ? h('div.t-meta.ov.clamp2', { text: story }) : null];
    }

    function paintCast(body) {
      const people = tm && tm.cast.length ? tm.cast.map(p => ({ id: p.id, name: p.name, character: p.role, photo: p.photo })) : m.cast.map(n => ({ name: n }));
      const row = h('div.in');
      feedRow(row, people, p => h('div.person', null, [
        h('button.f.fx.ring.face', { bg: p.photo, onclick() { if (p.id && !kidsOn()) openPage(personPage(p)); } }, p.photo ? null : p.name.split(' ').map(w => w[0]).slice(0, 2).join('')),
        h('div.nm.one', { text: p.name, style: 'max-width:120rem' }), p.character ? h('div.ch.one', { text: p.character, style: 'max-width:120rem' }) : null
      ]));
      body.appendChild(h('div.track.prow.tall', { 'data-row': '1' }, row));
    }

    function paintSimilar(body) {
      const row = h('div.in');
      for (let i = 0; i < 5; i++) row.appendChild(h('div.placeholder'));
      body.appendChild(h('div.track.prow.tall', { 'data-row': '1' }, row));
      // TMDB's recommendations for this title; without them, its first genre's catalogue.
      if (tm && tm.similar.length) return swap(row, tm.similar.map(tmdbPoster));
      const g = (m.genres || m.genre || [])[0];
      catalog(shelfUrl(m.type, g)).then(list => {
        swap(row, list.filter(x => x.id !== m.id).slice(0, 20).map(x => landscapeCard(x)));
      }, () => swap(row, h('div.note', { text: 'Nothing to suggest.' })));
    }

    function loadSources(v) {
      const vid = v ? v.id : m.id;
      forEp = vid;
      hits = []; busy = true; qual = null; addonPick = null; showAll = false;
      delete found[vid];
      paintSources();
      paintPlay();
      const asked = findSources(m.type, vid, some => { if (forEp === vid) { hits = some; paintSources(); toSources(vid); paintPlay(); warm(); } });
      soon = asked.soon;
      return whole = asked.then(r => {
        found[vid] = r.hits;
        if (forEp !== vid) return paintPlay();
        hits = r.hits; busy = false;
        paintPlay();
        warm();
        page.addonsFound = r.addons;
        paintSources();
        toSources(vid);
        if (series && section === 'episodes') paintSection();
        // Who really has each now, after the answer: Play doesn't wait for it. In their order again only while the remote is
        // elsewhere, or a press would land on another source than the one looked at.
        liveSeeds(r.hits).then(now => {
          if (found[vid] !== r.hits || now.every((x, i) => x === r.hits[i])) return;
          const ranked = found[vid] = offered(now, m.type, vid);
          if (forEp !== vid) return;
          hits = srcBlock.contains(inFocus()) ? now : ranked;
          paintSources();
          paintPlay();
          warm();
        });
      });
    }
    // An episode was picked: the remote goes on to its first source as it lands, unless it has left the card.
    function toSources(vid) {
      const first = wants === vid && srcBlock.querySelector('.source');
      if (!first) return;
      wants = null;
      if (episodeOn() === vid) land(first);
    }
    // Marked here: Play goes on to the next, and its sources with it when it is in the season on show. One picked stays.
    function marked() {
      const n = upNext();
      if (n) leftAt = continueAt(m, eps).id;
      if (n && n.id !== forEp && groups[group].indexOf(n) >= 0) loadSources(n);
      paintHead();
      if (section === 'episodes') paintSection();
    }
    function shownHits() { return (hits || []).filter(x => langMatch(x, lang)); }
    function listedHits() { return shownHits().filter(x => (!qual || x.quality === qual) && (!addonPick || x.addon === addonPick)); }

    function paintSources() {
      if (section !== (series ? 'episodes' : 'sources') || noSources()) return clear(srcBlock); // said by the buttons already
      if (series && !forEp) return swap(srcBlock, h('div.note', { text: 'Choose an episode to see what is available.', style: 'margin-top:22rem' }));
      // A source by its place among them: more come in, and rows of chips above them.
      const on = inFocus(), like = on && on.classList.contains('source') ? '.source' : '.f', focusedIdx = Array.prototype.indexOf.call(srcBlock.querySelectorAll(like), on);
      const all = shownHits();
      const quals = [];
      all.forEach(x => { if (x.quality && quals.indexOf(x.quality) < 0) quals.push(x.quality); });
      quals.sort((a, b) => QUALITY_ORDER.indexOf(a) - QUALITY_ORDER.indexOf(b));
      const fits = orderHits(listedHits(), hitOrder), listed = fits.slice(0, MAX_SOURCES);
      const shown = showAll ? listed : listed.slice(0, FIRST_SOURCES);
      const v = series ? eps.filter(x => x.id === forEp)[0] : null;
      const kids = [];
      if (v) kids.push(h('div.t-title.bold', { text: 'Sources for ' + epCode(v.season, v.episode), style: 'margin:22rem 0 4rem' }));
      kids.push(h('div.t-meta.faint', { text: 'Play starts the best one. Or pick a version here — size, quality, language.', style: 'margin-top:' + (v ? 0 : 18) + 'rem' }));
      if (all.length > 1) {
        const qrow = h('div.qchips', { 'data-row': '1' }, quals.length < 2 ? [] : [chip('All', !qual, () => { qual = null; showAll = false; paintSources(); })]
          .concat(quals.map(q => chip(q, qual === q, () => { qual = q; showAll = false; paintSources(); }))));
        // Only how they are listed: Play still takes the best match.
        const by = chip(HIT_ORDERS[hitOrder], hitOrder !== 'best', () => sheet('Sort sources', pairs(Object.keys(HIT_ORDERS), k => HIT_ORDERS[k]), hitOrder, k => { hitOrder = k; paintSources(); }));
        by.appendChild(icon('chevron-down', 16)).style.margin = '0 -4rem 0 6rem';
        qrow.appendChild(by);
        qrow._last = qrow.querySelector('.chip.on') || by;
        kids.push(qrow);
      }
      // Which addon a source came from, to list one addon's alone.
      const from = [];
      all.forEach(x => { if (x.addon && from.indexOf(x.addon) < 0) from.push(x.addon); });
      if (from.length > 1) {
        const arow = h('div.qchips', { 'data-row': '1' }, [chip('All addons', !addonPick, () => { addonPick = null; showAll = false; paintSources(); })]
          .concat(from.map(a => chip(a, addonPick === a, () => { addonPick = a; showAll = false; paintSources(); }))));
        arow._last = arow.querySelector('.chip.on');
        kids.push(arow);
      }
      const box = h('div.sources', { style: 'margin-top:12rem' });
      if (busy && !all.length) box.appendChild(h('div.row', null, [spinner(22), h('div.t-body', { text: '   Asking your addons…' })]));
      else if (busy) box.appendChild(h('div.note', { text: fits.length + ' so far · finding more…', style: 'margin-bottom:10rem' }));
      else if (!all.length) box.appendChild(h('div.note', { text: !hasStreams() ? NO_ADDONS : filtersHidAll ? noSourcesFor(m.name) : lang ? 'Nothing found in ' + langName(lang) + '. Change the language and try again.' : 'Nothing found. Try another episode, or add another addon under Settings → Addons.' }));
      shown.forEach(x => box.appendChild(sourceRow(x, () => {
        const ctx = ctxFor(v);
        ctx.start = resumeAt(v);
        playHit(ctx, x, all);
      }, { runtime: (parseInt(m.runtime, 10) || 0) * 60 })));
      kids.push(box);
      if (listed.length > shown.length) kids.push(h('div', { style: 'margin-top:12rem' }, tvButton('Show all ' + listed.length + ' sources', () => {
        showAll = true; paintSources();
        const rows = srcBlock.querySelectorAll('.source');
        if (rows[FIRST_SOURCES]) TV.focus(rows[FIRST_SOURCES]);
      }, { icon: 'chevron-down' })));
      swap(srcBlock, kids);
      if (focusedIdx < 0) return;
      const f = srcBlock.querySelectorAll(like);
      if (f.length) land(f[Math.min(focusedIdx, f.length - 1)]); else toEpisode(forEp); // another episode's are looked for
    }

    const first = upNext();
    let leftAt = first && first.id; // where the series stood at the last look
    if (first) toGroup(first);
    paintHead();
    paintTabs();
    loadSources(first);
    // An episode the page's kept copy hasn't got yet comes with the new one (page.renew). A kids profile gets the page alone.
    function begin() {
      const v = want && series ? (want.ep ? eps.filter(x => x.season === want.ep.season && x.episode === want.ep.episode)[0] : upNext()) : null;
      if (!want || kidsOn() || covered() || (series && !v)) return;
      const at = want.at;
      want = null;
      if (v && v !== upNext()) { picked = v; toGroup(v); paintHead(); if (section === 'episodes') paintSection(); }
      playBest(v, at || resumeAt(v));
    }
    setTimeout(begin);
    page.repaint = () => {
      // Back from the player, the page goes on to where it got to: the season and sources stayed at the first episode.
      const n = series ? continueAt(m, eps) : null;
      if (n && n.id !== leftAt) {
        leftAt = n.id;
        picked = null;
        if (forEp !== n.id) { toGroup(n); loadSources(n); }
      }
      if (page.addonsFound === 0 && toAsk(m.type, forEp).length) loadSources(upNext()); // back from adding the first addon
      paintHead(); if (section === 'episodes' || section === 'collection') paintSection(); warm(); };
    // The title as it is now, on the page its kept copy opened: a new episode is in the row, a rating in the head. The
    // season stays the one on show, and Play goes on to a new episode only while the remote is not among them.
    page.renew = now => {
      if (page.locked || (series && !episodesOf(now).length)) return;
      const was = JSON.stringify(m.videos), at = series && groups[group][0].id, byId = id => eps.filter(x => x.id === id)[0];
      Object.assign(m, now);
      if (!series || JSON.stringify(m.videos) === was) return paintHead();
      eps = episodesOf(m);
      split();
      picked = picked && byId(picked.id) || null;
      toGroup(byId(at));
      if (!picked && !covered() && !tabsBlock.contains(inFocus() || null) && !srcBlock.contains(inFocus() || null)) page.repaint();
      else {
        paintHead();
        if (section === 'episodes') paintSection();
      }
      begin();
    };
  }
  return page;
}

/* ---------- One franchise (WatchOrder.kt's WatchOrderScreen): how far along, and its films in a row, the art behind following the remote ---------- */
// A row in a page, opened at one of its cards: that one is at its left edge, and the remote comes in on it.
function rowAt(row, card) {
  row.parentNode._last = card;
  slideTo(row, 'x', Math.max(0, Math.min(offsetIn(card, row).x, row.scrollWidth - row.parentNode.clientWidth)));
}
function orderPage(order) {
  const films = {}, art = h('div.bbart.heroscrims'), body = h('div.col'); // films: each one's own details, once they are in
  let byStory = false, at = null, row = null, line = null, drawn = '', turn = 0, closed = false; // at: the film the remote is or was on
  const film = id => films[id] || { id, type: 'movie' };
  const view = { el: h('div.page.stop.orderpage', null, [art, body]), onShow: paint, onClose() { closed = true; clearTimeout(turn); } };
  function backdrop() {
    const m = film(at);
    if (wideOf(m) !== drawn) { drawn = wideOf(m); turnArt(art, m); }
  }
  function words(id) {
    const m = film(id);
    return [m.name ? titleMark(m, 34, 218, 't-title.bold') : null, h('div.ln', null, [
      h('span', { text: [String(m.releaseInfo || m.year || '').slice(0, 4), runtimeLabel(m.runtime)].filter(Boolean).join('  ·  ') }), m.imdbRating ? imdbBadge(m.imdbRating) : null])];
  }
  function tally() {
    line.textContent = [tr(order.films.length + ' films'), totalRuntime(Object.keys(films).map(film)), order.more ? tr('more coming') : ''].filter(Boolean).join('  ·  ');
  }
  function paint() {
    const on = document.activeElement, onChip = body.contains(on) && on.classList.contains('chip'), held = body.contains(on);
    const ids = byStory ? order.story : order.films, seen = filmsSeen(), next = ids.filter(id => !seen(id))[0], done = ids.filter(seen).length;
    at = at || next || ids[0];
    row = feed(h('div.in'), ids, (id, i) => {
      const was = seen(id);
      const card = h('button.f.fx.ring.ocard.art', { 'data-first': id === at || null, bg: cardArt(wideOf(film(id))), onclick: () => openTitle(film(id)),
        onfocus() { at = id; clearTimeout(turn); turn = setTimeout(backdrop, 160); } }, [
        h('div.fade'), was ? h('div.dim') : null, h('div.no', { text: String(i + 1) }),
        id === next ? h('div.arttag', { text: 'UP NEXT' }) : was ? h('div.arttag.done', { text: 'Watched' }) : null,
        h('div.words', null, words(id)), h('div.go', null, icon('play', 17))]);
      card._film = id;
      return card;
    }, ids.indexOf(at) + 1 + ROW_FIRST, ROW_AHEAD);
    line = h('div.t-meta', { style: 'margin-top:6rem' });
    tally();
    const chips = order.story ? h('div.chiprow', { 'data-row': '1', style: 'margin-top:16rem' }, [false, true].map(story =>
      chip(story ? 'Story order' : 'Release order', story === byStory, () => { if (story !== byStory) { byStory = story; paint(); } }))) : null;
    if (chips) chips._last = chips.querySelector('.on');
    swap(body, [h('div.ohead', null, [h('div.t-display.clamp2', { text: order.name }), line,
      done ? [h('div', { style: 'margin-top:14rem;max-width:320rem' }, progressLine(done / ids.length)),
        h('div.t-meta' + (next ? '.faint' : '.good'), { text: next ? done + ' of ' + ids.length + ' watched' : 'All watched', style: 'margin-top:6rem' })] : null, chips]),
      h('div.track.tall', { 'data-row': '1' }, row),
      // TMDB's terms ask for these words wherever its data shows.
      order.fromTmdb ? h('div.t-meta.faint.credit', { text: 'Collection data from TMDB. This product uses the TMDB API but is not endorsed or certified by TMDB.' }) : null]);
    rowAt(row, row.children[ids.indexOf(at)]);
    if (held) TV.focus(onChip ? chips._last : row.parentNode._last);
  }
  paint();
  backdrop();
  // One at a time, left to right: a weak TV and a burst of parallel fetches do not mix.
  order.films.reduce((p, id) => p.then(() => closed ? null : getMeta('movie', id).then(m => {
    if (closed) return;
    films[id] = m;
    tally();
    Array.prototype.forEach.call(row.children, c => { if (c._film === id) swap(c.querySelector('.words'), words(id)); });
    if (at === id) backdrop();
  }, () => {})), Promise.resolve());
  return view;
}

/* ---------- A person (PersonScreen.kt): what they acted in, directed or created, best known first ---------- */
function personPage(p) {
  const grid = h('div.grid', null, spinner(40));
  const top = h('div.row', { style: 'gap:24rem;align-items:flex-start;margin-bottom:26rem' }, [
    h('div.face.art', { bg: p.photo, style: 'width:120rem;height:120rem;border-radius:50%;flex:none;background-color:var(--surface2)' }),
    h('div', { style: 'min-width:0;max-width:720rem' }, h('div.t-display', { text: p.name }))]);
  const el = h('div.page.stop', null, vscroll(h('div.pagebody', null, [top, grid])));
  const view = { el };
  let cards = null;
  const show = o => {
    const line = [o.knownFor, o.credits.length ? o.credits.length + ' titles' : ''].filter(Boolean).map(tr).join('  ·  ');
    swap(top.lastChild, [h('div.t-display', { text: o.name }), line ? h('div.t-meta.faint', { text: line, style: 'margin-top:4rem' }) : null,
      o.about ? h('div.t-body.muted.clamp4', { text: o.about, style: 'margin-top:10rem' }) : null]);
    if (o.photo) top.firstChild.style.backgroundImage = 'url(' + JSON.stringify(o.photo) + ')';
    // Shown again with what is new since the kept copy: the remote stays on its title, and nothing moves under a page over it.
    const ids = l => l.map(c => c.kind + c.tmdb), was = cards && ids(cards), now = ids(o.credits);
    if (was && (was.join() === now.join() || view.layer !== topLayer())) return;
    const on = was ? Array.prototype.findIndex.call(grid.children, c => c.contains(document.activeElement)) : -1, to = on < 0 ? -1 : now.indexOf(was[on]);
    cards = o.credits;
    if (cards.length) feedGrid(grid, cards, tmdbPoster, to + 1);
    else swap(grid, h('div.note', { text: 'Nothing listed.' }));
    if (to >= 0) TV.focus(grid.children[to].querySelector('.f')); else refocus(view);
  };
  tmdbPerson(p.id, show).then(show, () => cards || swap(grid, h('div.note', { text: 'Couldn’t reach TMDB.' })));
  return view;
}

/* ---------- Search ---------- */
function searchPage() {
  let streams = false, timer, seq = 0, results = null, hits = null, busy = false, q = '';
  let going = false; // Search pressed: on to the first result, once it is in
  let painted = null;
  // The filters, each null for any. By rating is not of what is popular this week, but of the best there is.
  const want = { kind: null, genre: null, decade: null, least: null, order: null };
  const byRating = () => want.order === 'rated' || want.least != null;
  const blank = () => !streams && q.trim().length < 2 && !want.genre && !byRating(); // nothing asked yet: somewhere to look around
  let got = '', listed = null, listedFor = null, listedAs = ''; // got: what results are of; listed: what the filters leave of them
  const one = (key, title, none, choices) => ({ title, none, choices, now: () => want[key], pick: v => { want[key] = v; } });
  const pills = filterPills([
    one('kind', 'Show', 'Films & series', () => FILMS_SERIES),
    one('genre', 'Genre', 'Any genre', () => pairs(kidsOn() ? KIDS_GENRES : GENRES, g => g)),
    one('decade', 'Year', 'Any year', () => DECADES),
    one('least', 'IMDb rating', 'Any rating', () => pairs([6, 7, 8, 9], v => 'IMDb ' + v + '+')),
    one('order', 'Order', 'Best match', () => pairs(['rated', 'newest', 'name'], v => TITLE_ORDERS[v]))
  ], () => { going = false; clearTimeout(timer); run(); });
  const recentsBox = h('div');
  const heading = h('div');
  const grid = h('div', { 'data-row': '1' }); // down from the box is the first result, not the one under its middle
  const around = lookAround();
  const f = field('Movies, shows, anime', { icon: 'search', onInput: v => { q = v; going = false; blankOr(); clearTimeout(timer); timer = setTimeout(run, 450); }, onSubmit: v => { q = v; rememberSearch(q); go(); }, first: true });
  f.style.flex = '1'; f.style.maxWidth = '640rem';
  const toggle = chip('Streams', false, () => { streams = !streams; toggle.classList.toggle('on', streams); f.input.placeholder = tr(streams ? 'A film, or a link to play' : 'Movies, shows, anime'); results = hits = null; run(); }, { icon: 'layers' });
  const el = h('div', null, vscroll(h('div.pagebody.sbody', null, [
    h('div.t-display', { text: 'Search', style: 'margin-bottom:18rem' }),
    h('div.row', { style: 'gap:14rem' }, [f, kidsOn() ? null : toggle]),
    pills.el, recentsBox, heading, grid, around
  ])));
  function blankOr() { around.style.display = blank() ? '' : 'none'; pills.el.style.display = streams ? 'none' : ''; }
  // A genre's own list is of that genre already; a search's answer says so itself.
  function narrowed() {
    const typed = q.trim().length >= 2;
    return orderTitles(results.filter(m => (!want.kind || (m.type === 'series') === (want.kind === 'tv')) && pressFits(m, want.least, want.decade) && (!want.genre || !typed || genresIn(m).indexOf(want.genre) >= 0)), want.order);
  }
  function go() { going = true; clearTimeout(timer); timer = setTimeout(run, 0); } // after the keys' own step from the keyboard to the box
  function paintRecents() {
    const r = searches();
    if (going && recentsBox.contains(document.activeElement)) return; // the one pressed keeps the remote until there is a result to go to
    if (!r.length || !going && (results || hits)) return clear(recentsBox);
    const row = h('div.srecents', { 'data-row': '1' }, r.map(x => chip(x, false, () => { f.input.value = q = x; rememberSearch(x); go(); }, { icon: 'history' })).concat([chip('Clear', false, () => { pstore.set('searches', []); paintRecents(); TV.focus(f); })]));
    swap(recentsBox, [h('div.t-title.bold', { text: 'Recent searches', style: 'margin:30rem 0 12rem' }), row]);
  }
  function paint() {
    const t = q.trim(), as = JSON.stringify(want);
    if (results !== listedFor || as !== listedAs) { listed = results && narrowed(); listedFor = results; listedAs = as; }
    const text = streams && hits ? (hits.length ? hits.length + ' releases for “' + t + '”' + (busy ? '  ·  finding more…' : '') : busy ? 'Searching…' : 'No releases for “' + t + '”')
      : !streams && results ? (listed.length ? (t.length < 2 && want.genre) || 'Top results' : busy ? 'Searching…' : results.length ? 'Nothing matches the filters' : t.length < 2 ? 'Nothing here.' : 'Nothing found for “' + t + '”') : '';
    swap(heading, text ? h('div.t-title.bold', { text, style: 'margin:30rem 0 20rem' }) : null);
    const now = streams ? hits : listed;
    if (now !== painted) {
      painted = now;
      const box = grid.firstChild, at = box ? Array.prototype.indexOf.call(box.children, document.activeElement) : -1; // more releases, after those there
      if (streams) swap(grid, h('div.sources', null, (hits || []).map(x => sourceRow(x, () => { rememberSearch(q); playHit({ meta: x.meta, videoId: x.meta.id, start: 0 }, x, hits); }))));
      else swap(grid, feedGrid(h('div.grid'), listed || [], m => posterCard(m, { sub: kindYear(m), onClick: () => { rememberSearch(q); openTitle(m); } })));
      if (at >= 0 && grid.firstChild.children[at]) TV.focus(grid.firstChild.children[at]);
    }
    if (f.spin) f.spin.remove();
    if (busy) { f.spin = spinner(22); f.trail.appendChild(f.spin); }
    blankOr();
    const l = view.layer, mine = l && l === topLayer(), first = grid.querySelector('.f');
    if (going && !busy) { going = false; if (mine && first) TV.focus(first); }
    paintRecents();
    if (mine && !l.el.contains(document.activeElement)) TV.focus(first || f); // it was on a recent search
  }
  function run() {
    const t = q.trim(), my = ++seq, browsing = t.length < 2, key = browsing ? ['', want.genre, want.kind, byRating()].join('|') : t;
    if (browsing && (streams || blank())) { results = hits = null; busy = going = false; return paint(); }
    // With a score asked for, each one's that came without is looked up, or "IMDb 7+" finds nothing of what was typed.
    const land = found => {
      if (my !== seq) return;
      results = found;
      got = key;
      busy = want.least != null && found.some(m => !m.imdbRating && isImdb(m.id));
      paint();
      if (busy) withScores(found).then(l => { if (my === seq) { results = l; busy = false; paint(); } });
    };
    if (!streams && results && got === key) return land(results);
    busy = true;
    paint();
    if (streams) {
      const link = /^magnet:|^[0-9a-f]{40}$|^https?:\/\//i.test(t);
      if (link) {
        const hash = (/btih:([0-9a-f]{40})/i.exec(t) || /^([0-9a-f]{40})$/i.exec(t) || [])[1];
        const meta = { id: 'link:' + t.slice(0, 80), type: 'movie', name: hash ? 'Torrent ' + hash.slice(0, 8) : host(t) };
        const stream = hash ? { infoHash: hash.toLowerCase() } : { url: t };
        hits = toHits([Object.assign({ name: 'Link', title: t }, stream)], 'movie', { name: 'Link' }).map(x => { x.meta = meta; return x; });
        busy = false;
        return paint();
      }
      hits = [];
      searchAll(t).then(found => {
        const films = found.filter(m => m.type === 'movie').slice(0, 4);
        return Promise.all(films.map(m => findSources('movie', m.id).then(r => {
          if (my !== seq) return;
          hits = hits.concat(r.hits.map(x => { x.meta = m; x.name = x.name || m.name; return x; }));
          paint();
        })));
      }).then(() => { if (my === seq) { busy = false; paint(); } });
    } else if (browsing) {
      Promise.all(['movie', 'series'].map(k => want.kind && (want.kind === 'tv') !== (k === 'series') ? [] : (byRating() ? topRated(k, want.genre, true) : catalog(shelfUrl(k, want.genre))).catch(() => [])))
        .then(l => land(filmsAndSeries(l[0], l[1])));
    } else searchAll(t).then(land, () => land([]));
  }
  paintRecents();
  // Back from what was found is the start of the page again, and only then Home.
  const view = { el, first: () => f, onBack() {
    if (!q && !want.genre && !byRating()) return false;
    f.input.value = q = '';
    want.genre = want.least = null;
    if (want.order === 'rated') want.order = null;
    pills.paint();
    clearTimeout(timer);
    run();
    TV.focus(f);
    return true;
  } };
  return view;
}

/* ---------- Library ---------- */
function libraryPage() {
  let kind = null, from = null; // whose: sync.js's accountTitles
  const body = h('div');
  const el = h('div', null, vscroll(h('div.pagebody', null, body)));
  el.firstChild.setAttribute('data-margin', '110');
  function keep(series) { return kind == null || kind === series; }
  function libCard(m, o) {
    return h('div.libcell', null, [
      h('button.f.fx.ring.libcard.art', { bg: cardArt(o.art || wideOf(m)), onclick: o.onClick || (() => openTitle(m)), onfocus: o.onFocus }, [
        h('div.scrim-bottom'),
        h('div.words', null, [m.name ? h('div.name.one', { text: m.name }) : null, h('div.stamp.one' + (o.good ? '.good' : ''), { text: o.stamp || '' }), o.progress ? progressLine(o.progress) : null])
      ]),
      o.extra || null
    ]);
  }
  function paint() {
    const signedIn = accounts().map(a => a.name);
    if (from && from !== HERE && signedIn.indexOf(from) < 0) from = null; // signed out of since
    const here = !from || from === HERE;
    const items = here ? latestPerTitle() : [], built = body.querySelectorAll('.libcell').length; // as many again: the one in focus may be far down
    const theirs = from === HERE ? [] : accountTitles(from);
    const listed = shownList(from), loved = here ? kidsOnly(liked()) : [], watched = watchedShelf(from);
    const all = {};
    items.concat(theirs.map(x => x.m), listed, loved, watched).forEach(x => { all[x.id] = x.type === 'series'; });
    const films = Object.keys(all).filter(k => !all[k]).length, seriesN = Object.keys(all).length - films;
    const acct = stremioAccount();
    const kids = [h('div.head', null, [
      h('div.grow', null, [h('div.t-display', { text: 'Library' }), h('div.t-meta', { text: 'Everything you have played, with where you stopped.' })]),
      tvButton('Calendar', () => openPage(calendarPage()), { icon: 'calendar-days' }),
      items.length ? tvButton('Clear all', () => sheet('Clear watch history?', [{ value: 'no', label: 'Cancel' }, { value: 'yes', label: 'Clear all' }], undefined, v => { if (v === 'yes') { clearHistory(); paint(); } }), { icon: 'trash-2' }) : null
    ])];
    if (films + seriesN > 0 || signedIn.length) {
      const NAMES = { [HERE]: 'This TV' };
      const r = h('div.chiprow', { 'data-row': '1', style: 'gap:12rem;margin:10rem 0 16rem' }, [
        signedIn.length ? chip(from ? NAMES[from] || from : 'Everywhere', !!from, () => sheet('Showing', [{ value: null, label: 'Everywhere' }, { value: HERE, label: NAMES[HERE] }].concat(signedIn.map(n => ({ value: n, label: n }))), from, v => { from = v; paint(); }), { icon: 'chevron-down' }) : null,
        chip('All ' + (films + seriesN), kind == null, () => { kind = null; paint(); }),
        chip('Movies ' + films, kind === false, () => { kind = false; paint(); }),
        chip('Series ' + seriesN, kind === true, () => { kind = true; paint(); })
      ]);
      r._last = r.children[(signedIn.length ? 1 : 0) + (kind == null ? 0 : kind ? 2 : 1)];
      kids.push(r);
    }
    if (!acct && !pstore.get('stremioLater', false) && !pstore.who.guest) kids.push(stremioCard(true, paint));
    if (acct) kids.push(h('div.t-meta.faint', { text: '✓ Signed in to Stremio — your library and where you stopped are below', style: 'margin-bottom:16rem' }));
    const mine = items.filter(e => keep(e.type === 'series'));
    if (!mine.length && !theirs.length) kids.push(h('div.note', { text: here ? 'Nothing here yet. Anything you play turns up in this list.' : 'Nothing watched on ' + from + ' yet.', style: 'margin-top:20rem' }));
    if (mine.length) kids.push(feedGrid(h('div.libgrid'), mine, e => {
      const remove = chip('Remove', false, () => { dropTitle(e.id); paint(); }, { icon: 'trash-2' });
      remove.style.display = 'none';
      const cell = libCard(e, {
        art: e.background, progress: e.t / e.d < WATCHED_AT ? e.t / e.d : 0, extra: remove,
        stamp: [e.season != null ? epCode(e.season, e.episode) : null, ago(e.at), e.size ? bytes(e.size) : null].filter(Boolean).join('  ·  '),
        onClick: () => resumeEntry(latestPerTitle().filter(x => x.id === e.id)[0] || e), // where it was left by now
        onFocus: () => { Array.prototype.forEach.call(body.querySelectorAll('.libcell > .chip'), c => { c.style.display = 'none'; }); remove.style.display = ''; }
      });
      return cell;
    }, built));
    const st = theirs.filter(x => keep(x.m.type === 'series'));
    if (st.length) kids.push(from ? null : h('div.t-title.bold', { text: tr('From your accounts') + '  ·  ' + st.length, style: 'margin:14rem 0 16rem' }),
      feedGrid(h('div.libgrid'), st, x => libCard(x.m, { progress: x.left ? x.m.progress / 100 : 0, stamp: standing(x) + '  ·  ' + tr('on ' + x.who) }), built));
    // Saved here, on the phone or on an account; and what was liked.
    [['My List', listed], ['Liked', loved]].forEach(k => {
      const l = k[1].filter(x => keep(x.type === 'series'));
      if (l.length) kids.push(h('div.t-title.bold', { text: tr(k[0]) + '  ·  ' + l.length, style: 'margin:14rem 0 16rem' }), feedGrid(h('div.libgrid'), l, x => libCard(x, { stamp: [tr(x.type === 'series' ? 'Series' : 'Film'), x.year].filter(Boolean).join('  ·  ') }), built));
    });
    const w = watched.filter(x => keep(x.type === 'series'));
    if (w.length) kids.push(h('div.t-title.bold', { text: 'Watched  ·  ' + w.length, style: 'margin:14rem 0 16rem' }), feedGrid(h('div.libgrid'), w, x => libCard(x, { stamp: 'Watched', good: true }), built));
    // Focus stays at its place, a card's or a button's, not on its words: a film played moves to the top with a new
    // stamp, and every card has a "Remove", hidden but on the one in focus.
    const at = (l, x) => Array.prototype.indexOf.call(l, x), near = (l, i) => l[Math.min(i, l.length - 1)];
    const had = body.contains(document.activeElement) ? document.activeElement : null, cell = had && had.closest('.libcell');
    const buttons = () => Array.prototype.filter.call(body.querySelectorAll('.f'), x => !x.closest('.libcell')), grids = () => body.querySelectorAll('.libgrid');
    const place = cell ? [at(grids(), cell.parentNode), at(cell.parentNode.children, cell)] : had ? at(buttons(), had) : 0;
    swap(body, kids);
    if (!had) return;
    const grid = cell && near(grids(), place[0]), to = grid ? near(grid.children, place[1]).firstChild : near(buttons(), cell ? 0 : place);
    if (to) TV.focus(to);
  }
  paint();
  return { el, first: () => el.querySelector('.libcard') || el.querySelector('.f'), onShow: paint };
}

/* ---------- Notifications: Watchly's own and AniList's, newest first; opening it marks both read ---------- */
function notificationsPage() {
  // As they were on opening: what is new stays marked while the page is up.
  const seenBefore = pstore.get('readAt', 0), aniUnseen = AniList.unread, connected = !!aniTokens();
  let ani = [], aniError = '';
  pstore.set('readAt', Date.now());
  const body = h('div');
  const el = h('div', null, vscroll(h('div.pagebody', null, body)));
  if (connected) aniNotices(true).then(l => { ani = l; }, () => { aniError = 'Couldn\'t reach AniList'; }).then(() => {
    const at = Array.prototype.indexOf.call(body.querySelectorAll('.f'), document.activeElement);
    paint();
    if (at >= 0) { const all = body.querySelectorAll('.f'); TV.focus(all[Math.min(at, all.length - 1)]); }
  });
  function paint() {
    const s = settings(), mine = inbox();
    const lines = mine.map(n => ({ title: n.title, text: n.text, at: n.at, from: 'Watchly', icon: /^ep:/.test(n.id) ? 'tv' : 'bell', poster: n.poster, unread: n.at > seenBefore, open: n.link && { id: n.link.id, type: n.link.type, name: n.title } }))
      .concat(ani.map((n, i) => ({ text: n.text, at: n.at, from: 'AniList', icon: 'bell', poster: n.poster, unread: i < aniUnseen, open: n.title }))).sort((a, b) => b.at - a.at);
    const fresh = lines.filter(n => n.unread).length;
    const kids = [h('div.head', { style: 'margin-bottom:18rem' }, [
      h('div.grow', null, [h('div.t-display', { text: 'Notifications' }), h('div.t-meta' + (fresh ? '.accentc' : '.faint'), { text: fresh ? fresh + ' new' : 'All caught up' })]),
      h('div.row', { 'data-row': '1' }, [
        chip('New-episode alerts: ' + (s.episodeAlerts ? 'On' : 'Off'), s.episodeAlerts, () => { setSettings({ episodeAlerts: !s.episodeAlerts }); paint(); TV.focus(body.querySelector('.chip')); }, { icon: 'tv', first: true }),
        mine.length ? chip('Clear', false, () => { pstore.set('inbox', []); paint(); TV.focus(body.querySelector('.chip')); }, { icon: 'trash-2' }) : null
      ])
    ])];
    if (!lines.length) {
      kids.push(h('div.t-body.faint', { text: 'New episodes of shows you follow show here' + (connected ? ', with your AniList notifications.' : '. Sign in to AniList in Settings to see its notifications too.'), style: 'max-width:640rem' }));
      if (aniError) kids.push(h('div.t-meta.danger', { text: aniError, style: 'margin-top:10rem' }));
    }
    const today = new Date(); today.setHours(0, 0, 0, 0);
    let group = null;
    lines.forEach(n => {
      const g = n.at >= today.getTime() ? 'Today' : n.at >= today.getTime() - 6 * 86400000 ? 'This week' : 'Earlier';
      if (g !== group) { group = g; kids.push(h('div.t-over', { text: g, style: 'margin:10rem 0 10rem' })); }
      kids.push(h('button.f.fx.ring.notice' + (n.unread ? '.unread' : '') + (n.from === 'AniList' ? '.ani' : ''), { onclick: () => { if (n.open) openTitle(n.open); } }, [
        h('div.mk' + (n.poster ? '.tall' : ''), { bg: n.poster }, n.poster ? null : icon(n.icon, 22)),
        h('div.bd', null, [n.title ? h('div.t-label.semi.one', { text: n.title }) : null, h('div.t-meta.clamp2' + (n.title ? '' : '.said'), { text: n.text }), h('div.t-meta.faint', { text: n.from + ' · ' + ago(n.at), style: 'margin-top:4rem' })]),
        n.unread ? h('div.dot') : null
      ]));
    });
    swap(body, kids);
  }
  paint();
  return { el, first: () => el.querySelector('.chip') };
}

/* ---------- Settings ---------- */
// [logo]: a service's domain, for its logo beside the title: an account's section.
function section(title, hint, kids, logo) {
  const mark = logo && siteLogo(logo);
  if (mark) { mark.style.width = mark.style.height = '36rem'; mark.style.marginRight = '14rem'; }
  return h('div.section', null, [h('div.sh', null, [mark, h('div.t-title.bold', { text: title })]), h('div.hint', { text: hint }), h('div', null, kids)]);
}
function stremioCard(asCard, onChange) {
  const box = h('div');
  let polling = null, note = '';
  function paint() {
    const acct = stremioAccount();
    const hint = acct ? 'Signed in' + (acct.email ? ' as ' + acct.email : '') + ' — your Stremio library and where you stopped are here, My List is your library there, and what you finish is marked watched.'
      : pstore.who.guest ? 'Your Stremio library, Continue Watching and addons on this TV. As Guest it’s forgotten when the app closes.'
        : 'Your Stremio library, Continue Watching and addons on this TV, kept in step both ways. You sign in on your phone — no password on the TV.';
    const buttons = h('div.row', { 'data-row': '1' });
    if (acct) {
      buttons.appendChild(tvButton('Import addons', () => { note = 'Bringing your addons…'; paint(); stremioImportAddons().then(n => { note = n ? 'Added ' + plural(n, 'addon') + '.' : 'Every addon is here already.'; paint(); }, e => { note = e.message; paint(); }); }, { icon: 'puzzle' }));
      buttons.appendChild(tvButton('Send my addons to Stremio', () => { note = 'Sending your addons…'; paint(); stremioPushAddons().then(n => { note = 'Your Stremio account now has this TV’s ' + plural(n, 'addon') + '.'; paint(); }, e => { note = e.message; paint(); }); }, { icon: 'upload' }));
      buttons.appendChild(tvButton('Sign out', () => { pstore.set('stremio', null); stremioBox.clear(pstore.who); stremioLoad(); note = ''; paint(); TV.focus(box.querySelector('.tvbtn')); if (onChange) onChange(); }, { icon: 'link' }));
    } else if (polling) {
      buttons.appendChild(tvButton('Cancel', () => { stop(); paint(); TV.focus(box.querySelector('.tvbtn')); }, { icon: 'x' }));
    } else {
      buttons.appendChild(tvButton('Sign in to Stremio', connect, { icon: 'link' }));
      if (asCard) buttons.appendChild(tvButton('Not now', () => { pstore.set('stremioLater', true); if (onChange) onChange(); }));
    }
    const kids = [];
    // Scanned, it opens Stremio's page with the code in it; the address is for typing on any device.
    if (polling && polling.code) kids.push(h('div.qrbox', null, [QR.canvas(polling.link, 168),
      h('div', { style: 'max-width:560rem;margin-left:24rem' }, [
        h('div.t-meta.faint', { text: 'Scan with your phone\'s camera, sign in to Stremio and approve — or go to' }),
        h('div.t-display', { text: polling.link.replace(/^https:\/\//, ''), style: 'margin:8rem 0' }),
        h('div.t-meta.faint', { text: 'This page notices by itself once you’ve approved.' })
      ])
    ]));
    kids.push(buttons);
    if (note) kids.push(h('div.t-meta.faint', { text: note, style: 'margin-top:10rem' }));
    const had = box.contains(document.activeElement);
    if (asCard) swap(box, h('div.card-surface', { style: 'margin-bottom:20rem' }, [h('div.t-title.bold', { text: 'Bring your Stremio library' }), h('div.t-meta.faint', { text: hint, style: 'margin:4rem 0 16rem;max-width:760rem' })].concat(kids)));
    else swap(box, section('Stremio account', hint, kids, 'stremio.com'));
    if (had) TV.focus(box.querySelector('.tvbtn'));
  }
  function stop() { if (polling) clearInterval(polling.timer); polling = null; }
  function connect() {
    note = '';
    TV.getJSON('https://link.stremio.com/api/create?type=Create', 15000).then(r => {
      const o = r.result || r;
      stop();
      polling = { code: o.code, link: o.link || 'https://link.stremio.com/' + o.code, started: Date.now() };
      polling.timer = setInterval(() => {
        if (!polling) return;
        if (Date.now() - polling.started > 600000) { stop(); note = 'That code ran out — sign in again for a new one.'; paint(); return; }
        TV.getJSON('https://link.stremio.com/api/read?type=Read&code=' + enc(polling.code), 10000).then(rr => {
          const key = rr.result && rr.result.authKey;
          if (!key || !polling) return;
          stop();
          TV.postJSON(STREMIO_API + 'getUser', { type: 'GetUser', authKey: key }, 15000).then(u => u.result && u.result.email, () => null).then(email => {
            pstore.set('stremio', { authKey: key, email });
            note = 'Bringing your addons…';
            paint();
            stremioLoad().then(() => stremioImportAddons()).then(n => { note = n ? 'Signed in. Added ' + plural(n, 'addon') + '.' : 'Signed in.'; paint(); if (onChange) onChange(); }, e => { note = e.message; paint(); });
          });
        }, () => {});
      }, 3000);
      paint();
      TV.focus(box.querySelector('.tvbtn'));
      TV.reveal(box);
    }, e => { note = 'Couldn’t reach Stremio: ' + e.message; paint(); });
  }
  paint();
  box._stop = stop;
  box._back = () => { if (!polling) return false; stop(); paint(); return true; };
  return box;
}

// Sign in to Nuvio (Pages.kt NuvioSection): email and password typed with the remote — Nuvio has no link code —
// sent only to Nuvio. Signed in, the account's addons come across, and its library and where films were left.
function nuvioCard() {
  const box = h('div');
  let busy = false, note = '', choices = null;
  const email = field('Email', { icon: 'mail', first: true });
  const password = field('Password', { icon: 'lock', secret: true, onSubmit: signIn });
  email.style.flex = password.style.flex = '1';
  function say(n) { note = n; paint(); }
  function signIn() {
    if (busy) return;
    const e = email.input.value.trim(), p = password.input.value;
    if (e.indexOf('@') < 0 || !p) return say('Enter your Nuvio email and password.');
    busy = true; note = ''; paint();
    nuvioSignIn(e, p).then(all => { viaPhone._stop(); password.input.value = ''; busy = false; if (all.length > 1) choices = all; paint(); TV.focus(box.querySelector('.tvbtn')); },
      err => { busy = false; say(err.message || 'Couldn’t reach Nuvio.'); });
  }
  // No typing with the remote: a QR, and the email and password typed on the phone, which hands them to the TV.
  const viaPhone = phoneKey('Nuvio sign-in', t => {
    const o = JSON.parse(t), who = pstore.who;
    if (o.user.indexOf('@') < 0 || !o.password) throw new Error('Enter your email and password.');
    return nuvioSignIn(o.user, o.password).then(all => {
      if (who !== pstore.who) throw new Error('The TV changed profile — send it again.');
      if (all.length > 1) choices = all;
      note = '';
      paint();
      return 'Signed in to Nuvio as ' + o.user + '.' + (choices ? ' Pick which Nuvio profile on the TV.' : ' You can close this page.');
    });
  }, { label: 'Sign in with your phone', login: 'email' });
  function paint() {
    const s = nuvioSession();
    const hint = s ? 'Signed in' + (s.email ? ' as ' + s.email : '') + (s.profileName ? ', watching as ' + s.profileName : '') + ' — where you stopped on Nuvio is in Continue Watching, My List is your Nuvio library, and what you finish is marked watched.'
      : pstore.who.guest ? 'Your Nuvio library, Continue Watching and addons on this TV. As Guest it’s forgotten when the app closes.'
        : 'Your Nuvio library, Continue Watching and addons on this TV, kept in step both ways. Your password goes only to Nuvio.';
    const kids = [];
    if (choices) { // nothing is saved until one is picked
      kids.push(h('div.t-label.semi', { text: 'Which Nuvio profile is this?', style: 'margin-bottom:12rem' }));
      kids.push(h('div.row', { 'data-row': '1', style: 'gap:10rem' }, choices.map((p, i) => tvButton(p.name, () => {
        nuvioChoose(p).then(() => { choices = null; paint(); TV.focus(box.querySelector('.tvbtn')); });
      }, { icon: s && p.name === s.profileName ? 'check' : 'user', first: i === 0 }))));
    } else {
      if (!s) kids.push(h('div.row', { 'data-row': '1', style: 'gap:12rem;max-width:760rem;margin-bottom:14rem' }, [email, password]));
      const buttons = h('div.row', { 'data-row': '1', style: 'gap:10rem' });
      if (s) {
        buttons.appendChild(tvButton('Import addons', () => { say('Bringing your addons…'); nuvioImportAddons().then(n => say(n ? 'Added ' + plural(n, 'addon') + '.' : 'Every addon is here already.'), e => say(e.message || 'Couldn’t reach Nuvio.')); }, { icon: 'puzzle' }));
        buttons.appendChild(tvButton('Change Nuvio profile', () => {
          note = '';
          nuvioProfiles().then(all => { if (all.length > 1) { choices = all; paint(); TV.focus(box.querySelector('.tvbtn')); } else say('This Nuvio account has one profile.'); }, e => say(e.message || 'Couldn’t reach Nuvio.'));
        }, { icon: 'users' }));
        buttons.appendChild(tvButton('Sign out', () => { nuvioSignOut(); note = ''; paint(); TV.focus(box.querySelector('.tvbtn')); }, { icon: 'link' }));
      } else buttons.appendChild(tvButton(busy ? 'Signing in…' : 'Sign in to Nuvio', signIn, { icon: 'log-in' }));
      kids.push(buttons);
      if (!s) kids.push(viaPhone);
    }
    if (note) kids.push(h('div.t-meta.faint', { text: note, style: 'margin-top:10rem' }));
    const had = box.contains(document.activeElement);
    swap(box, section('Nuvio account', hint, kids, 'nuvio.tv'));
    if (had && !box.contains(document.activeElement)) TV.focus(box.querySelector('.tvbtn, .field'));
  }
  paint();
  return box;
}

// A watch-tracking account (Pages.kt TrackerSection): one button that changes its label, and the code to approve.
// PhoneKey (KeyDrop.kt): a QR the phone scans to send a key — or a backup, or addons — to this TV over the Wi-Fi.
// onKey(text) → the line the phone is shown (or a Promise of it; a throw's message). o: { label, app, all, asks, several, done,
// login: a media server's address, username and password asked for instead, as JSON, or 'email', without the address; one
// that fails leaves the page up }.
function phoneKey(what, onKey, o) {
  o = o || {};
  const box = h('div', { style: 'margin-top:14rem' });
  let url = null, note = '', run = 0;
  const call = path => TV.service().then(b => TV.getJSON(b + path, 30000));
  function stop() { if (url) call('/drop/close').catch(() => {}); url = null; run++; }
  function wait(mine) {
    call('/drop/next').then(r => {
      if (mine !== run) return;
      if (r.closed) { url = null; return paint(); }
      if (!r.key) return wait(mine);
      let failed = false;
      Promise.resolve().then(() => onKey(r.key)).then(said => said, e => { failed = true; return (e && e.message) || 'That didn\'t work.'; }).then(said => {
        const told = call('/drop/answer?id=' + r.id + '&said=' + enc(tr(said)));
        if (o.several || (o.login && failed)) return wait(mine);
        told.then(stop, stop).then(() => { paint(); if (o.done && !failed) o.done(); });
      });
    }, () => { if (mine === run) setTimeout(() => wait(mine), 2000); });
  }
  function start() {
    const mine = ++run;
    note = '';
    call('/drop/open?what=' + enc(what) + (o.app ? '&app=' + enc(o.app) : '') + (o.all ? '&all=1' : '') + (o.asks ? '&asks=' + enc(o.asks) : '') + (o.login ? '&login=' + (o.login === true ? 1 : o.login) : '')).then(r => {
      if (mine !== run) return;
      if (!r.url) { note = 'The TV isn\'t on a network a phone can reach.'; return paint(); }
      // The page's own copy to save, there before the page can be opened. Without it the page is without that button.
      return (o.backup ? TV.service().then(b => fetch(b + '/drop/backup', { method: 'POST', body: o.backup() })).catch(() => {}) : Promise.resolve()).then(() => {
        if (mine !== run) return;
        url = r.url; paint(); wait(mine);
      });
    }, () => { if (mine === run) { note = 'The TV isn\'t on a network a phone can reach.'; paint(); } });
  }
  function paint() {
    const had = box.contains(document.activeElement);
    swap(box, [
      h('div.row', { 'data-row': '1' }, tvButton(url ? (o.several ? 'Done' : 'Cancel') : o.label || 'Show QR code', () => { if (url) { stop(); paint(); } else start(); }, { icon: url ? (o.several ? 'check' : 'x') : 'smartphone' })),
      url ? h('div.qrbox', { style: 'margin-top:16rem' }, [QR.canvas(url, 168), h('div', { style: 'max-width:520rem;margin-left:24rem' }, [h('div.t-meta', { text: o.login
        ? 'Scan with your phone\'s camera and sign in on the page that opens — your phone\'s saved password works there. Your phone needs to be on the same Wi-Fi as the TV.' : o.app
        ? 'Scan with your phone\'s camera and tap "' + o.app + '" on the page that opens — or paste one ' + what + ' there. Your phone needs to be on the same Wi-Fi as the TV.'
        : 'Scan with your phone\'s camera, paste your ' + what + ' on the page that opens, and tap Save. Your phone needs to be on the same Wi-Fi as the TV.' }),
        h('div.t-meta.faint', { text: url, style: 'margin-top:6rem' })])]) : null,
      note ? h('div.t-meta.faint', { text: note, style: 'margin-top:10rem' }) : null
    ]);
    if (had) TV.focus(box.querySelector('.tvbtn'));
    // The QR opens below its button, which keeps focus: the page scrolls to show it whole, not just the button.
    if (url) TV.reveal(box);
  }
  paint();
  box._stop = stop;
  box._back = () => { if (!url) return false; stop(); paint(); return true; };
  return box;
}
// Back while a QR is up closes it where it is, rather than leaving the page and losing the place on it.
function closeQr(root) { return Array.prototype.some.call(root.querySelectorAll('*'), n => n._back && n._back()); }

// AniList: its sign-in is a browser page, so the phone signs in and sends it here.
function aniListCard(repaint) {
  const me = aniTokens();
  return h('div', { style: 'margin-bottom:30rem' }, [
    h('div.row', { 'data-row': '1', style: 'align-items:center' }, [
      h('div', { bg: 'https://www.google.com/s2/favicons?sz=64&domain=anilist.co', style: 'width:44rem;height:44rem;border-radius:10rem;background-size:contain;background-repeat:no-repeat;background-position:center' }),
      h('div', { style: 'width:360rem;padding:0 16rem' }, [h('div.t-title.bold', { text: 'AniList' }), h('div.t-meta' + (me ? '.good' : '.faint'), { text: me ? 'Connected as ' + me.name : 'Anime only · signed in from your phone' })]),
      me ? tvButton('Disconnect', () => { aniSave(null); repaint(); }, { icon: 'link' }) : null
    ]),
    me ? null : phoneKey('AniList sign-in', aniSignInFrom, { label: 'Sign in with phone', app: 'Send AniList sign-in from Watchly on this phone', asks: 'anilist', done: repaint })
  ]);
}

/* ---------- Settings → Media servers (Sources.kt): beside Addons, another place streams come from ---------- */
function serversPage() {
  const list = h('div'), form = h('div'), plex = h('div');
  const address = field('Server address', { icon: 'server' }), user = field('Username', { icon: 'user' }), password = field('Password', { icon: 'lock', secret: true, onSubmit: signIn });
  address.style.flex = '1.3'; user.style.flex = password.style.flex = '1';
  address.style.minWidth = user.style.minWidth = password.style.minWidth = '0';
  const go = tvButton('Add server', signIn, { icon: 'plus' });
  const note = h('div.t-meta', { style: 'margin-top:10rem' });
  let busy = false, pin = null, run = 0, plexNote = '';
  function paintList() {
    // As addonsList: the same button is in focus after, or the last one left when its row has gone.
    const at = list.contains(document.activeElement) ? Array.prototype.indexOf.call(list.querySelectorAll('.f'), document.activeElement) : -1;
    swap(list, servers.map(s => h('div.addon', { 'data-row': '1' }, [
      siteLogo(SERVER_KINDS[s.kind][1]),
      h('div.info', null, [h('div.t-label.semi.one' + (s.on ? '' : '.faint'), { text: s.name }), h('div.t-meta.faint.one', { text: [SERVER_KINDS[s.kind][0], s.user].filter(Boolean).join('   ·   ') })]),
      tvButton(s.on ? 'On' : 'Off', () => { saveServers(servers.map(x => x.id === s.id ? Object.assign({}, x, { on: !x.on }) : x)); paintList(); }, { icon: s.on ? 'circle-check' : 'circle' }),
      tvButton('Remove', () => { s.libraries.forEach(l => store.set('k.server:' + s.id + '|' + l.id, null)); saveServers(servers.filter(x => x.id !== s.id)); paintList(); }, { icon: 'trash-2' })
    ])));
    if (at >= 0) { const all = list.querySelectorAll('.f'); TV.focus(all[Math.min(at, all.length - 1)] || address); }
  }
  function say(text, wait) { busy = !!wait; note.textContent = tr(text); go.querySelector('span').textContent = tr(busy ? 'Signing in…' : 'Add server'); }
  function signIn() {
    if (busy) return;
    say('', true);
    serverSignIn(address.input.value, user.input.value, password.input.value).then(s => {
      address.input.value = user.input.value = password.input.value = '';
      say('Added ' + s.name); paintList();
    }, e => say(e.message));
  }
  function stop() { run++; pin = null; }
  function signInToPlex() {
    plexNote = ''; stop();
    const mine = run, over = e => { if (mine === run) { stop(); plexNote = e.message; paintPlex(); } };
    pin = {}; paintPlex();
    startPlex().then(p => {
      if (mine !== run) return;
      pin = p; paintPlex();
      return awaitPlex(p, () => mine === run).then(l => { if (l) { paintList(); over({ message: 'Added ' + l.map(s => s.name).join(', ') }); } });
    }).catch(over);
  }
  function paintPlex() {
    const had = plex.contains(document.activeElement);
    swap(plex, [
      h('div.row', { 'data-row': '1' }, tvButton(pin ? 'Cancel' : 'Sign in with Plex', () => { if (pin) { stop(); paintPlex(); } else signInToPlex(); }, { icon: pin ? 'x' : 'smartphone' })),
      pin && pin.page ? h('div.qrbox', { style: 'margin-top:16rem' }, [QR.canvas(pin.page, 208), h('div', { style: 'max-width:520rem;margin-left:24rem' }, [
        h('div.t-meta.muted', { text: 'Scan with your phone\'s camera and sign in on Plex\'s own page.' }), h('div.t-meta.faint', { text: 'Waiting for your approval…', style: 'margin-top:8rem' })])]) : null,
      plexNote ? h('div.t-meta', { text: plexNote, style: 'margin-top:10rem' }) : null
    ]);
    if (had) TV.focus(plex.querySelector('.tvbtn'));
    if (pin && pin.page) TV.reveal(plex);
  }
  add(form, [h('div.row', { 'data-row': '1', style: 'gap:12rem;max-width:860rem;margin-bottom:14rem' }, [address, user, password]), h('div.row', { 'data-row': '1' }, go),
    phoneKey('media server sign-in', t => { const o = JSON.parse(t); return serverSignIn(o.address, o.user, o.password).then(s => { say('Added ' + s.name); paintList(); return 'Added ' + s.name + ' on the TV. You can close this page.'; }); },
      { label: 'Sign in with your phone', login: true }), note]);
  paintList(); paintPlex();
  plex._stop = stop;
  plex._back = () => { if (!pin) return false; stop(); paintPlex(); return true; };
  return [
    section('Media servers', 'Films and series on your own server play straight from it, among a title\'s other sources, and its libraries are rows on Home. Your sign-in stays on this TV.', list),
    section('Jellyfin or Emby', '', form),
    section('Plex', 'You sign in on Plex\'s own page, and come back here.', plex)
  ];
}
/* ---------- Settings → Plugins (Sources.kt) ---------- */
function pluginsPage() {
  const repos = h('div'), note = h('div.t-meta', { style: 'margin-top:10rem' });
  const link = field('https://…/manifest.json', { width: 420, onSubmit: () => addIt() });
  const go = tvButton('Add repository', () => addIt(), { icon: 'plus' });
  let busy = false;
  function say(text, wait) { busy = !!wait; note.textContent = tr(text); go.querySelector('span').textContent = tr(busy ? 'One moment…' : 'Add repository'); }
  function work(job, done) {
    if (busy) return;
    say('One moment…', true);
    job().then(r => { say(done(r)); paint(); }, e => say(e.message));
  }
  function addIt() { work(() => addPlugins(link.input.value), r => { link.input.value = ''; return 'Added ' + r.name; }); }
  function paint() {
    const at = repos.contains(document.activeElement) ? Array.prototype.indexOf.call(repos.querySelectorAll('.f'), document.activeElement) : -1;
    swap(repos, pluginSaved.repos.map(r => section(r.name, [r.version && 'v' + r.version, host(r.url)].filter(Boolean).join('   ·   '), r.plugins.map(p => {
      const on = pluginSaved.off.indexOf(p.id) < 0;
      return h('div.addon', { 'data-row': '1' }, [
        h('div.info', null, [h('div.t-label.semi.one' + (on ? '' : '.faint'), { text: p.name }), p.about ? h('div.t-meta.faint.one', { text: p.about }) : null]),
        tvButton(on ? 'On' : 'Off', () => { togglePlugin(p.id); paint(); }, { icon: on ? 'circle-check' : 'circle' })
      ]);
    }).concat([h('div.row', { 'data-row': '1' }, [
      tvButton('Update', () => work(() => addPlugins(r.url), x => 'Updated ' + x.name), { icon: 'refresh-cw' }),
      tvButton('Remove', () => { removePlugins(r.url); paint(); }, { icon: 'trash-2' })
    ])]))));
    if (at >= 0) { const all = repos.querySelectorAll('.f'); TV.focus(all[Math.min(at, all.length - 1)] || link); }
  }
  paint();
  return [
    section('Add a repository', 'Plugins made for Nuvio find streams too, beside your addons. Watchly comes with none. They are other people\'s code: add only repositories you trust.', [
      h('div.row', { 'data-row': '1', style: 'gap:14rem' }, [link, go]),
      phoneKey('repository link', t => addPlugins(t).then(r => { say('Added ' + r.name); paint(); return 'Added ' + r.name; }), { several: true }), note]),
    repos
  ];
}
function siteLogo(domain) { return h('div', { bg: siteIcon(domain), style: 'width:40rem;height:40rem;flex:none;border-radius:10rem;background-size:contain;background-repeat:no-repeat;background-position:center' }); }

function trackerCard(t) {
  const box = h('div', { style: 'margin-bottom:30rem' });
  let code = null, note = '', run = 0;
  function stop() { run++; code = null; }
  function connect() {
    note = ''; stop();
    const mine = run;
    t.start().then(c => {
      if (mine !== run) return;
      code = c; paint();
      return t.await(c, () => mine === run).then(ok => { if (mine !== run) return; code = null; if (!ok) note = 'That didn’t go through — connect again for a new code.'; paint(); });
    }).catch(e => { if (mine === run) { code = null; note = e.message || 'Couldn’t reach ' + t.name + '.'; paint(); } });
  }
  function paint() {
    const on = t.connected();
    const status = !t.clientId ? 'Not set up in this build' : on ? 'Connected' : code ? 'Waiting for your approval…' : 'Not connected';
    const had = box.contains(document.activeElement);
    swap(box, [
      h('div.row', { 'data-row': '1', style: 'align-items:center' }, [
        h('div', { bg: 'https://www.google.com/s2/favicons?sz=64&domain=' + t.site, style: 'width:44rem;height:44rem;border-radius:10rem;background-size:contain;background-repeat:no-repeat;background-position:center' }),
        h('div', { style: 'width:360rem;padding:0 16rem' }, [h('div.t-title.bold', { text: t.name }), h('div.t-meta' + (on ? '.good' : '.faint'), { text: status })]),
        t.clientId ? tvButton(on ? 'Disconnect' : code ? 'Cancel' : 'Connect', () => { if (on) t.disconnect(); else if (code) stop(); else return connect(); paint(); },
          { icon: on ? 'link' : code ? 'x' : 'smartphone' }) : null
      ]),
      code ? h('div.qrbox', { style: 'margin-top:16rem' }, [QR.canvas(code.full, 168), h('div', { style: 'max-width:520rem;margin-left:24rem' }, [
        h('div.t-meta.faint', { text: 'Scan with your phone\'s camera and approve, or enter this code on ' + code.uri.replace(/^https?:\/\//, '') }),
        h('div.code', { text: code.user }),
        h('div.t-meta.faint', { text: 'This page notices by itself once you’ve approved.' })
      ])]) : null,
      note ? h('div.t-meta.faint', { text: note, style: 'margin-top:10rem' }) : null
    ].filter(Boolean));
    if (had) TV.focus(box.querySelector('.tvbtn'));
    if (code) TV.reveal(box); // its QR whole, as phoneKey's
  }
  paint();
  box._stop = stop;
  box._back = () => { if (!code) return false; stop(); paint(); return true; };
  return box;
}

// [only]: one of its pages, opened over a title; Back returns to the title.
function settingsPage(only) {
  let page = only || null, query = '', opened = null, shown;
  const body = h('div');
  const el = h('div', null, vscroll(h('div.pagebody', null, body)));
  const view = { el, first: () => body.querySelector('[data-first]') || body.querySelector('.srow, .tvbtn') || body.querySelector('.f'), onBack: null, onClose: stopAll };
  function stopAll() { Array.prototype.forEach.call(body.querySelectorAll('*'), n => { if (n._stop) n._stop(); }); }
  function entry(ic, title, hint, words, go) { return { ic, title, hint, words: words || '', go }; }
  function groups() {
    return (newVersion ? [[entry('download', 'Update available', 'Version ' + newVersion, 'new version upgrade', () => open('Update available'))]] : []).concat([
      [entry('user', 'Account','Profile, PIN, Stremio and Nuvio', 'lock sign in login', () => open('Account')),
        entry('users', 'Switch profile', 'Change to a different profile', '', () => switchProfile())],
      [entry('palette', 'Appearance', 'Accent colour and home screen genres', 'theme language accent colour tint title page background cinematic artwork spoilers hide watched stories rows order rearrange continue watching', () => open('Appearance')),
        entry('chart-no-axes-column', 'Your stats', 'Hours watched, favourites and streaks', 'statistics hours', () => open('Your stats'))],
      [entry('radio', 'Streaming', 'Buffer and trackers', 'cache magnet torrent engine source quality largest size filter cam 4k 1080p', () => open('Streaming')),
        entry('play', 'Playback', 'Languages and subtitle style', 'subtitles audio font content warnings still watching skip intro', () => open('Playback')),
        Party.available() && !kidsOn() ? entry('popcorn', 'Watch party', 'Join one, and how yours runs', 'together friends group sync invite', () => open('Watch party')) : null,
        kidsOn() ? null : entry('puzzle', 'Addons', 'Where streams and subtitles come from', 'stremio debrid', () => open('Addons')),
        kidsOn() ? null : entry('server', 'Media servers', servers.map(s => s.name).join(' · ') || 'Play from your own Jellyfin, Emby or Plex', 'jellyfin emby plex library nas home', () => open('Media servers')),
        kidsOn() ? null : entry('blocks', 'Plugins', pluginSaved.repos.map(r => r.name).join(' · ') || 'Find streams with Nuvio plugins', 'nuvio repository scrapers providers streams', () => open('Plugins'))].filter(Boolean),
      [entry('link', 'Integrations', 'Simkl, MDBList and AniList', 'tracking watched sync anime', () => open('Integrations')),
        entry('key', 'Services', 'SubDL and TorBox keys', 'debrid subtitles api key', () => open('Services')),
        entry('gamepad-2', 'Phone remote', 'Control this TV and type on it from Watchly on your phone', 'remote control keyboard typing pair qr scan', () => open('Phone remote')),
        // It replaces the library and the addons: not a kids profile's to do.
        pstore.who.guest || kidsOn() ? null : entry('smartphone', 'Copy from phone', 'Settings, lists and history from Watchly on your phone', 'backup restore import transfer', () => open('Copy from phone'))].filter(Boolean),
      TV.platform === 'browser' ? null : [entry('refresh-cw', 'Check for updates', 'You have version ' + KEY.VERSION, 'new version upgrade', () => findUpdate().then(
        v => v ? open('Update available') : toast('You\'re on the latest version'), () => toast('Couldn\'t check for updates')))],
      [entry('globe', 'Watchly website', 'Downloads for every device, and how Watchly works', 'site download homepage', () => open('Watchly website'))],
      [entry('scale', 'Legal notice', 'Watchly is a media player only', 'disclaimer copyright dmca', () => open('Legal notice')),
        entry('shield', 'Privacy policy', 'What stays here and what is sent', 'data', () => open('Privacy policy')),
        entry('file-text', 'Terms and conditions', 'The rules for using Watchly', 'agreement licence', () => open('Terms and conditions'))],
      NOTES[KEY.VERSION] ? [entry('star', 'What\'s new', 'New in version ' + KEY.VERSION, 'update changelog release notes features', () => whatsNew())] : null
    ].filter(Boolean));
  }
  function open(p) { opened = p; page = p; paint(); }
  view.onBack = () => { if (only) return closeQr(el); if (page) { stopAll(); page = null; paint(); return true; } return false; };
  function paint() {
    stopAll();
    const s = settings();
    const onOff = k => options([true, false], s[k], v => v ? 'On' : 'Off', v => setSettings({ [k]: v }));
    // The same page again: the remote stays where it was on it.
    const held = shown === page && body.contains(document.activeElement) && document.activeElement.closest('.f');
    const at = held ? Array.prototype.indexOf.call(body.querySelectorAll('.f'), held) : -1;
    shown = page;
    const kids = [];
    if (!page) {
      kids.push(h('div.t-display', { text: 'Settings' }));
      kids.push(h('div.t-meta.faint', { text: 'Version ' + (KEY.VERSION || '') + ' for ' +(TV.platform === 'tizen' ? 'Samsung' : TV.platform === 'webos' ? 'LG' : 'the web'), style: 'margin-top:4rem' }));
      kids.push(h('div.t-meta.faint', { text: 'This product uses the TMDB API but is not endorsed or certified by TMDB.', style: 'margin:2rem 0 18rem;font-size:11rem' }));
      const f = field('Search settings', { icon: 'search', value: query, onInput: v => { query = v; paintList(); } });
      f.style.maxWidth = '760rem'; f.style.marginBottom = '14rem';
      kids.push(f);
      const listBox = h('div');
      kids.push(listBox);
      const paintList = () => {
        const q = query.trim().toLowerCase();
        const gs = groups();
        const shown = q ? [[].concat.apply([], gs).filter(e => (e.title + ' ' + e.hint + ' ' + e.words).toLowerCase().indexOf(q) >= 0)].filter(g => g.length) : gs;
        swap(listBox, shown.length ? shown.map(g => h('div.sgroup', null, g.map(e => h('button.f.fx.ring.srow', { onclick: e.go, 'data-first': e.title === (opened || gs[0][0].title) || null }, [
          h('div.box', null, icon(e.ic, 20)), h('div.txt', null, [h('div.tt', { text: e.title }), h('div.hh', { text: e.hint })])
        ])))) : h('div.t-meta.faint', { text: 'No settings match', style: 'margin:0 0 12rem 4rem' }));
      };
      paintList();
    } else {
      kids.push(h('div.row', { style: 'margin-bottom:24rem;gap:18rem' }, [tvButton(only ? 'Back' : 'Settings', () => only ? closePage(view.layer) : view.onBack(), { icon: 'arrow-left', first: true }), h('div.t-display', { text: page })]));
      if (page === 'Account') {
        kids.push(stremioCard(false));
        kids.push(nuvioCard());
        const me = pstore.who;
        kids.push(section('Profile', me.guest ? 'Guest keeps nothing — history and My List go when the app closes.' : 'Library, My List and resume points belong to this profile.',
          h('div.row', { style: 'gap:16rem' }, [avatar(me, 44), tvButton('Watching as ' + me.name + ' — switch', () => switchProfile(), { icon: 'users' })])));
        if (!me.guest) kids.push(pinSection());
      }
      if (page === 'Appearance') {
        const row = h('div.accents', { 'data-row': '1' });
        // How light a colour looks (Color.luminance on Android): the tick on a light one is dark.
        const light = c => [.2126, .7152, .0722].reduce((n, part, i) => n + part * Math.pow(parseInt(c.substr(1 + i * 2, 2), 16) / 255, 2.2), 0) > .5;
        // A colour of the viewer's own comes from the phone, and only then has a swatch.
        (ACCENTS.some(a => a[1] === (s.accent || '')) ? ACCENTS : [['Custom', s.accent]].concat(ACCENTS)).forEach(a => {
          const c = a[1] || '#E50914', on = (s.accent || '') === a[1];
          const b = h('button.f.fx.accent' + (on ? '.on' : ''), { onclick: () => { setSettings({ accent: a[1] }); paint(); } }, [
            h('div.sw', { style: on ? 'border-color:' + c : null }, h('i', { style: 'background:' + c }, on ? icon('check', 22) : null)), h('div.nm', { text: a[0] })]);
          if (on) row._last = b;
          if (on) b.querySelector('svg').style.color = light(c) ? '#141414' : '#fff';
          row.appendChild(b);
        });
        const own = LANGUAGES[String(navigator.language || 'en').slice(0, 2).toLowerCase()] || 'English';
        kids.push(section('App language', 'Watchly\'s words in your language. Titles and descriptions come from the catalogues as they are.',
          h('div.chiprow', { 'data-row': '1' }, chip(pickedLanguage() ? LANGUAGES[pickedLanguage()] : tr('Device language') + '  ·  ' + own, true, () => {
            sheet('App language', [{ value: '', label: 'Device language', hint: own }].concat(Object.keys(LANGUAGES).map(k => ({ value: k, label: LANGUAGES[k], hint: ENGLISH_NAMES[k] }))), pickedLanguage(), v => {
              store.set('language', v || null);
              loadLanguage().then(() => refreshTab());
            });
          }, { icon: 'languages' }))));
        kids.push(section('Accent colour', 'The colour of buttons, highlights and progress bars, in place of the red.', row));
        const BEHIND = { cinematic: ['Cinematic', 'A soft, blurred copy of the title\'s picture behind the page.'], art: ['Colours from artwork', 'The page takes on the colours of its picture.'], plain: ['Plain', 'The theme\'s own background.'] };
        const behind = s.cinematic ? 'cinematic' : s.artTint ? 'art' : 'plain', about = h('div.t-meta.faint', { text: BEHIND[behind][1], style: 'margin-top:10rem' });
        kids.push(section('Title page', 'What sits behind a film or series\' page.', [options(Object.keys(BEHIND), behind, k => BEHIND[k][0], k => {
          setSettings({ cinematic: k === 'cinematic', artTint: k === 'art' });
          about.textContent = tr(BEHIND[k][1]);
        }), about]));
        kids.push(section('Tint the pages', 'Backgrounds and cards take on a little of the accent colour too.', onOff('tintPages')));
        kids.push(section('Hide spoilers', 'Episodes you haven’t begun keep their picture blurred, and their name and story hidden.', onOff('hideSpoilers')));
        kids.push(section('Hide watched titles', 'Films you\'ve seen and series you\'ve started are left out as you browse. Search and your Library still show them.', onOff('hideWatched')));
        kids.push(section('Stories in your language', 'What a film or episode is about, and episodes’ names, where TMDB has them translated.', onOff('localDetails')));
        kids.push(section('Home screen rows', 'Move rows up or down, or switch them off. Each profile keeps its own.',
          tvButton('Edit Home', () => { showTab('Home'); tabLayer.view.edit(); }, { icon: 'settings-2' })));
        kids.push(section('Genres on the home screen', 'Leave all off to build the home screen from what you have watched.', h('div.chips', { style: 'max-width:900rem' }, GENRES.map(g => {
          const on = s.genres.indexOf(g) >= 0;
          return chip(g, on, () => { setSettings({ genres: on ? s.genres.filter(x => x !== g) : GENRES.filter(x => x === g || s.genres.indexOf(x) >= 0) }); paint(); }, { icon: on ? 'check' : null });
        }))));
      }
      if (page === 'Your stats') kids.push(statsView());
      if (page === 'Watch party') partySettings(paint).forEach(k => kids.push(k));
      if (page === 'Integrations') {
        kids.push(h('div.t-meta.faint', { text: 'What you finish here is marked watched on your accounts, and what they have watched shows here. You approve on your phone or computer, so your password never comes to Watchly.', style: 'margin-bottom:24rem;max-width:760rem' }));
        TRACKERS.forEach(t => kids.push(trackerCard(t)));
        kids.push(aniListCard(paint));
      }
      if (page === 'Streaming') {
        kids.push(section('Source quality', 'Switch off what you never want to be offered. CAM is a film recorded in a cinema; Other doesn\'t say what it is.', h('div.chiprow', { 'data-row': '1' }, GRADES.map(g => {
          const off = s.hiddenGrades.indexOf(g) >= 0;
          return chip(g, !off, () => { setSettings({ hiddenGrades: GRADES.filter(x => (x === g) !== (s.hiddenGrades.indexOf(x) >= 0)) }); paint(); }, { icon: off ? null : 'check' });
        }))));
        kids.push(section('Largest source', 'Bigger files are left out. One whose size isn\'t known still shows, and so do your own media server\'s files.',
          options(SIZE_CAPS, s.maxSourceGb, v => v ? v + ' GB' : 'Any size', v => setSettings({ maxSourceGb: v }))));
        // Only what this TV has room for. Where that is no more than Auto takes, or can't be told, there is nothing to pick.
        const storage = h('div');
        kids.push(storage);
        TV.service().then(base => TV.getJSON(base + '/storage', 5000)).then(r => {
          const caps = [0].concat([1024, 2048, 4096].filter(mb => mb > r.auto && mb <= r.most));
          if (caps.length > 1) swap(storage, section('Storage for one film', 'How much of a film may sit on this TV at once. When it fills, what you\'ve watched is let go to make room.',
            options(caps, caps.filter(mb => mb <= s.cacheCapMb).pop(), mb => mb ? mb / 1024 + ' GB' : tr('Auto') + (r.auto ? '  ·  ' + r.auto + ' MB' : ''), mb => setSettings({ cacheCapMb: mb }))));
        }, () => {});
        kids.push(section('Buffer before playing', 'Larger starts slower but is steadier on a weak swarm.', options([1, 4, 8, 16], s.prepareMb, v => v + ' MB', v => setSettings({ prepareMb: v }))));
        kids.push(section('Extra trackers', 'Attach public trackers to bare magnet links so they resolve faster.', options([true, false], s.addTrackers, v => v ? 'On' : 'Off', v => setSettings({ addTrackers: v }))));
        const status = h('div.t-meta', { text: 'Checking…' });
        TV.service().then(base => TV.getJSON(base + '/stats', 3000)).then(st => { status.textContent = tr(st.open ? 'Running — ' + st.peers + ' peers on the open film' : 'Ready'); }, e => { status.textContent = e.message; });
        kids.push(section('Torrent engine', 'Watchly’s own engine runs on this TV and streams from peers as the film plays.', status));
      }
      if (page === 'Playback') {
        kids.push(section('Faster start', 'While a title\'s page is open, the video Play would open starts loading, so it begins almost at once.', onOff('warmUp')));
        kids.push(section('Are you still watching?', 'After three episodes in a row with nobody touching the player, it asks before going on.', onOff('stillWatching')));
        kids.push(section('Content warnings', 'As a film or episode starts: its age rating, and how much violence, language and the like viewers say it has.', onOff('contentWarnings')));
        kids.push(section('Skip intro', 'Where an episode\'s intro is known, jump past it by itself instead of showing the Skip intro button. Once per episode — rewind to watch it.',
          options([true, false], s.autoSkipIntro, v => v ? 'Automatically' : 'Show the button', v => setSettings({ autoSkipIntro: v }))));
        const langs = h('div.chiprow', { 'data-row': '1' }, [
          chip('Audio: ' + (s.audioLang ? langName(s.audioLang) : 'file’s default'), !!s.audioLang, () => pickLang('audio')),
          chip('Subtitles: ' + (s.subLang ? langName(s.subLang) : 'off'), !!s.subLang, () => pickLang('subs')),
          // Only once there is a first for it to stand in for.
          s.subLang ? chip('If missing: ' + (s.subLang2 ? langName(s.subLang2) : 'off'), !!s.subLang2, () => pickLang('subs2')) : null
        ]);
        kids.push(section('Languages', 'A matching track comes on by itself when a video opens; picking one yourself wins. Online subtitle search looks in the subtitle language.', langs));
        const st = s.subtitles;
        const sub = patch => setSettings({ subtitles: Object.assign({}, settings().subtitles, patch) });
        const colours = h('div.chiprow', { 'data-row': '1', style: 'margin-top:10rem' }, [
          chip('White', !st.yellow, () => { sub({ yellow: false }); paint(); }),
          chip('Yellow', st.yellow, () => { sub({ yellow: true }); paint(); }),
          chip('Box behind', st.box, () => { sub({ box: !st.box }); paint(); })
        ]);
        colours._last = colours.children[st.yellow ? 1 : 0];
        // The box takes the place of an edge.
        const edges = st.box ? null : options(Object.keys(SUB_EDGES), st.edge, v => SUB_EDGES[v], v => sub({ edge: v }));
        if (edges) edges.style.marginTop = '10rem';
        kids.push(section('Subtitle style', 'Size, colour and a box behind the words.', [
          options(Object.keys(SUB_SIZES), st.size, v => v.charAt(0).toUpperCase() + v.slice(1), v => sub({ size: v })), colours, edges]));
        kids.push(section('Subtitle position', 'How far up the picture the words sit.', options(Object.keys(SUB_RAISES).map(Number), st.raise, v => SUB_RAISES[v], v => sub({ raise: v }))));
        kids.push(section('Subtitle font', '', options(Object.keys(SUB_FONTS), st.font, v => SUB_FONTS[v], v => sub({ font: v }))));
        kids.push(section('Hide sound descriptions', 'Leaves out what is there for those who can’t hear, such as [door creaks] and who is speaking.', onOff('hideSounds')));
        kids.push(section('Picture', 'How the film fills the screen. The last one picked in the player is kept for every film.', options(SCALES.map(x => x[0]), s.playerScale, v => SCALES.filter(x => x[0] === v)[0][1], v => setSettings({ playerScale: v }))));
      }
      if (page === 'Addons') {
        kids.push(section('Your addons', 'Add an addon by its link — a public one, your debrid service’s, or your own media server’s. Watchly comes with none.', addonsList()));
        kids.push(section('From your phone', 'Watchly on your phone sends its whole list, or paste one addon link there.',
          phoneKey('addon link', t => /^\s*\[/.test(t) ? importAddonLinks(t) : addAddon(t).then(a => 'Added ' + a.name + '.'),
            { label: 'Copy addons from phone', app: 'Copy all addons from Watchly on this phone', several: true, done: paint })));
      }
      if (page === 'Media servers') serversPage().forEach(k => kids.push(k));
      if (page === 'Plugins') pluginsPage().forEach(k => kids.push(k));
      if (page === 'Services') {
        kids.push(keySection('SubDL', subdlKey, setSubdlKey, 'Your SubDL API key', 'SubDL key',
          'A free key from subdl.com adds its subtitles to Find subtitles. It stays on this TV.',
          'Saved on this TV — Find subtitles searches SubDL too. Enter another to replace it.', null));
        kids.push(keySection('TorBox', torboxKey, setTorboxKey, 'Your TorBox API key', 'TorBox key',
          'A TorBox account plays what it has cached straight from its servers — no peers to wait for. Releases it has show "Instant". The key is on torbox.app under Settings.',
          'Saved on this TV — cached releases play from TorBox. Enter another to replace it.', torboxAccount));
      }
      if (page === 'Phone remote') kids.push(Remote.page());
      if (page === 'Watchly website') {
        const site = DOWNLOADS.replace('#download', '');
        kids.push(h('div.qrbox', { style: 'margin-top:16rem' }, [QR.canvas(site, 168), h('div', { style: 'max-width:520rem;margin-left:24rem' }, [
          h('div.t-meta.faint', { text: 'Scan this with your phone, or open this address in a browser' }),
          h('div.t-title.bold', { text: site.replace('https://', '').replace(/\/$/, ''), style: 'margin:8rem 0' })
        ])]));
      }
      if (page === 'Update available') {
        kids.push(h('div.t-title.bold', { text: 'Version ' + newVersion }));
        kids.push(h('div.qrbox', { style: 'margin-top:16rem' }, [QR.canvas(DOWNLOADS, 168), h('div', { style: 'max-width:520rem;margin-left:24rem' }, [
          h('div.t-meta.faint', { text: 'A TV can’t install it by itself. Scan this, or on a computer go to' }),
          h('div.t-title.bold', { text: DOWNLOADS.replace('https://', '').replace('/#download', ''), style: 'margin:8rem 0' }),
          h('div.t-meta.faint', { text: 'Download the file for this TV and install it the way you installed this one.' })
        ])]));
      }
      if (page === 'Copy from phone') {
        kids.push(h('div.t-meta.faint', { text: 'Brings this profile\'s history, resume points, lists, searches, addons and every setting from Watchly on your phone, replacing what is here. The SubDL and TorBox keys stay put — they are not sent.', style: 'margin-bottom:10rem;max-width:760rem' }));
        kids.push(h('div.t-meta.faint', { text: 'The same page saves a backup of this TV to your phone, and restores one from a file. It opens in Watchly on any device, and holds your addon links: keep it to yourself.', style: 'margin-bottom:10rem;max-width:760rem' }));
        kids.push(phoneKey('backup', t => 'Copied from your phone (' + restoreBackup(t) + ' kinds of data). You can close this page.',
          { label: 'Show QR code', app: 'Copy everything from Watchly on this phone', all: true, backup: exportBackup, done: () => { applyAccent(); toast('Copied from your phone'); } }));
      }
      if (page === 'Legal notice' || page === 'Privacy policy' || page === 'Terms and conditions') {
        if (page === 'Privacy policy') kids.push(section('Count this device', 'On days you open Watchly, it adds one to a total of devices in each country. No ID is sent, and nothing about what you watch.', options([true, false], !store.get('count-off', false), v => v ? 'On' : 'Off', v => { store.set('count-off', v ? null : true); })));
        const box = h('div.legal');
        kids.push(box);
        loadLegal().then(j => {
          const key = page === 'Legal notice' ? 'notice' : page === 'Privacy policy' ? 'privacy' : 'terms';
          swap(box, legalText(j, key));
        });
      }
    }
    swap(body, kids);
    if (at >= 0) { const all = body.querySelectorAll('.f'); TV.focus(all[Math.min(at, all.length - 1)]); }
    refocus(view);
  }
  // A lock that anyone holding the remote could lift is no lock: changing or removing it asks for the PIN there is now.
  function pinSection() {
    const box = h('div');
    function paintPin() {
      const me = pstore.who, locked = !!me.pin;
      const four = placeholder => { const f = field(placeholder, { secret: true, digits: true, width: 180, onInput: v => { f.input.value = fourDigits(v); } }); return f; };
      const current = four('• • • •'), pin = four('– – – –'), hint = field('Everyone can see it', { value: me.hint, width: 460 }); // the one there is: only the PIN may be meant to change
      hint.input.maxLength = 60;
      const shut = h('div.t-meta.danger', { style: 'margin-top:6rem' });
      const look = pinClock(me.id, shut, left => { shut.textContent = left ? tooManyTries(left) : ''; });
      // One try a press, and each counts, as on the way in: or this box would be the one to guess at.
      const unlocked = () => {
        if (!locked) return true;
        if (pinWaitLeft(me.id)) return false; // the line under the box says so
        if (tryPin(me.id, current.input.value)) return true;
        current.input.value = '';
        look();
        toast('That’s not the PIN');
        return false;
      };
      const set = (to, words) => { setPin(me.id, to, hint.input.value); toast(words); paintPin(); TV.focus(box.querySelector('.tvbtn')); };
      const label = (text, first) => h('div.t-over', { text, style: 'margin:' + (first ? 0 : 14) + 'rem 0 6rem' });
      const remove = locked ? tvButton('Remove PIN', () => {
        if (current.input.value.length !== 4) return toast('Enter the current PIN to remove it');
        if (unlocked()) set('', 'PIN removed');
      }, { icon: 'lock-open' }) : null;
      if (remove) remove.style.marginLeft = '10rem';
      if (locked) look();
      swap(box, section('Profile PIN', locked ? 'Asked for before this profile opens. Remove it to unlock.' : 'Four digits, asked for before this profile opens. A lock for a shared TV — not a password.', [
        locked ? [label('Current PIN', true), current, shut, label('New PIN')] : null, pin,
        label('Hint (optional)'), hint,
        h('div', { 'data-row': '1', style: 'display:flex;margin-top:16rem' }, [tvButton(locked ? 'Change PIN' : 'Set PIN', () => {
          const to = pin.input.value;
          if (locked && current.input.value.length !== 4) return toast('Enter the current PIN first');
          if (to.length !== 4) return toast('Enter four digits for the new PIN');
          if (hint.input.value.indexOf(to) >= 0) return toast('The hint can’t contain the PIN');
          if (unlocked()) set(to, 'PIN set for ' + me.name);
        }, { icon: 'lock' }), remove])
      ]));
    }
    paintPin();
    return box;
  }
  // A key for a service, typed with the remote or sent from the phone. check() → a Promise of the account line.
  function keySection(name, get, set, placeholder, what, hintOff, hintOn, check) {
    const has = !!get();
    const line = h('div.t-meta.faint', { style: 'margin-top:10rem' });
    if (has && check) { line.textContent = tr('Checking…'); check().then(t => { line.textContent = t; line.className = 't-meta good'; }, e => { line.textContent = e.message; line.className = 't-meta danger'; }); }
    const f = field(has ? '••••••••••••' : placeholder, { secret: true, width: 420, onSubmit: v => save(v) });
    function save(v) { if (!v.trim()) return; set(v); toast(name + ' key saved'); paint(); }
    return section(name, has ? hintOn : hintOff, h('div', null, [
      h('div.row', { 'data-row': '1', style: 'gap:14rem' }, [f, tvButton('Save key', () => save(f.input.value), { icon: 'check' }), has ? tvButton('Remove', () => { set(''); paint(); }, { icon: 'trash-2' }) : null]),
      has && check ? line : null,
      phoneKey(what, k => { set(k); return check ? check().then(t => 'Saved — your ' + what + ' is on the TV now (' + t + '). You can close this page.') : 'Saved — your ' + what + ' is on the TV now. You can close this page.'; }, { done: paint })
    ]));
  }
  function pickLang(which) {
    const key = { audio: 'audioLang', subs: 'subLang', subs2: 'subLang2' }[which];
    sheet({ audio: 'Audio language', subs: 'Subtitle language', subs2: 'Second subtitle language' }[which],
      [{ value: '', label: which === 'audio' ? 'The file’s default' : 'Off' }].concat(LANGS.map(l => ({ value: l[0], label: l[1] }))), settings()[key], v => { setSettings({ [key]: v }); paint(); });
  }
  function addonsList() {
    const box = h('div');
    // setup: a setup page to open on a phone, as a TV has no browser for it.
    let note = '', setup = null;
    function paintAddons() {
      const kids = addons.map((a, i) => h('div.addon', { 'data-row': '1' }, [
        h('div.info', null, [h('div.t-label.semi.one' + (a.on ? '' : '.faint'), { text: a.name }), h('div.t-meta.faint.one', { text: host(a.url) + '   ·   ' + addonOffers(a) })]),
        a.setup ? tvButton('Set up', () => { setup = setup === a.setup ? null : a.setup; settingUp = a.url; paintAddons(); }, { icon: 'settings-2' }) : null,
        tvButton(a.on ? 'On' : 'Off', () => { a.on = !a.on; saveAddons(); paintAddons(); }, { icon: a.on ? 'circle-check' : 'circle' }),
        tvButton('Up', () => { if (i > 0) { addons.splice(i - 1, 0, addons.splice(i, 1)[0]); saveAddons(); paintAddons(); } }, { icon: 'chevron-up' }),
        tvButton('Down', () => { if (i < addons.length - 1) { addons.splice(i + 1, 0, addons.splice(i, 1)[0]); saveAddons(); paintAddons(); } }, { icon: 'chevron-down' }),
        tvButton('Remove', () => { addons.splice(i, 1); saveAddons(); paintAddons(); }, { icon: 'trash-2' })
      ]));
      // Not its address in words: it can hold the viewer's key.
      if (setup) kids.push(h('div.qrbox', { style: 'margin:10rem 0 16rem' }, [QR.canvas(setup, 168), h('div.t-meta', { style: 'max-width:520rem;margin-left:24rem',
        text: 'Scan with your phone\'s camera to set the addon up there. Copy the link it gives you, then send it here with Copy addons from phone, below.' })]));
      const link = field('https://…/manifest.json', { width: 420, onSubmit: v => addIt(v) });
      kids.push(h('div.row', { style: 'margin-top:6rem;gap:14rem', 'data-row': '1' }, [link, tvButton('Add addon', () => addIt(link.input.value), { icon: 'plus' })]));
      if (note) kids.push(h('div.t-meta', { text: note, style: 'margin-top:10rem' }));
      const focusedText = box.contains(document.activeElement) ? [document.activeElement.textContent, Array.prototype.indexOf.call(box.querySelectorAll('.f'), document.activeElement)] : null;
      swap(box, kids);
      if (focusedText) { const all = box.querySelectorAll('.f'); TV.focus(all[Math.min(focusedText[1], all.length - 1)]); }
    }
    function addIt(v) {
      if (!v.trim()) return;
      note = 'Checking…'; paintAddons();
      addAddon(v).then(a => { note = 'Added ' + a.name + '.'; setup = null; paintAddons(); }, e => { note = e.message || 'Couldn’t add that addon.'; setup = e.setup || setup; paintAddons(); });
    }
    paintAddons();
    return box;
  }
  // StatsPage.kt: this year's hours month by month, the titles and genres watched most, and the runs of days. What this TV
  // timed, with what the accounts say was watched elsewhere; streaks and days stay this TV's own.
  function statsView() {
    const known = {}, log = watchLog(), now = Date.now(), ORANGE = '#F59E0B', BLUE = '#3B82F6', GREEN = '#22C55E', PINK = '#EC4899';
    entries().concat(shownList()).forEach(m => { known[m.id] = known[m.id] || m; });
    const played = {};
    entries().forEach(e => { played[e.id] = 1; });
    const all = withAccounts(log, watchedEverywhere(), played), here = watchStats(log, now), s = watchStats(all.log, now);
    const colours = ['var(--accent)', BLUE, GREEN, ORANGE, '#14B8A6', PINK], whole = Math.max(1, s.thisYear), most = Math.max.apply(null, s.byMonth.concat(1));
    const percent = n => Math.max(1, Math.min(100, Math.floor(n * 100 / whole))) + '%';
    const meter = (n, i) => h('div.meter', null, h('i', { style: 'width:' + Math.max(3, Math.min(100, n * 100 / whole)) + '%;background:' + colours[i % colours.length] }));
    // Each card takes the remote, so it scrolls down through them.
    const card = (title, ic, colour, kids) => [title ? h('div.sthead', { style: 'color:' + colour }, [icon(ic, 20), h('div.t-title.bold', { text: title })]) : null, h('button.f.fx.ring.stcard', null, kids)];
    const tile = (ic, colour, value, label) => h('div.sttile', { style: 'background:' + hexA(colour, 0.14) }, [
      h('div.ic', { style: 'color:' + colour + ';background:' + hexA(colour, 0.22) }, icon(ic, 18)), h('div.big.one', { text: value }), h('div.t-meta.one', { text: label })]);
    const fact = (label, value) => h('div.stfact', null, [h('div.t-label.muted', { text: label }), h('div.t-label.bold', { text: value })]);
    const month = new Date(now).getMonth(), genres = h('div');
    genreStats(all.log, s.titles).then(list => {
      if (list.length) add(genres, card('Favourite genres', 'clapperboard', 'var(--accent)', list.map((g, i) => h('div.stgenre', null, [
        h('div.ln', null, [h('i', { style: 'background:' + colours[i % colours.length] }), h('div.t-label.grow', { text: g[0] }), h('div.t-meta', { text: percent(g[1]) + '  ·  ' + hoursOf(g[1]) })]), meter(g[1], i)]))));
    });
    return h('div.statpage', null, [
      card(null, null, null, [h('div.stfirst', null, [
        h('div.grow', null, [h('div.t-meta.bold.accentc', { text: String(new Date(now).getFullYear()), style: 'letter-spacing:1.2rem' }), h('div.t-hero', { text: hoursOf(s.thisYear), style: 'margin-top:4rem' }),
          h('div.t-label.muted', { text: [tr('watched this year'), tr(s.shows + ' series'), tr(plural(s.films, 'film'))].join('  ·  ') })]),
        h('div.months', null, s.byMonth.map((n, i) => h('div' + (i === month ? '.now' : ''), null, [h('div.barbox', null, h('i', { style: 'height:' + (4 + 66 * n / most) + 'rem' })), h('b', { text: 'JFMAMJJASOND'[i] })])))]),
        s.allTime > 0 ? null : h('div.t-meta', { text: 'Watch something, and your stats start here.', style: 'margin-top:14rem' })]),
      h('div.sttiles', null, [tile('flame', ORANGE, String(here.streak), here.streak === 1 ? 'day streak' : 'days streak'), tile('calendar-days', BLUE, String(here.activeDays), here.activeDays === 1 ? 'day watched' : 'days watched'),
        tile('clock', GREEN, hoursOf(s.thisMonth), 'this month'), tile('crown', PINK, String(here.longest), 'longest streak')]),
      s.top.length ? card('Most watched', 'trophy', ORANGE, s.top.map((x, i) => {
        const t = all.log.titles[x[0]], type = t.k === 'tv' ? 'series' : 'movie', name = h('div.t-label.semi.one', { text: t.n });
        // An account's title may come with no name: Cinemeta has it.
        if (!t.n) getMeta(type, x[0]).then(m => { name.textContent = m.name; }, () => {});
        return h('div.sttop', null, [h('div.t-title.bold.n', { text: String(i + 1), style: i ? null : 'color:' + ORANGE }), h('div.pic.art', { bg: posterOf(known[x[0]] || { id: x[0] }) }),
          h('div.grow', null, [name, h('div.t-meta', { text: tr(type === 'series' ? 'Series' : 'Film') + '  ·  ' + hoursOf(x[1]) + '  ·  ' + tr(percent(x[1]) + ' of your year') }), meter(x[1], i)])]);
      })) : null,
      genres,
      card('Habits', 'trending-up', BLUE, [here.busiest ? fact('You watch most on', here.busiest) : null, fact('All time', hoursOf(s.allTime)),
        log.base > 0 ? h('div.t-meta.faint', { text: 'All time includes about ' + hoursOf(log.base) + ' from before this log began.', style: 'margin-top:8rem' }) : null,
        all.estimated > 0 ? h('div.t-meta.faint', { text: 'Includes about ' + hoursOf(all.estimated) + ' watched on your Stremio, Nuvio and tracker accounts, estimated at a typical film and episode length. Streaks and days watched count what this TV played.', style: 'margin-top:8rem' }) : null])
    ]);
  }
  paint();
  return view;
}
