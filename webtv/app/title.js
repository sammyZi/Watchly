// What a title's page has beside its sources, as TitleExtras.kt: trailers, reviews, who made it, stories in the viewer's language.
'use strict';

/* ---------- What TMDB and Cinemeta say of it (TmdbTitle.kt, Meta.kt) ---------- */
const YOUTUBE_ID = /^[A-Za-z0-9_-]{11}$/;
// A review without the marks it was written with: "**bold**", "<em>", "[a link](https://…)".
function plainReview(s) {
  return String(s || '').replace(/<[^>]{1,200}>/g, '').replace(/\[([^\]]+)\]\(\S+?\)/g, '$1').replace(/\*\*|__/g, '').replace(/\r/g, '').replace(/\n{3,}/g, '\n\n').trim();
}
// Of /movie or /tv with reviews and videos appended. A series by its network: its production companies are names nobody looks for.
function titleExtras(o, tv) {
  const seen = {}, all = x => (x && x.results) || [];
  const studios = ((tv ? o.networks : o.production_companies) || []).filter(s => s.name && !seen[s.id] && (seen[s.id] = 1)).slice(0, 6)
    .map(s => ({ id: s.id, name: s.name, logo: tmdbImage('w300', s.logo_path), network: tv }));
  const reviews = all(o.reviews).map(r => {
    const score = (r.author_details && r.author_details.rating) || 0;
    return { author: r.author || '', score: score > 0 ? score.toFixed(1).replace('.0', '') : '', text: plainReview(r.content), on: String(r.created_at || '').slice(0, 10) };
  }).filter(r => r.text);
  const videos = all(o.videos).filter(v => v.site === 'YouTube' && YOUTUBE_ID.test(v.key)), trailers = videos.filter(v => v.type === 'Trailer');
  const best = trailers.filter(v => v.official)[0] || trailers[0] || videos.filter(v => v.type === 'Teaser')[0];
  return { studios, reviews, trailer: best ? best.key : '' };
}
// Cinemeta's own: `trailerStreams` on newer records, `trailers` with clips mixed in on older ones; '' when it has none.
function trailerOf(m) {
  return [m.trailer].concat((m.trailerStreams || []).map(s => s.ytId), (m.trailers || []).filter(t => t.type === 'Trailer').map(t => t.source)).filter(id => YOUTUBE_ID.test(id))[0] || '';
}

/* ---------- Stories in the viewer's language (WatchOrders.kt's plot and episodeWords) ---------- */
// What TMDB is asked for; '' in English, which is what everything comes in, or with the setting off.
function wordsIn() {
  const tag = settings().localDetails ? languageTag() : 'en', theirs = { en: '', pt: 'pt-BR', zh: 'zh-CN' };
  return tag in theirs ? theirs[tag] : tag;
}
function tmdbPlot(imdb, type) {
  const lang = wordsIn(), tv = type === 'series';
  if (!lang || !isImdb(imdb)) return Promise.resolve(null);
  return kept('plot:' + imdb + ':' + lang, WEEK, () => tmdbIdOf(imdb, tv).then(id => id && tmdb((tv ? '/tv/' : '/movie/') + id + '?language=' + lang)).then(o => (o && o.overview) || null)).catch(() => null);
}
// A season's episodes by number, each { name, story }, '' where TMDB has none in the language.
function parseEpisodeWords(o) {
  const out = {};
  (o.episodes || []).forEach(e => {
    // Untranslated, it is named "Folge 5" or "第5話": the English name says more. (No \p{L} before Chrome 64.)
    const name = e.name || '', numbers = name.match(/\d+/g) || [];
    const bare = numbers.length === 1 && Number(numbers[0]) === e.episode_number && name.replace(/[\s\d!-/:-@[-`{-~·–—…、。]/g, '').length <= 8;
    out[e.episode_number] = { name: bare ? '' : name, story: e.overview || '' };
  });
  return out;
}
function episodeWords(imdb, season) {
  const lang = wordsIn();
  if (!lang || !isImdb(imdb)) return Promise.resolve({});
  return kept('words:' + imdb + ':' + season + ':' + lang, WEEK, () => tmdbIdOf(imdb, true).then(id => id ? tmdb('/tv/' + id + '/season/' + season + '?language=' + lang).then(parseEpisodeWords) : {})).catch(() => ({}));
}

/* ---------- The title's mark, with its network or first studio beside it ---------- */
// [known]: a Promise of the studios. The logo comes after the title's own: before, it would sit at the far side, then jump in.
function markAndStudio(m, known) {
  const row = h('div.dmark');
  row.appendChild(titleMark(m, 110, 440, null, img => {
    if (img && img.naturalWidth) img.style.width = Math.min(440, 110 * img.naturalWidth / img.naturalHeight) + 'rem'; // no wider than it is drawn
    known.then(studios => {
      const s = studios.filter(x => x.logo)[0];
      if (s) row.appendChild(h('button.f.fx.ring.markstudio', { onclick: () => openStudio(s) }, studioPlate(s)));
    });
  }));
  return row;
}

/* ---------- Rails ---------- */
function studioRail(studios) {
  return h('div.track.prow.tall', { 'data-row': '1' }, feedRow(h('div.in'), studios, s => h('button.f.fx.ring.studiocard', { onclick: () => openStudio(s) }, studioPlate(s))));
}
// What viewers wrote on TMDB; OK opens one to read it whole. Their words go in as they are: h() would look them up to translate.
function reviewRail(reviews) {
  return h('div.track.prow.tall', { 'data-row': '1' }, feedRow(h('div.in'), reviews, r => h('button.f.fx.ring.rvcard', { onclick: () => openReview(r) }, [reviewHead(r), asWritten('div.t-meta.muted', r.text)])));
}
function asWritten(tag, text) { const el = h(tag); el.textContent = text; return el; }
function reviewHead(r) {
  return h('div.rvhead', null, [asWritten('div.t-label.semi.one', r.author || tr('Someone')), r.score ? [icon('star', 16), h('div.t-meta.semi.white', { text: r.score + '/10' })] : null, r.on ? h('div.t-meta.faint.rvon', { text: r.on }) : null]);
}
// Up and down read on; Back leaves the remote on its card.
function openReview(r) {
  const text = h('div.in', null, asWritten('div.t-body.white', r.text)), box = h('div.rvtext', null, text);
  const read = way => slideTo(text, 'y', Math.max(0, Math.min((text._y || 0) + way * box.clientHeight * 0.4, text.scrollHeight - box.clientHeight)));
  const layer = { el: h('div.sheetwrap.rvwrap', { onwheel: e => read(e.deltaY > 0 ? 1 : -1) }, h('div.f.rvpage', null, [reviewHead(r), box])),
    onKey(k) { if (k === 'up' || k === 'down') read(k === 'up' ? -1 : 1); return k !== 'back'; } };
  openLayer(layer);
}

/* ---------- A trailer over the page: OK pauses, left and right go ten seconds, Back closes it ---------- */
const TRAILER_WAIT_MS = 15000; // for YouTube to show a sign of life, and then to begin. Calibration knob.
// YouTube plays only in a page with an address, and on a TV the app is files: the service on this TV serves the page (server.js's /trailer).
function openTrailer(id) {
  let base = '', frame = null, late = 0;
  const cover = h('button.f.trailerkeys', { onclick: () => ask('toggle') }); // over YouTube's page: the remote and the pointer stay the app's
  const el = h('div.trailer', null, [spinner(44), cover]);
  function ask(what) { if (frame) frame.contentWindow.postMessage(what, base); }
  function wait() { clearTimeout(late); late = setTimeout(elsewhere, TRAILER_WAIT_MS); }
  function elsewhere() {
    if (layers.indexOf(layer) < 0) return;
    closeLayer(layer);
    TV.youtube(id).catch(() => toast('This trailer only plays in YouTube, which isn’t on this TV.'));
  }
  function heard(e) {
    if (!frame || e.source !== frame.contentWindow || e.origin !== base) return;
    if (e.data === 'ready') wait();
    else if (e.data === 'playing') clearTimeout(late);
    else if (e.data === 'ended') closeLayer(layer);
    else if (e.data === 'refused') elsewhere();
  }
  const keep = () => setTimeout(() => { if (topLayer() === layer) TV.focus(cover); }); // should YouTube's page take the keys
  const layer = { el, onClose() { clearTimeout(late); window.removeEventListener('message', heard); window.removeEventListener('blur', keep); },
    onKey(k) {
      if (k === 'back') return false;
      if (k === 'stop') closeLayer(layer);
      else if (k === 'left' || k === 'rw') ask(-10);
      else if (k === 'right' || k === 'ff') ask(10);
      else if (k !== 'up' && k !== 'down') ask('toggle'); // OK, and the remote's play and pause
      return true;
    } };
  window.addEventListener('message', heard);
  window.addEventListener('blur', keep);
  openLayer(layer);
  TV.service().then(b => TV.getJSON(b + '/status').then(() => b)).then(b => {
    if (layers.indexOf(layer) < 0) return;
    base = b;
    frame = h('iframe', { src: b + '/trailer?v=' + id, allow: 'autoplay; encrypted-media', tabindex: '-1' });
    el.insertBefore(frame, cover);
    wait();
  }).catch(elsewhere);
}
