// The player, as Player.kt has it: Opening while the torrent's file list comes in, the loading ring until
// the first frame, then the top bar, the seek bar and the control row over the film, the ±10 s flash,
// the paused card, Up next, and the panels: audio & subtitles, sources, speed, stats.
'use strict';
let playing = null;
let sleepStep = 0, sleepT = 0;
const SLEEP = [0, 15, 30, 60, -1]; // minutes; -1 is "at the end of this episode"
const SCALES = [['fit', 'Best fit'], ['zoom', 'Zoom to fill'], ['stretch', 'Stretch'], ['16:9', '16:9'], ['4:3', '4:3'], ['original', 'Original']];

// The picture's fit, the one last picked kept for every film (the phone's playerScale).
function applyFit(f) {
  const v = document.getElementById('video');
  const W = window.innerWidth, H = window.innerHeight;
  const box = f === '16:9' ? [Math.min(W, H * 16 / 9), Math.min(H, W * 9 / 16)] : f === '4:3' ? [Math.min(W, H * 4 / 3), Math.min(H, W * 3 / 4)] : null;
  v.style.objectFit = { zoom: 'cover', stretch: 'fill', original: 'none', '16:9': 'fill', '4:3': 'fill' }[f] || 'contain';
  v.style.width = box ? box[0] + 'px' : '';
  v.style.height = box ? box[1] + 'px' : '';
  v.style.left = box ? (W - box[0]) / 2 + 'px' : '';
  v.style.top = box ? (H - box[1]) / 2 + 'px' : '';
  // Samsung: its player counts every screen as 1920×1080, and shows only where its object lies.
  TV.avplay(av => {
    const k = 1920 / W, obj = document.getElementById('avplay');
    ['width', 'height', 'left', 'top'].forEach(x => { obj.style[x] = v.style[x]; });
    try { av.setDisplayMethod(f === 'stretch' || box ? 'PLAYER_DISPLAY_MODE_FULL_SCREEN' : f === 'zoom' ? 'PLAYER_DISPLAY_MODE_CROPPED_FULL' : 'PLAYER_DISPLAY_MODE_LETTER_BOX'); } catch (e) { /* this set has fewer modes: letterbox stays */ }
    if (box) av.setDisplayRect(Math.round((W - box[0]) / 2 * k), Math.round((H - box[1]) / 2 * k), Math.round(box[0] * k), Math.round(box[1] * k));
    else av.setDisplayRect(0, 0, 1920, 1080);
  });
}

/* ---------- A release to a URL this TV can play ---------- */
function resolveStream(ctx, hit) {
  if (hit.direct) {
    const hints = hit.stream.behaviorHints || {}, want = hints.proxyHeaders && hints.proxyHeaders.request, name = hints.filename || hit.stream.url.split(/[?#]/)[0];
    // Headers its server wants with every request: the service sends them, as a TV's player can't.
    // A media server's gets its address of now, and the sign-in (servers.js).
    if (!want || !Object.keys(want).length) return signed(hit.stream.url).then(url => ({ url, name }));
    return TV.service().then(base => ({ url: base + '/link?h=' + enc(JSON.stringify(want)) + '&url=' + enc(hit.stream.url), name }));
  }
  if (hit.external) return Promise.reject(new Error('This one opens in another app.'));
  // Cached on TorBox: its servers, not the swarm. Anything it can't do falls back to the peers.
  if (torboxKey() && !TorBox.missing[hit.id]) return torboxLink(hit, ctx).then(l => l ? { url: l.url, torbox: true, file: { name: l.name, size: l.size } } : swarmStream(ctx, hit), e => { toast(e.message); return swarmStream(ctx, hit); });
  return swarmStream(ctx, hit);
}
// What the service is asked with: the file meant, the release's own trackers, and where it resumes.
function swarmAsk(ctx, hit) {
  const s = hit.stream;
  const q = (s.sources || []).filter(x => /^tracker:/.test(x)).map(x => '&tr=' + enc(x.slice(8))).join('') + (settings().addTrackers ? '' : '&x=0');
  // Where it resumes, as a share of the film: the service fetches that piece alongside the start, not after.
  const spot = ctx.start > 0 && spotOf(ctx.videoId), d = (spot && spot.d) || (parseInt(ctx.meta && ctx.meta.runtime) || 0) * 60;
  const at = spot !== false && d > ctx.start ? '&at='+ (ctx.start / d).toFixed(4) : '';
  return { q, file: 'idx=' + (s.fileIdx != null ? s.fileIdx : -1) + (ctx.season ? '&s=' + ctx.season + '&e=' + ctx.episode : ''), at };
}
// Watch.kt's keepWarm: the release a title's page would play, its peers and file list got ready while the page is on
// show — Play then goes on with it. Let go of half a minute after the page has gone, unless it plays or is asked for
// again. Not with TorBox, which may have the film, nor a link, which needs none of it.
let warmHash = null, coolT = 0;
function keepWarm(ctx, hit) {
  if (hit.direct || hit.external || torboxKey()) return;
  clearTimeout(coolT);
  const hash = hit.stream.infoHash.toLowerCase(), a = swarmAsk(ctx, hit);
  if (warmHash === hash) return;
  warmHash = hash;
  TV.service().then(base => { if (warmHash === hash) return TV.getJSON(base + '/' + hash + '/warm?' + a.file + a.at + a.q, 5000); }).catch(() => {});
}
function letCool() {
  clearTimeout(coolT);
  const hash = warmHash;
  if (hash) coolT = setTimeout(() => { warmHash = null; TV.service().then(base => TV.getJSON(base + '/' + hash + '/cool', 5000)).catch(() => {}); }, 30000);
}
function swarmStream(ctx, hit) {
  const hash = hit.stream.infoHash.toLowerCase(), a = swarmAsk(ctx, hit), q = a.q;
  return TV.service().then(base => TV.getJSON(base + '/' + hash + '/create?' + a.file + a.at + q, 75000).then(r => {
    let idx = r.idx;
    // A watch party's film: the leader's file, by name, whatever this engine numbers it.
    if (hit.wantFile) { const i = r.files.findIndex(f => fileBase(f.name) === fileBase(hit.wantFile)); if (i >= 0) idx = i; }
    if (idx < 0) throw new Error('No video in this release.');
    return { url: base + '/' + hash + '/' + idx + '?' + q.slice(1), base, hash, idx, file: r.files[idx] };
  }));
}

/* ---------- Subtitles: SRT or WebVTT to cues ---------- */
// An MKV's own cue ([ms, ms, text]) as the player shows it: ASS styling and line codes gone.
function embeddedCue(c) { return { s: c[0] / 1000, e: (c[0] + c[1]) / 1000, text: String(c[2]).replace(/\{[^}]*\}/g, '').replace(/\\[Nn]/g, '\n').replace(/<[^>]+>/g, '').trim() }; }
function parseSubs(text) {
  const cues = [];
  const t = s => { const m = /(\d+):(\d+):(\d+)[,.](\d+)|(\d+):(\d+)[,.](\d+)/.exec(s); if (!m) return 0; return m[1] ? +m[1] * 3600 + +m[2] * 60 + +m[3] + +m[4] / 1000 : +m[5] * 60 + +m[6] + +m[7] / 1000; };
  text.replace(/\r/g, '').split(/\n\s*\n/).forEach(b => {
    const lines = b.split('\n');
    const i = lines.findIndex(l => l.indexOf('-->') >= 0);
    if (i < 0) return;
    const p = lines[i].split('-->');
    const words = lines.slice(i + 1).join('\n').replace(/<[^>]+>/g, '').replace(/\{[^}]+\}/g, '').trim();
    if (words) cues.push({ s: t(p[0]), e: t(p[1]), text: words });
  });
  return cues.sort((a, b) => a.s - b.s);
}
// Online subtitles (Search.kt's findSubtitles), only ever asked for from Find subtitles. With no subtitles addon at all,
// OpenSubtitles' own is asked, so nobody has to add one. Fails only when every addon did.
function subtitlesFor(ctx, hit) {
  const named = x => ({ id: x.id || x.url, url: x.url, lang: x.lang, name: x.movieReleaseName || String(x.subtitleFileName || '').replace(/\.[^.]*$/, '') });
  const own = ((hit.stream && hit.stream.subtitles) || []).map(named);
  const type = ctx.meta.type === 'series' ? 'series' : 'movie';
  const from = addons.some(a => a.resources.some(r => r.name === 'subtitles')) ? serving('subtitles', type, ctx.videoId) : isImdb(ctx.videoId) ? [{ url: SUBTITLES_DEFAULT }] : [];
  let failed = null;
  return Promise.all(from.map(a => TV.getJSON(a.url + '/subtitles/' + type + '/' + enc(ctx.videoId) + '.json', 20000)
    .then(r => (r.subtitles || []).map(named), e => { failed = e; return null; }))).then(l => {
    if (failed && l.every(x => !x)) throw failed;
    return own.concat([].concat.apply([], l.filter(Boolean))).filter(x => x.url);
  });
}

/* ---------- From Home or Library: straight back to the spot, on the release it was left on ---------- */
function resumeEntry(e) {
  const meta = { id: e.id, type: e.type, name: e.name, poster: e.poster, background: e.background, logo: e.logo };
  const go = (stream, t) => {
    const hit = stream ? toHits([stream], e.type, { name: '' })[0] : null;
    if (!hit || hit.external) return openTitle(meta);
    playHit({ meta, videoId: e.videoId, season: e.season, episode: e.episode, epTitle: e.epTitle, still: e.still, start: t }, hit, [hit]);
  };
  // Played from more than one release: which (ReleasesSheet), each at its own spot.
  const rs = releasesOf(e);
  if (rs.length < 2) return go(e.stream, e.t);
  sheet(e.season != null ? e.name + '  ·  ' + epCode(e.season, e.episode) : e.name, rs.map(r => ({ value: r.key, label: r.release || 'Release',
    hint: [r.size ? bytes(r.size) : '', r.seeders ? plural(r.seeders, 'seed') : '', r.t > 30 ? leftLabel(r.d - r.t) : 'Not started'].filter(Boolean).join('  ·  ') })),
  rs[0].key, k => { const r = rs.filter(x => x.key === k)[0]; go(r.stream, r.t); });
}

function setRate(r) {
  TV.avplay(av => av.setSpeed(r));
  try { document.getElementById('video').playbackRate = r; } catch (e) { /* this TV plays at one speed */ }
}

/* ---------- The player ---------- */
// Next pressed this far into an episode is done with it: an anime's ending and preview are skipped before the watched mark.
const NEXT_FINISHES = 0.7;
// The longest a film is held back for more of it to come in. Android has no such end; here the service's word for how
// much is in is all there is to go by. Calibration knob.
const HOLD_MAX_MS = 45000;
function playHit(ctx, hit, allHits) {
  if (playing) playing.close(true);
  clearTimeout(coolT); warmHash = null; // what was made ready is played, or gives way to what is
  const m = ctx.meta;
  const series = m.type === 'series' && ctx.season != null;
  const epLine = series ? epCode(ctx.season, ctx.episode) + (ctx.epTitle ? '  ·  ' + ctx.epTitle : '') : '';
  const torrent = !hit.direct;
  const set = settings();
  let p = null, closed = false, started = false, bar = false, hideT = 0, pausedT = 0, saveT = 0, tick = 0, statsT = 0;
  let stats = null, rate = 1, cues = [], subOn = null, subShift = 0, added = [], subDone = false, showStats = false, upNext = null, upCancelled = false;
  let scrubAt = null, scrubN = 0, scrubT = 0, flashSum = 0, flashT = 0;
  let src = null, ownT = 0, ownSubs = []; // the file's own subtitle tracks, from the engine as it streams
  let fileAudio = []; // an .mkv's audio tracks, as the engine read them: for a player that can't list them itself
  let held = false, filled = 0, shown = 0; // open and waiting for enough film; how much of that is in; the ring's figure
  let gone = false, nextFound = null; // on its way to another episode, this one's spot saved; the next one's sources

  const el = h('div.page.player');
  const subsEl = h('div.subs' + (set.subtitles.yellow ? '.yellow' : '') + (set.subtitles.box ? '.box' : ''));
  const stall = h('div.stall', null, spinner(56));
  const title = h('div.t-display.one', { text: m.name, style: 'font-size:26rem;line-height:32rem' });
  const clockEl = h('div.t-title'), endsEl = h('div.t-meta'), pill = h('div.pill');
  const tmL = h('div.tm.l', { text: '0:00' }), tmR = h('div.tm.r', { text: '0:00' });
  const fill = h('div.fill'), knob = h('div.knob'), bubble = h('div.bubble', null, [h('div.b'), h('div.d')]);
  const seek = h('div.f.seekbar', null, [tmL, h('div.trk', null, [h('div.rail2', null, fill), knob, bubble]), tmR]);
  const controls = h('div.controls', { 'data-row': '1' });
  const flashBox = h('div');
  const pausedCard = h('div.paused');
  const over = h('div.pover', null, [h('div.ptopshade'),
    h('div.ptop', null, [h('div.l', null, [title, epLine ? h('div.t-body.muted.one', { text: epLine, style: 'margin-top:4rem' }) : null]), h('div.r', null, [clockEl, endsEl, torrent ? pill : null])]),
    h('div.pfoot', null, [seek, controls])]);
  const statsEl = h('div.statspanel', { style: 'display:none' });
  const cover = h('div.opening', null, [h('div.blur', { bg: cardArt(wideOf(m)) }), h('div.dim'), h('div.mid', null, [
    titleMark(m, 96, 460), epLine ? h('div.t-title', { text: epLine, style: 'margin:-12rem 0 20rem' }) : null, spinner(44),
    h('div.t-title', { text: 'Opening…', style: 'margin-top:18rem' }),
    h('div.t-meta', { text: torrent ? 'Finding peers and reading the file list' : 'Connecting to the server' })])]);
  const partyBox = h('div.partybox');
  // Skip recap and intro (IntroDb): over the picture while one runs; OK presses it while the bar is hidden. [intro] is the one on now.
  let known = [], intro = null, introSkipped = false;
  const skipEl = h('button.f.fx.skipintro', { onclick: () => skipIntro(), style: 'display:none' }, [h('span', { text: 'Skip intro' }), icon('chevrons-right', 20)]);
  // A Blu-ray track's pictures (PGS): its display sets in time order, and the one on screen.
  const pgsEl = h('canvas.pgs');
  let pics = [], picOn = null;
  add(el, [pgsEl, subsEl, stall, flashBox, pausedCard, partyBox, skipEl, over, statsEl, cover]);

  const layer = { el, root: el, page: true, onKey, onBack: back, onClose: () => cleanup() };
  playing = { close: quiet => { if (!closed) { save(); closeLayer(layer); } } };
  openLayer(layer);
  TV.focus(seek);
  // A Magic Remote pointer: moving it brings the bar up, a click on the bar's track jumps there, and a
  // click on the picture plays or pauses.
  el.addEventListener('mousemove', () => { if (!started) return; if (bar) armHide(); else showBar(); });
  el.addEventListener('click', e => {
    if (!started || !p) return;
    const trk = seek.querySelector('.trk'), r = trk.getBoundingClientRect(), d = p.duration();
    if (trk.contains(e.target) || (seek.contains(e.target) && e.clientX >= r.left && e.clientX <= r.right)) {
      if (!d) return;
      const t = Math.max(0, Math.min(d - 1, (e.clientX - r.left) / r.width * d));
      if (!drv.onSeek(t)) p.seek(t);
      update(); showBar();
      return;
    }
    if (e.target.closest('.f')) return;
    toggle(); showBar();
  });

  // The watch party's side of this player: party.js, PartyDriver.kt's rules.
  const media = () => partyMediaOf(ctx, hit, src && src.file ? src.file.name : '');
  const drv = partyDriver({
    time: () => p ? p.time() : 0,
    paused: () => !p || p.paused(),
    loaded: () => started,
    starved: () => el.classList.contains('stalled'),
    rate: () => rate,
    fileName: () => src && src.file ? src.file.name : '',
    imdb: () => isImdb(m.id) ? m.id : null,
    media,
    setPaused: on => { if (!p) return; if (on) p.pause(); else p.play(); setTimeout(paintControls, 50); },
    steerRate: r => setRate(r),
    showRate: r => { rate = r; paintControls(); },
    jump: s => { if (p) p.seek(s); },
    say: t => toast(t),
    repaint: () => paintControls()
  }, partyBox, el);

  // A guest on the leader's own file: which episode is on is the leader's to say.
  const led = () => drv.guest() && !Party.room.ownSource;

  /* ---- Opening, then loading until the first frame ---- */
  Promise.all([resolveStream(ctx, hit), TV.player()]).then(r => {
    if (closed) return;
    src = r[0];
    // The film's sound tracks are read before it opens: what this TV can't play is switched or converted (sound.js).
    p = withSound(r[1], { name: src.file ? src.file.name : src.name || '', lang: set.audioLang, say: toast });
    ctx.hit = hit; ctx.stream = hit.stream;
    swap(cover, [h('div.loading', null, [h('div.blur', { bg: cardArt(wideOf(m)) }), h('div.shade'), h('div.rowx', null, [
      h('div.l', null, [titleMark(m, 96, 460), epLine ? h('div.t-title', { text: epLine, style: 'margin-top:14rem' }) : null,
        h('div.live', null, [h('div.d'), h('div.t-body.muted', { text: torrent ? 'Looking for peers…' : 'Buffering…' })])]),
      ringPct()])])]);
    document.body.classList.add('playing');
    p.on(event);
    p.load(src.url, ctx.start || 0, src.hash ? hold : null);
    if (src.hash) { pollStats(); statsT = setInterval(pollStats, 1000); } else if (src.torbox) pill.style.display = 'none';
    tick = setInterval(update, 250);
    saveT = setInterval(() => save(false), 10000);

    // The file's own tracks: an .mkv's header comes in with the first bytes the player reads.
    if (src.base && /\.mkv$/i.test(src.file ? src.file.name : '')) {
      let tries = 0;
      const look = () => {
        if (closed || tries++ > 30) return;
        TV.getJSON(src.base + '/' + src.hash + '/' + src.idx + '/subs', 5000).then(r => {
          if (closed) return;
          if (!r.tracks) { setTimeout(look, 2000); return; }
          ownSubs = r.tracks.map(t => ({ id: 'own' + t.number, own: t.number, pgs: t.type === 'pgs', def: t.def, lang: t.language, from: 'In the video' + (t.name ? ' · ' + t.name : '') }));
          fileAudio = r.audio || [];
          ownSubOn();
        }, () => setTimeout(look, 2000));
      };
      setTimeout(look, 1500);
    }
  }, e => fail(e.message));

  function ringPct() {
    const c = 2 * Math.PI * 54;
    return h('div.ringpct', null, [(() => {
      const s = document.createElementNS(SVGNS, 'svg');
      s.setAttribute('viewBox', '0 0 120 120');
      [['bgc', 0], ['fgc', c]].forEach(x => {
        const ci = document.createElementNS(SVGNS, 'circle');
        ci.setAttribute('class', x[0]); ci.setAttribute('cx', 60); ci.setAttribute('cy', 60); ci.setAttribute('r', 54);
        if (x[1]) { ci.setAttribute('stroke-dasharray', c); ci.setAttribute('stroke-dashoffset', c); }
        s.appendChild(ci);
      });
      return s;
    })(), h('div.pct', { text: '0%' })]);
  }
  // ExoView.kt's SteadyStart: the file is open and at its spot, and plays once enough film is in for it to go on playing.
  // Started on the first second of it, a film with heavy first scenes showed that second and then stood still.
  function hold(go) {
    const size = src.file && src.file.length, d = p.duration(), since = Date.now();
    if (!size || !(d > 0)) return go();
    held = true;
    const play = () => {
      if (closed || !held) return;
      const already = !p.paused(); // a watch party's leader pressed play meanwhile: no second word of it would come
      held = false;
      go();
      if (already) event('playing');
    };
    const look = () => TV.getJSON(src.base + '/stats', 3000).then(s => {
      if (closed) return;
      stats = s;
      const waited = Date.now() - since;
      if (!s.open || s.ahead == null || s.ahead >= s.left || waited > HOLD_MAX_MS) return play();
      const have = s.ahead / size * d * 1000;
      filled = Math.min(1, have / startBufferMs(have, waited), s.ahead / (set.prepareMb * 1048576));
      paintLoading();
      if (filled >= 1) play(); else setTimeout(look, 250);
    }, play);
    look();
  }
  function paintLoading() {
    const ring = cover.querySelector('.ringpct');
    if (!ring || !stats || !stats.open) return;
    // What's lined up from where the film starts, as on Android; an older service only says what came in all.
    const need = Math.max(1, Math.min(set.prepareMb * 1048576, stats.left == null ? Infinity : stats.left));
    // Half of it is the file opening, half the film it takes to play: full is the picture. Never back: a player's
    // second read starts its count again. The speed isn't shown at 0: 99% at 0 B/s read as stuck.
    const pct = shown = Math.max(shown, startShare(held, (stats.ahead == null ? stats.downloaded : stats.ahead) / need, filled));
    const rate = stats.down >= 1024 ? '  ·  ' + speed(stats.down) : '';
    ring.querySelector('.fgc').setAttribute('stroke-dashoffset', 2 * Math.PI * 54 * (1 - pct / 100));
    ring.querySelector('.pct').textContent = pct + '%';
    cover.querySelector('.live .d').className = 'd' + (stats.peers ? ' on' : '');
    cover.querySelector('.live .t-body').textContent = held ? 'Starting playback' + rate + (stats.peers ? '  ·  ' + plural(stats.peers, 'peer') : '')
      : stats.peers ? 'Connected to ' + plural(stats.peers, 'peer') + rate : 'Looking for peers…';
  }
  function pollStats() {
    TV.service().then(b => TV.getJSON(b + '/stats', 3000)).then(s => { stats = s; paintLoading(); paintPill(); }, () => {});
  }
  function paintPill() {
    if (!stats || !stats.open) return;
    swap(pill, [icon('download', 14), speed(stats.down), h('div.sp'), icon('users', 14), String(stats.peers)]);
  }

  function event(kind, detail) {
    // A file given to the TV, the first or another with other sound: the picture's fit and the speed are asked for anew.
    if (kind === 'opened' && !closed) { applyFit(settings().playerScale); if (rate !== 1) setRate(rate); return; }
    if (closed || (held && kind !== 'error')) return;
    if (kind === 'buffering') el.classList.toggle('stalled', !!detail && started);
    if (kind === 'playing' && !started) {
      started = true;
      clear(cover); cover.style.display = 'none';
      pickAudio();
      skipsOf(m.id, series ? ctx.season : null, series ? ctx.episode : null).then(x => { if (!closed) known = x; });
      // Samsung: the file's own subtitle tracks, from AVPlay itself.
      if (p.textTracks && !ownSubs.length) {
        ownSubs = p.textTracks().map(t => ({ id: 'own' + t.id, native: t.id, lang: t.lang, from: 'In the video' }));
        ownSubOn();
      }
      showBar();
    }
    if (kind === 'playing') el.classList.remove('stalled');
    if (kind === 'ended') {
      save();
      if (SLEEP[sleepStep] < 0) { sleepStep = 0; close(); }
      else if (drv.guest()) closeLayer(layer); // still in the party: what comes next is the leader's to open (party.js)
      else if (nextEp()) goNext(); else close();
    }
    if (kind === 'error') fail(detail);
    if (kind === 'subtitle' && subOn && subOn.native != null && p) {
      const now = p.time();
      cues = detail.text ? [embeddedCue([now * 1000, detail.duration || 3000, detail.text])] : [];
    }
  }
  function fail(msg) {
    if (closed) return;
    close();
    toast(msg || 'This source didn’t play. Try another.');
  }
  function cleanup() {
    closed = true;
    [hideT, pausedT, scrubT, flashT].forEach(clearTimeout);
    [tick, saveT, statsT, ownT].forEach(clearInterval);
    drv.stop();
    if (p) p.stop();
    setRate(1);
    document.body.classList.remove('playing');
    if (playing && playing.layer === layer) playing = null;
  }
  playing.layer = layer;
  playing.pause = () => { if (p) { p.pause(); showBar(); paintControls(); } };
  // Out of the film is out of the party — ended, for its leader. (Another film replacing this one goes by playing.close.)
  function close() { if (closed) return; save(); closeLayer(layer); if (Party.room) Party.leave(); }
  // Every few seconds to this TV; to the signed-in accounts when the film is left or the episode changes.
  // As it is left, a jump still being made on the bar counts as made.
  function save(final, finished) {
    if (!p || !started || gone || ctx.unplaced) return;
    const d = p.duration(), t = finished ? d : final !== false && scrubAt != null ? scrubAt : p.time();
    saveSpot(ctx, t, d);
    if (final !== false) syncAll('spot', ctx, t, d);
  }

  /* ---- The bar ---- */
  function showBar(focusEl) {
    bar = true;
    update();
    el.classList.add('bar');
    pausedCard.classList.remove('on');
    clearTimeout(pausedT);
    if (focusEl) TV.focus(focusEl);
    armHide();
  }
  function armHide() {
    clearTimeout(hideT);
    hideT = setTimeout(hideBar, 5000);
  }
  function hideBar() {
    if (layers.indexOf(layer) < 0 || topLayer() !== layer || scrubAt != null) return armHide();
    bar = false;
    el.classList.remove('bar');
    TV.focus(seek);
    if (p && p.paused()) pausedT = setTimeout(paintPaused, 800);
  }
  function paintPaused() {
    if (bar || !p || !p.paused()) return;
    const t = p.time(), d = p.duration();
    swap(pausedCard, h('div.col', null, [
      h('div.t-over.muted', { text: 'You’re watching' }), h('div', { style: 'margin:12rem 0' }, titleMark(m, 90, 420)),
      epLine ? h('div.t-title', { text: epLine }) : null, facts(m, '.gap10'),
      m.description ? h('div.t-body.muted.clamp4.gap14', { text: m.description }) : null,
      d ? h('div.gap20', { style: 'width:420rem' }, progressLine(t / d, 4)) : null,
      d ? h('div.t-meta.gap10', { text: clock(t) + ' of ' + clock(d) + '  ·  Ends at ' + timeOfDay(new Date(Date.now() + (d - t) * 1000 / rate)) + ' if you resume now' }) : null,
      h('div.t-label.gap20', { text: 'Paused', style: 'letter-spacing:1.4rem;text-transform:uppercase' })]));
    pausedCard.classList.add('on');
  }
  function toggle() {
    if (!p) return;
    if (drv.onToggle()) { setTimeout(paintControls, 50); return; }
    if (p.paused()) p.play(); else p.pause();
    setTimeout(paintControls, 50);
  }

  /* ---- Controls ---- */
  function ctl(name, label, onClick, o) {
    o = o || {};
    return h('button.f.ctl' + (o.big ? '.big' : ''), { onclick: () => { onClick(); armHide(); }, 'data-k': name }, [
      h('div.disc', null, [icon(o.icon, o.big ? 30 : 24), o.badge ? h('div.badge', { text: o.badge }) : null]), h('div.lab', { text: label }), o.on ? h('div.ondot') : null]);
  }
  function paintControls() {
    const at = controls.contains(document.activeElement) ? document.activeElement.getAttribute('data-k') : null;
    const paused = p ? p.paused() : false;
    // Subtitles second, one press from Pause.
    const list = [ctl('play', paused ? 'Play' : 'Pause', toggle, { icon: paused ? 'play' : 'pause', big: true }),
      ctl('tracks', 'Audio & subtitles', tracksPanel, { icon: 'captions', on: !!subOn }),
      ctl('back', 'Back 10 seconds', () => jump(-10), { icon: 'rotate-ccw', badge: '10' }),
      ctl('fwd', 'Forward 10 seconds', () => jump(10), { icon: 'rotate-cw', badge: '10' })];
    if (series && !led()) {
      if (prevEp()) list.push(ctl('prev', 'Previous episode', () => playEpisode(prevEp(), 0), { icon: 'skip-back' }));
      if (nextEp()) list.push(ctl('next', 'Next episode', goNext, { icon: 'skip-forward' }));
      list.push(ctl('eps', 'Episodes', episodesPanel, { icon: 'list' }));
    }
    if (drv.guest() && drv.detached()) list.push(ctl('catch', 'Catch up with the party', () => drv.catchUp(), { icon: 'users', on: true }));
    if (Party.enabled()) {
      const r = Party.room;
      list.push(ctl('party', r ? 'Watch party · ' + Math.max(r.people, Object.keys(r.members).length) + (r.unread ? ' · new messages' : '') : Party.last ? 'Rejoin the watch party' : 'Watch party', () => {
        // The party just left, back again: a guest straight in, a leader's same room reopened.
        if (!Party.room && Party.last) { Party.rejoin(); paintControls(); return; }
        if (!Party.room && !media()) return toast('Only a torrent can be watched together — this one is a plain link.');
        partyPanel(drv, el, m.name, media);
      }, { icon: 'popcorn', on: !!r }));
    }
    list.push(ctl('speed', 'Speed' + (rate !== 1 ? ' · ' + rate + '×' : ''), speedSheet, { icon: 'gauge', on: rate !== 1 }),
      ctl('src', 'Change stream', sourcesSheet, { icon: 'layers' }),
      ctl('more', 'More', moreSheet, { icon: 'ellipsis', on: showStats }));
    swap(controls, list);
    const back = at && controls.querySelector('[data-k="' + at + '"]');
    if (back) TV.focus(back);
    controls._last = back || controls.firstChild;
  }
  paintControls();

  // The bar and the clocks, only while they are in sight: moved four times a second behind the film, they had the TV
  // laying the page out and drawing it again for as long as anything played.
  function paintBar() {
    const t = scrubAt != null ? scrubAt : p.time(), d = p.duration();
    const frac = d ? Math.max(0, Math.min(1, t / d)) : 0;
    fill.style.width = frac * 100 + '%';
    knob.style.left = frac * 100 + '%';
    bubble.style.left = frac * 100 + '%';
    tmL.textContent = clock(t);
    tmR.textContent = d ? '−' + clock(d - t) : '';
    const now = new Date();
    clockEl.textContent = timeOfDay(now);
    endsEl.textContent = d ? 'Ends at ' + timeOfDay(new Date(now.getTime() + (d - p.time()) * 1000 / rate)) : '';
  }
  function update() {
    if (!p || !started) return;
    const d = p.duration();
    if (bar || scrubAt != null) paintBar();
    const live = p.time() + subShift;
    if (pics.length || picOn) showPic(live);
    const cue = cues.filter(c => c.s <= live && c.e >= live).map(c => c.text).join('\n');
    if (subsEl.textContent !== cue) swap(subsEl, cue ? h('span', { text: cue, style: 'font-size:' + SUB_SIZES[settings().subtitles.size] + 'rem' }) : null);
    if (series && !drv.guest() && d > 60 && d - p.time() <= 10 && !upNext && !upCancelled && SLEEP[sleepStep] >= 0 && nextEp() && !p.paused()) showUpNext();
    if (showStats) paintStats();
    if (series && !led() && !nextFound && nextEp() && d > 60 && (p.time() / d >= NEXT_FINISHES || d - p.time() <= 600)) readyNext();
    if (known.length) {
      // One that ends past the video is someone else's cut: left alone.
      const at = p.time(), on = known.filter(x => at >= x.start && at < x.end - 1 && !(d > 0 && x.end >= d - 5))[0] || null;
      if (on && on !== intro) skipEl.firstChild.textContent = tr(on.recap ? 'Skip recap' : 'Skip intro');
      intro = on;
      // By itself once per episode, as Android: rewound into it, the button instead. A guest's would only be asked about.
      // Never a recap: after months away it is what the viewer needs.
      if (on && !on.recap && set.autoSkipIntro && !drv.guest() && !introSkipped && !p.paused()) { skipIntro(); toast('Skipped intro'); return; }
      skipEl.style.display = on && !upNext ? '' : 'none';
    }
  }
  function skipIntro() {
    if (!p || !intro) return;
    if (!intro.recap) introSkipped = true;
    if (!drv.onSeek(intro.end)) p.seek(intro.end);
    skipEl.style.display = 'none';
    if (document.activeElement === skipEl) TV.focus(seek);
  }

  /* ---- Seeking: the bar scrubs with growing steps; with the bar hidden, ±10 s and the flash ---- */
  function scrub(dir) {
    if (!p) return;
    scrubN++;
    const step = scrubN < 4 ? 10 : scrubN < 8 ? 30 : scrubN < 12 ? 60 : 120;
    const d = p.duration() || 1e9;
    scrubAt = Math.max(0, Math.min(d - 1, (scrubAt != null ? scrubAt : p.time()) + dir * step));
    seek.classList.add('scrub');
    bubble.firstChild.textContent = clock(scrubAt);
    bubble.lastChild.textContent = delta(scrubAt - p.time());
    update();
    clearTimeout(scrubT);
    scrubT = setTimeout(() => { if (!drv.onSeek(scrubAt)) p.seek(scrubAt); scrubAt = null; scrubN = 0; seek.classList.remove('scrub'); armHide(); }, 700);
  }
  function jump(s) {
    if (!p || drv.onSeek(p.time() + s)) return;
    p.seek(p.time() + s);
    flashSum = flashT ? flashSum + s : s;
    clearTimeout(flashT);
    flashT = setTimeout(() => { flashT = 0; swap(flashBox, null); }, 950);
    const fwd = flashSum > 0;
    swap(flashBox, h('div.flash.' + (fwd ? 'fwd' : 'back'), null, h('div.fb', null, [
      h('div.ringbox', null, [h('div.pulse'), h('div.disc', null, [icon(fwd ? 'rotate-cw' : 'rotate-ccw', 60), h('b', { text: String(Math.abs(s)) })])]),
      h('div.words', { text: (fwd ? '+' : '−') + Math.abs(flashSum) + ' seconds' })])));
  }

  /* ---- Keys ---- */
  function onKey(k) {
    if (held && k !== 'stop' && k !== 'back') return true; // it plays by itself in a moment
    if (k === 'play') { if (p && p.paused()) toggle(); return true; }
    if (k === 'pause') { if (p && !p.paused()) toggle(); showBar(); return true; }
    if (k === 'playpause') { toggle(); if (p && p.paused()) showBar(); return true; }
    if (k === 'ff' || k === 'rw') { jump(k === 'ff' ? 10 : -10); return true; }
    if (k === 'stop') { close(); return true; }
    if (k === 'back') return false;
    if (!started) return true;
    if (upNext && upNext.contains(document.activeElement)) { if (k === 'up' || k === 'down') return true; return false; }
    if (!bar) {
      if (k === 'left' || k === 'right') { jump(k === 'right' ? 10 : -10); return true; }
      if (k === 'ok' && skipEl.style.display !== 'none') { skipIntro(); return true; }
      if (k === 'ok') { toggle(); showBar(controls.querySelector('[data-k="play"]')); return true; }
      showBar(k === 'down' ? controls.querySelector('[data-k="play"]') : seek);
      return true;
    }
    armHide();
    if (document.activeElement === seek) {
      if (k === 'left' || k === 'right') { scrub(k === 'right' ? 1 : -1); return true; }
      if (k === 'ok') { toggle(); return true; }
      if (k === 'up') { clearTimeout(hideT); hideBar(); return true; } // Player.kt: up from the seek bar puts the bar away
    }
    if (k === 'up' && controls.contains(document.activeElement)) { TV.focus(seek); return true; }
    return false;
  }
  function back() {
    if (upNext) { cancelUpNext(); return; }
    if (bar && started) { clearTimeout(hideT); hideBar(); return; }
    close();
  }

  /* ---- Episodes ---- */
  function episodes() { return episodesOf(ctx.meta).filter(v => v.season > 0 || ctx.season === 0); }
  function epIndex() { return episodes().findIndex(v => v.id === ctx.videoId); }
  function nextEp() { const l = episodes(), i = epIndex(); return i >= 0 ? l[i + 1] : null; }
  function prevEp() { const l = episodes(), i = epIndex(); return i > 0 ? l[i - 1] : null; }
  if (series && !(m.videos && m.videos.length)) getMeta('series', m.id).then(full => { ctx.meta = full; paintControls(); }, () => {});
  // Watch.kt's warmNext, well before the end: the next episode's sources found, and in the same pack its start fetched
  // behind this one. ponytail: another torrent's file list waits for Next — the service holds one torrent.
  function readyNext() {
    const v = nextEp();
    nextFound = { id: v.id };
    findSources('series', v.id).then(r => {
      nextFound.r = r;
      const best = nextHit(r.hits, hit);
      if (closed || !best || best.id !== hit.id || !src.hash) return;
      TV.getJSON(src.base + '/' + src.hash + '/next?' + swarmAsk({ season: v.season, episode: v.episode, videoId: v.id }, best).file, 5000).catch(() => {});
    });
  }
  function goNext() {
    const d = p ? p.duration() : 0;
    playEpisode(nextEp(), 0, d > 0 && p.time() / d >= NEXT_FINISHES);
  }
  function playEpisode(v, from, finished) {
    if (gone) return; // pressed again while its sources are being found
    save(true, finished);
    gone = true;
    const next = { meta: ctx.meta, videoId: v.id, season: v.season, episode: v.episode, epTitle: v.name || v.title || '', still: v.thumbnail, start: from };
    const e = spotOf(v.id);
    if (!from && e && inProgress(e)) next.start = e.t;
    swap(cover, [h('div.blur', { bg: cardArt(v.thumbnail || wideOf(m)) }), h('div.dim'), h('div.mid', null, [titleMark(m, 96, 460),
      h('div.t-title', { text: epCode(v.season, v.episode) + (next.epTitle ? '  ·  ' + next.epTitle : ''), style: 'margin:-12rem 0 20rem' }), spinner(44),
      h('div.t-title', { text: 'Finding sources…', style: 'margin-top:18rem' })])]);
    cover.style.display = '';
    if (p) p.pause();
    const known = nextFound && nextFound.id === v.id && nextFound.r && nextFound.r.hits.length ? nextFound.r : null;
    (known ? Promise.resolve(known) : findSources('series', v.id).soon).then(r => {
      if (closed) return;
      const best = nextHit(r.hits, hit);
      if (!best) { gone = false; toast('No sources found for ' + epCode(v.season, v.episode) + '.'); cover.style.display = 'none'; if (p) p.play(); return; }
      playHit(next, best, r.hits);
    });
  }
  function episodesPanel() {
    const l = episodes();
    const season = ctx.season;
    sheet('Season ' + season, l.filter(v => v.season === season).map(v => {
      const r = ratioOf(v.id);
      return { value: v.id, label: v.episode + '.  ' + (v.name || v.title || 'Episode ' + v.episode), hint: v.id === ctx.videoId ? 'Playing' : r >= WATCHED_AT ? 'Watched' : r > 0.02 ? Math.round(r * 100) + '% watched' : '' };
    }), ctx.videoId, id => { if (id !== ctx.videoId) playEpisode(l.filter(v => v.id === id)[0], 0); }, { parent: el });
  }

  /* ---- Up next: ten seconds before the end ---- */
  function showUpNext() {
    const v = nextEp();
    let n = 10;
    const fb = h('div.fillbar', { style: 'width:0%' });
    const go = h('button.f.fx.playfill', { onclick: () => { cancelUpNext(true); goNext(); } }, [fb, icon('play', 18), h('span', { text: 'Play' })]);
    const label = go.querySelector('span');
    upNext = h('div.upnext', null, [h('div.still.art', { bg: v.thumbnail || wideOf(m) }), h('div.col', null, [
      h('div.t-over.muted', { text: 'Up next' }), h('div.t-title.one', { text: epCode(v.season, v.episode) + '  ·  ' + (v.name || v.title || '') , style: 'margin:4rem 0 12rem' }),
      h('div.row', { 'data-row': '1', style: 'gap:10rem' }, [go, h('button.f.fx.tvbtn', { onclick: () => cancelUpNext() }, h('span', { text: 'Cancel' }))])])]);
    el.appendChild(upNext);
    TV.focus(go);
    upNext.timer = setInterval(() => {
      n--;
      fb.style.width = (10 - n) * 10 + '%';
      label.textContent = 'Play ' + n + 's';
      if (n <= 0) { cancelUpNext(true); goNext(); }
    }, 1000);
    label.textContent = 'Play ' + n + 's';
  }
  function cancelUpNext(going) {
    if (!upNext) return;
    clearInterval(upNext.timer);
    el.removeChild(upNext);
    upNext = null;
    if (!going) { upCancelled = true; TV.focus(seek); }
  }

  /* ---- Audio & subtitles ---- */
  function pickAudio() {
    if (!set.audioLang || !p || p.knows()) return; // it was picked before the film opened
    const name = langName(set.audioLang).toLowerCase();
    const t = p.audioTracks().filter(x => { const l = x.label.toLowerCase(); return l.indexOf(name) >= 0 || l.indexOf(set.audioLang) === 0; })[0];
    if (t && !t.on) p.setAudio(t.id);
  }
  // A set stays up until the next one (often an empty set that clears it), or 10 s if the next hasn't streamed in.
  function showPic(live) {
    let i = pics.length - 1;
    while (i >= 0 && pics[i].s > live) i--;
    const on = i >= 0 && (i + 1 < pics.length || live - pics[i].s < 10) ? pics[i] : null;
    if (on === picOn) return;
    picOn = on;
    try { PGS.draw(pgsEl, on ? PGS.decode(Uint8Array.from(atob(on.data), ch => ch.charCodeAt(0))) : { w: pgsEl.width, h: pgsEl.height, objects: [] }); } catch (e) { /* a set it can't read shows nothing */ }
  }
  // The film's own subtitles, once it lists them: in the Settings language, else the track the film has on, as Android.
  // With none of its own it plays without: online ones are only looked for when asked (Find subtitles).
  function ownSubOn() {
    if (subDone) return;
    // A "Forced" track has only the lines in another language: a full one first.
    const want = (set.subLang && ownSubs.filter(x => langCode(x.lang) === set.subLang).sort((a, b) => /forced/i.test(a.from) - /forced/i.test(b.from))[0]) || ownSubs.filter(x => x.def)[0];
    if (want) pickSub(want);
  }
  function chooseSub(s) { subDone = true; pickSub(s); }
  function pickSub(s) {
    subOn = s;
    cues = [];
    pics = [];
    if (picOn) showPic(-1);
    clearInterval(ownT);
    if (p && p.setText) p.setText(s && s.native != null ? s.native : -1);
    paintControls();
    if (!s || s.native != null) return;
    if (s.pgs) {
      // Pictures: only the sets that came in since the last ask, as a track runs to megabytes.
      let got = 0;
      const get = () => TV.getJSON(src.base + '/' + src.hash + '/' + src.idx + '/subs?track=' + s.own + '&since=' + got, 5000).then(r => {
        if (subOn !== s || !r.sets) return;
        got = r.count;
        pics = pics.concat(r.sets.map(x => ({ s: x[0] / 1000, data: x[1] }))).sort((a, b) => a.s - b.s);
      }, () => {});
      get();
      ownT = setInterval(get, 4000);
      return;
    }
    if (s.own) {
      // Read as it streams: asked again every few seconds for the cues that have come in since.
      const get = () => TV.getJSON(src.base + '/' + src.hash + '/' + src.idx + '/subs?track=' + s.own, 5000).then(r => {
        if (subOn === s) cues = r.cues.map(embeddedCue).filter(c => c.text).sort((a, b) => a.s - b.s);
      }, () => {});
      get();
      ownT = setInterval(get, 4000);
      return;
    }
    // SubDL's are ZIPs, and some addons' are Latin-1: the service unpacks and decodes those.
    (s.zip ? TV.service().then(b => TV.getJSON(b + '/subfile?url=' + enc(s.url), 30000)).then(r => { if (r.error) throw new Error(r.error); return r.text; }) : fetch(s.url).then(r => r.text())).then(t => { if (subOn === s) cues = parseSubs(t); if (!cues.length) toast('Couldn’t read those subtitles.'); }, () => toast('Couldn’t load those subtitles.'));
  }
  // Sync to this line: the press is when a line began; the nearest line in the file is moved to it.
  let syncNote = '', anchored = null;
  function syncLine() {
    if (!p || !cues.length) { syncNote = 'No line near that moment. Press just as someone starts speaking.'; return; }
    const was = -subShift * 1000;
    const hit2 = syncMatch(cues.map(c => Math.round(c.s * 1000)), p.time() * 1000, was, anchored);
    if (!hit2) { syncNote = 'No line near that moment. Press just as someone starts speaking.'; return; }
    anchored = hit2.lineMs;
    if (Math.abs(hit2.delayMs - was) < 150) { syncNote = 'Already in sync.'; return; }
    subShift = -Math.round(hit2.delayMs / 100) / 10;
    syncNote = 'Synced. Subtitles now show ' + Math.abs(hit2.delayMs / 1000).toFixed(1) + ' s ' + (hit2.delayMs >= 0 ? 'later' : 'earlier') + '.';
  }
  // Find subtitles (SubtitleSearchSheet): the addons' and SubDL's, in a language, best match first.
  function findSubs(after) {
    let lang = settings().subLang || 'eng', found = null, asked = 0;
    const online = subtitlesFor(ctx, hit).catch(e => { toast('Subtitle search failed: ' + e.message); return []; });
    const opts = () => [{ value: '\u0000lang', label: 'Language: ' + langName(lang), hint: 'Change' }].concat(found == null ? [{ value: '\u0000wait', label: 'Searching…' }]
      : found.length ? found.map(s => ({ value: s.url, label: langName(s.lang), hint: s.name || s.from || '' })) : [{ value: '\u0000none', label: 'Nothing found in this language' }]);
    const l = sheet('Find subtitles', opts(), undefined, v => {
      if (v === '\u0000lang') return sheet('Language', LANGS.map(x => ({ value: x[0], label: x[1] })), lang, c => { lang = c; setSettings({ subLang: c }); search(); }, { parent: el });
      if (v.charAt(0) === '\u0000') return;
      const s = found.filter(x => x.url === v)[0];
      closeLayer(l);
      if (!added.some(x => x.url === s.url)) added.push(s);
      chooseSub(s);
      toast('Added ' + langName(s.lang));
      if (after) after();
    }, { parent: el, stay: true });
    function search() {
      const n = ++asked;
      found = null; l.repaint(opts());
      Promise.all([online, subdlSearch(ctx, lang).catch(e => { toast(e.message); return []; })]).then(r => {
        if (n !== asked) return;
        found = rankSubtitles(r[0].concat(r[1]), lang, hit.release || hit.name);
        l.repaint(opts());
      });
    }
    search();
  }
  function tracksPanel() {
    const panel = h('div.tracks');
    const tl = { el: panel, root: panel, onBack: () => closeLayer(tl) };
    function rowBtn(label, on, onClick, first) {
      return h('button.f.fx.trow2' + (on ? '.on' : ''), { onclick: onClick, 'data-first': first || null }, [h('div.ck', null, on ? icon('check', 20) : null), h('div.lb', { text: label })]);
    }
    function paint() {
      const audio = p ? p.audioTracks() : [];
      const named = a => [langName(a.language), a.name].filter(Boolean).join('  ·  ');
      const audioCol = audio.length > 1 ? audio.map(a => rowBtn(a.label, a.on, () => { p.setAudio(a.id); paint(); }))
        // The file has more, but this player won't say or switch: they're listed, the first is what plays.
        : fileAudio.length > 1 ? fileAudio.map((a, i) => rowBtn(named(a), !i, () => toast('This player plays the first audio track only.')))
          .concat(h('div.t-meta.faint', { text: 'This player plays the first audio track only.', style: 'padding:10rem 14rem' }))
          : [h('div.t-meta.faint', { text: 'This file has one audio track.', style: 'padding:10rem 14rem' })];
      const subRows = [rowBtn('Off', !subOn, () => { chooseSub(null); paint(); }, !subOn)].concat(ownSubs.concat(added).map(s => rowBtn(langName(s.lang) + (s.from || s.name ? '  ·  ' + (s.name || s.from) : ''), subOn === s, () => { chooseSub(s); paint(); }, subOn === s)));
      subRows.push(rowBtn('Find subtitles online…', false, () => findSubs(paint)));
      if (subOn && subOn.native == null) subRows.push(rowBtn('Sync to this line — press as someone starts speaking', false, () => { syncLine(); paint(); }));
      if (syncNote) subRows.push(h('div.t-meta.faint', { text: syncNote, style: 'padding:6rem 14rem' }));
      const sizes = Object.keys(SUB_SIZES), st = settings().subtitles;
      const sizeAt = sizes.indexOf(st.size);
      const setSize = d => { const n = sizes[Math.max(0, Math.min(sizes.length - 1, sizeAt + d))]; setSettings({ subtitles: Object.assign({}, st, { size: n }) }); subsEl.textContent = ''; paint(); };
      const shift = d => { subShift = Math.round((subShift + d) * 10) / 10; paint(); };
      const focused = panel.contains(document.activeElement) ? Array.prototype.indexOf.call(panel.querySelectorAll('.f'), document.activeElement) : -1;
      swap(panel, h('div.cols', null, [
        h('div.tcol', null, [h('div.t-display', { text: 'Audio' }), vscroll(audioCol)]),
        h('div.tcol', null, [h('div.t-display', { text: 'Subtitles' }), vscroll(subRows),
          h('div.steprow', { 'data-row': '1' }, [h('div.k', { text: 'Size' }), h('button.f.fx.step', { onclick: () => setSize(-1) }, icon('minus', 20)), h('div.v', { text: st.size[0].toUpperCase() + st.size.slice(1) }), h('button.f.fx.step', { onclick: () => setSize(1) }, icon('plus', 20))]),
          h('div.steprow', { 'data-row': '1' }, [h('div.k', { text: 'Timing' }), h('button.f.fx.step', { onclick: () => shift(-0.1) }, icon('minus', 20)), h('div.v' + (subShift ? '.off' : ''), { text: (subShift > 0 ? '+' : '') + subShift.toFixed(1) + 's' }), h('button.f.fx.step', { onclick: () => shift(0.1) }, icon('plus', 20))])])]));
      const all = panel.querySelectorAll('.f');
      if (focused >= 0 && all[focused]) TV.focus(all[focused]); else focusFirst(tl);
    }
    openLayer(tl, el);
    paint();
  }

  /* ---- Sources, speed, more ---- */
  // Change stream (SourcesPanel): the other releases down the right, by quality, as on the title page.
  function sourcesSheet() {
    const list = allHits.filter(x => !x.external && x.id !== hit.id);
    const quals = ['4K', '2160p', '1080p', '720p', '480p'].filter(q => list.some(x => x.quality === q));
    let qual = null;
    const rows = h('div.in', { style: 'display:flex;flex-direction:column;gap:8rem' });
    const chips = h('div.chips', { 'data-row': '1', style: 'margin:0 0 16rem;flex:none' });
    const box = h('div.sheet', { style: 'width:560rem' }, [h('div.t-display', { text: 'Change stream' }), quals.length ? chips : null, h('div.vscroll', { 'data-margin': '80' }, rows)]);
    const l = { el: h('div.sheetwrap', null, box), root: box, onBack: () => closeLayer(l) };
    function paint() {
      swap(chips, [null].concat(quals).map(q => chip(q || 'All', qual === q, () => { qual = q; paint(); TV.focus(chips.querySelector('.chip.on')); })));
      chips._last = chips.querySelector('.chip.on');
      const shown = qual ? list.filter(x => x.quality === qual) : list;
      swap(rows, shown.length ? shown.map(x => sourceRow(x, () => {
        closeLayer(l);
        playHit(Object.assign({}, ctx, { start: p ? p.time() : ctx.start }), x, allHits);
      }, { runtime: p ? p.duration() : 0 })) : h('div.note', { text: qual ? 'None in ' + qual + '.' : looked ? 'No other release found.' : 'Finding sources…' }));
    }
    paint();
    openLayer(l, el);
    // Resumed from Home or Library, or joined in a party, the player has only the release it plays: the others are
    // looked up here, as the title page does, and the sheet opens again with them.
    if (!list.length && !looked) {
      looked = true;
      findSources(ctx.meta.type === 'series' ? 'series' : 'movie', ctx.videoId).then(r => {
        allHits = allHits.concat(r.hits.filter(x => !allHits.some(y => y.id === x.id)));
        if (closed || !l.el.parentNode) return;
        closeLayer(l);
        sourcesSheet();
      }, () => { if (l.el.parentNode) paint(); });
    }
  }
  let looked = false;
  function speedSheet() {
    if (!drv.canPickSpeed()) return toast('The leader sets the speed in a watch party');
    sheet('Speed', [0.5, 0.75, 1, 1.25, 1.5, 2].map(v => ({ value: v, label: v === 1 ? 'Normal' : v + '×' })), rate, v => { rate = v; setRate(v); paintControls(); }, { parent: el });
  }
  function moreSheet() {
    const fit = SCALES.filter(s => s[0] === settings().playerScale)[0] || SCALES[0];
    sheet('More', [{ value: 'fit', label: 'Picture: ' + fit[1], hint: 'Kept for every film' },
      { value: 'sleep', label: 'Sleep timer: ' + sleepLabel(), hint: 'Pause after a while, or stop after this episode' },
      { value: 'stats', label: showStats ? 'Hide stats for nerds' : 'Stats for nerds', hint: 'Peers, speed, the file and the picture' },
      { value: 'over', label: 'Start over', hint: 'From the beginning' }], undefined, v => {
      if (v === 'fit') sheet('Picture', SCALES.map(s => ({ value: s[0], label: s[1] })), fit[0], f => { setSettings({ playerScale: f }); applyFit(f); }, { parent: el });
      if (v === 'sleep') {
        sleepStep = (sleepStep + 1) % SLEEP.length;
        clearTimeout(sleepT);
        // Outlives the episode, as on the phone: a timed one still pauses the next.
        if (SLEEP[sleepStep] > 0) sleepT = setTimeout(() => { if (playing && playing.pause) playing.pause(); sleepStep = 0; }, SLEEP[sleepStep] * 60000);
        toast(SLEEP[sleepStep] === 0 ? 'Sleep timer off' : SLEEP[sleepStep] < 0 ? 'Stop after this episode' : 'Pause in ' + SLEEP[sleepStep] + ' min');
      }
      if (v === 'stats') { showStats = !showStats; statsEl.style.display = showStats ? '' : 'none'; paintControls(); }
      if (v === 'over' && p) p.seek(0);
    }, { parent: el });
  }
  function sleepLabel() { const s = SLEEP[sleepStep]; return s === 0 ? 'Off' : s < 0 ? 'End of episode' : s + ' min'; }
  function paintStats() {
    const v = document.getElementById('video');
    const row = (k, val) => val ? h('div.r', null, [h('span.k', { text: k }), h('span.v', null, [val])]) : null;
    // The release name says the codec; the element, the size; the file's size over its length, the average bitrate.
    const said = videoOf(hit.release || hit.name), d = p ? p.duration() : 0;
    const fileSize = (src && src.file && src.file.size) || hit.size;
    const q = v && v.getVideoPlaybackQuality ? v.getVideoPlaybackQuality() : null;
    let buffered = 0;
    try { if (v && v.buffered.length) buffered = Math.max(0, v.buffered.end(v.buffered.length - 1) - v.currentTime); } catch (e) { /* none yet */ }
    swap(statsEl, [row('Player', TV.platform === 'tizen' ? 'Samsung AVPlay' : TV.platform === 'webos' ? 'webOS media' : 'HTML5 video'),
      row('Video', [said ? said.codec : null, v && v.videoWidth ? v.videoWidth + '×' + v.videoHeight : said ? said.width + '×' + said.height : null, said && said.fps !== 24 ? said.fps + ' fps' : null].filter(Boolean).join('  ·  ')),
      row('Audio', p && p.audioTracks ? (p.audioTracks().filter(a => a.on)[0] || {}).label || '' : ''),
      row('Bitrate', [fileSize && d ? (fileSize * 8 / d / 1e6).toFixed(1) + ' Mb/s average' : null, stats && stats.open ? speed(stats.down) + ' arriving' : null].filter(Boolean).join('  ·  ')),
      row('Frames', q ? q.totalVideoFrames + ' shown  ·  ' + q.droppedVideoFrames + ' dropped' : ''),
      row('Buffer', buffered ? buffered.toFixed(1) + ' s' : ''),
      row('Position', p ? clock(p.time()) + ' / ' + clock(d) : ''),
      row('Release', hit.name), row('Addon', hit.addon),
      src && src.torbox ? row('Source', 'TorBox') : stats && stats.open ? [row('Swarm', plural(stats.peers, 'peer') + '  ·  ' + (bytes(stats.downloaded) || '0 B') + ' in'),
        row('Pieces', stats.have + ' of ' + stats.pieces)] : row('Source', 'Direct link'),
      row('File', [fileSize ? bytes(fileSize) : null, src && src.file ? String(src.file.name).split(/[\/]/).pop() : null].filter(Boolean).join('  ·  '))]);
  }
}
