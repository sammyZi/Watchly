// The player, as Player.kt has it: Opening while the torrent's file list comes in, the loading ring until
// the first frame, then the top bar, the seek bar and the control row over the film, the ±10 s flash,
// the paused card, Up next, and the panels: audio & subtitles, sources, speed, stats.
'use strict';
let playing = null;
let sleepStep = 0, sleepT = 0, sleepEnds = 0;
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
// which(files) → a Promise of the place of the one the viewer picks, for a pack whose names don't say.
function resolveStream(ctx, hit, which) {
  if (hit.direct) {
    const hints = hit.stream.behaviorHints || {}, want = hints.proxyHeaders && hints.proxyHeaders.request, name = hints.filename || hit.stream.url.split(/[?#]/)[0];
    // Headers its server wants with every request: the service sends them, as a TV's player can't.
    // A media server's gets its address of now, and the sign-in (servers.js).
    if (!want || !Object.keys(want).length) return signed(hit.stream.url).then(url => ({ url, name }));
    return TV.service().then(base => ({ url: base + '/link?h=' + enc(JSON.stringify(want)) + '&url=' + enc(hit.stream.url), name }));
  }
  if (hit.external) return Promise.reject(new Error('This one opens in another app.'));
  // Cached on TorBox: its servers, not the swarm. Anything it can't do falls back to the peers.
  if (torboxKey() && !TorBox.missing[hit.id] && !hit.fromPeers) return torboxLink(hit, ctx, which).then(l => l ? { url: l.url, torbox: true, file: { name: l.name, size: l.size } } : swarmStream(ctx, hit, which), e => { toast(e.message); return swarmStream(ctx, hit, which); });
  return swarmStream(ctx, hit, which);
}
// What the service is asked with: the file meant, the release's own trackers, and where it resumes.
function swarmAsk(ctx, hit) {
  const s = hit.stream;
  const q = (s.sources || []).filter(x => /^tracker:/.test(x)).map(x => '&tr=' + enc(x.slice(8))).join('') + (settings().addTrackers ? '' : '&x=0') + (settings().cacheCapMb ? '&cap=' + settings().cacheCapMb : '');
  // Where it resumes, as a share of the film: the service fetches that piece alongside the start, not after.
  const spot = ctx.start > 0 && spotOf(ctx.videoId), d = (spot && spot.d) || (parseInt(ctx.meta && ctx.meta.runtime) || 0) * 60;
  const at = spot !== false && d > ctx.start ? '&at='+ (ctx.start / d).toFixed(4) : '';
  const n = absoluteOf(ctx); // "Show - 723": its files may have only that number
  return { q, file: 'idx=' + (s.fileIdx != null ? s.fileIdx : -1) + (ctx.episode ? '&s=' + ctx.season + '&e=' + ctx.episode + (n && n !== ctx.episode ? '&a=' + n : '') : ''), at };
}
// Watch.kt's keepWarm: the release a title's page would play, its peers, file list and start got ready while the page is
// on show, more of its start once that was [WARM_STAYED_MS] — Play then goes on with it. Let go of half a minute after the page has gone, unless it plays or is asked for
// again. Not with TorBox, which may have the film, nor a link, which needs none of it.
const WARM_STAYED_MS = 5000; // Calibration knob, the phone's.
let warmHash = null, warmFile = '', coolT = 0, stayedT = 0; // warmFile: the episode of it, a pack holding several
function keepWarm(ctx, hit) {
  if (!settings().warmUp || hit.direct || hit.external || torboxKey()) return;
  clearTimeout(coolT);
  const hash = hit.stream.infoHash.toLowerCase(), a = swarmAsk(ctx, hit);
  if (warmHash === hash && warmFile === a.file) return;
  warmHash = hash; warmFile = a.file;
  const ask = more => TV.service().then(base => { if (warmHash === hash && warmFile === a.file) return TV.getJSON(base + '/' + hash + '/warm?' + a.file + a.at + a.q + more, 5000); }).catch(() => {});
  ask('');
  clearTimeout(stayedT);
  stayedT = setTimeout(() => ask('&stayed=1'), WARM_STAYED_MS);
}
function letCool() {
  clearTimeout(coolT); clearTimeout(stayedT);
  const hash = warmHash;
  if (hash) coolT = setTimeout(() => { warmHash = null; TV.service().then(base => TV.getJSON(base + '/' + hash + '/cool', 5000)).catch(() => {}); }, 30000);
}
function swarmStream(ctx, hit, which) {
  const hash = hit.stream.infoHash.toLowerCase(), a = swarmAsk(ctx, hit), q = a.q;
  return TV.service().then(base => TV.getJSON(base + '/' + hash + '/create?' + a.file + a.at + q, 75000).then(r => {
    let idx = r.idx;
    const fake = runnableWarning(r.files);
    if (fake) toast(fake);
    // A watch party's film: the leader's file, by name, whatever this engine numbers it. And before the viewer is asked, the addon's word for it.
    const want = hit.wantFile || (idx === PICK.ASK && (hit.stream.behaviorHints || {}).filename);
    if (want) { const i = r.files.findIndex(f => fileBase(f.name) === fileBase(want)); if (i >= 0) idx = i; }
    return (idx === PICK.ASK ? which(r.files) : Promise.resolve(idx)).then(i => {
      if (i < 0) throw new Error('No video in this release.');
      return { url: base + '/' + hash + '/' + i + '?' + q.slice(1), base, hash, idx: i, file: r.files[i] };
    });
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
// The remote's Next pressed twice, the second time while the next episode was still opening, went on again: not this soon.
const NEXT_SETTLE_MS = 8000;
// Episodes in a row with nobody touching the remote, the one ending included, before it asks whether anyone is there.
const STILL_AFTER = 3;
// How long what a film holds stays up as it starts, once all of it is there.
const WARNINGS_MS = 5000;
// The chapter playing at [at]; null before the first, or with none.
function chapterAt(chapters, at) { return chapters.filter(c => c.at <= at + 0.5).pop() || null; }
// A key held down walks up these: ten seconds at first, two minutes once hunting for a scene.
function stepFor(repeat) { return repeat < 3 ? 10 : repeat < 8 ? 30 : repeat < 16 ? 60 : 120; }
// The longest a film is held back for more of it to come in. Android has no such end; here the service's word for how
// much is in is all there is to go by. Calibration knob.
const HOLD_MAX_MS = 45000;
// A TorBox link given to the TV that hasn't played a second of film in this long goes to the peers instead (Watch.kt).
const TORBOX_STALL_MS = 45000;
// A stream that ends this far from its length gave up: it is opened again, at most this many times (Player.kt).
const EARLY_END_S = 60, MAX_RECOVERIES = 3;
// Up next comes on this long before the end, and goes on by itself with this little left (Player.kt).
const UP_NEXT_S = 30, NEXT_LEFT_S = 0.5;
let keptRate = 1; // the speed picked last: the next film's too, until the app is closed
function playHit(ctx, hit, allHits) {
  if (playing) playing.close(true);
  clearTimeout(coolT); clearTimeout(stayedT); warmHash = null; // what was made ready is played, or gives way to what is
  const m = ctx.meta;
  const series = m.type === 'series' && ctx.season != null;
  const epLine = series ? epCode(ctx.season, ctx.episode) + (ctx.epTitle ? '  ·  ' + ctx.epTitle : '') : '';
  const torrent = !hit.direct;
  const set = settings(), openedAt = Date.now();
  let p = null, closed = false, started = false, bar = false, hideT = 0, pausedT = 0, saveT = 0, tick = 0, statsT = 0;
  let stats = null, rate = Party.room && !Party.room.leader ? 1 : keptRate, cues = [], subOn = null, subDelay = 0 /* s; less than none: earlier */, subDone = false, showStats = false, upNext = null, upCancelled = false;
  let scrubAt = null, scrubN = 0, scrubT = 0, flashSum = 0, flashT = 0;
  const added = ctx.subs = ctx.subs || (spotOf(ctx.videoId) || {}).subs || []; // found online, now or when it was last on: saveSpot keeps them
  let src = null, ownT = 0, ownSubs = []; // the file's own subtitle tracks, from the engine as it streams
  let fileAudio = []; // an .mkv's audio tracks, as the engine read them: for a player that can't list them itself
  let held = false, filled = 0, shown = 0; // open and waiting for enough film; how much of that is in; the ring's figure
  let ended = false; // it has played to its end
  let gone = false, nextFound = null; // on its way to another episode, this one's spot saved; the next one's sources
  let lastAt = ctx.start || 0, played = 0, stallT = 0, recoveries = 0; // the spot last seen (a player that failed or ended tells another), and seconds played
  let chapters = [], warns = null, askL = null, shownCue = ''; // askL: "Are you still watching?" is up; the line on screen, as the file has it

  const el = h('div.page.player');
  // The remote used, here or in a panel over it: the episodes that came on by themselves count from none again.
  ['keydown', 'click'].forEach(k => el.addEventListener(k, () => { ctx.untouched = 0; }, true));
  // How often the key held down has repeated. A TV that doesn't say so sends more of them with no key up between (shell.js).
  let downKey = 0, downAt = 0, repeats = 0;
  el.addEventListener('keydown', e => {
    repeats = e.repeat || (e.keyCode === downKey && Date.now() - downAt < 400) ? repeats + 1 : 0;
    downKey = e.keyCode; downAt = Date.now();
  }, true);
  el.addEventListener('keyup', () => { downKey = repeats = 0; }, true);
  const letters = set.subtitles;
  const subsEl = h('div.subs' + (letters.yellow ? '.yellow' : '') + (letters.box ? '.box' : letters.edge === 'outline' ? '' : '.edge' + letters.edge) + (letters.font === 'serif' ? '.serif' : ''));
  subsEl.style.setProperty('--raise', letters.raise + '%');
  const stall = h('div.stall', null, spinner(56));
  const title = h('div.t-display.one', { text: m.name, style: 'font-size:26rem;line-height:32rem' });
  const clockEl = h('div.t-title'), endsEl = h('div.t-meta'), pill = h('div.pill');
  const tmL = h('div.tm.l', { text: '0:00' }), tmR = h('div.tm.r', { text: '0:00' });
  // leap: the stretch a jump on the bar covers; spans: the recap, intro and credits, over the played part too, so each stays
  // where it is once passed; ticks: a gap where each chapter begins.
  const fill = h('div.fill'), leap = h('div.leap'), spans = h('div'), ticks = h('div'), knob = h('div.knob'), bubble = h('div.bubble', null, [h('div.t-label.semi.clamp2'), h('div.b'), h('div.d')]);
  const seek = h('div.f.seekbar', null, [tmL, h('div.trk', null, [h('div.rail2', null, [fill, leap, spans, ticks]), knob, bubble]), tmR]);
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
  // Skip recap, intro and credits (IntroDb): over the picture while one runs; OK presses it while the bar is hidden. [skip] is the one on now.
  let known = [], skip = null, introSkipped = false;
  const skipEl = h('button.f.fx.skipintro', { onclick: () => skipOn(), style: 'display:none' }, [h('span', { text: 'Skip intro' }), icon('chevrons-right', 20)]);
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
  // A pack whose names don't say which one was asked for (App.kt's sheet), over the cover. Nothing plays until it is answered.
  const which = files => new Promise(ok => {
    if (closed) return;
    const l = sheet('Which file?', files.map((f, i) => ({ value: i, label: f.name, hint: bytes(f.length || f.size) })).filter(o => PICK.VIDEO.test(o.label)), undefined, ok, { parent: el, onDismiss: close });
    l.el.style.zIndex = 61;
  });
  Promise.all([resolveStream(ctx, hit, which), TV.player()]).then(r => {
    if (closed) return;
    src = r[0];
    // The film's sound tracks are read before it opens: what this TV can't play is switched or converted (sound.js).
    p = withSound(r[1], { name: src.file ? src.file.name : src.name || '', lang: set.audioLang, say: toast });
    // Kept with the file it plays, so Resume has the one picked and doesn't ask again.
    ctx.hit = hit; ctx.stream = Object.assign({}, hit.stream, src.hash ? { fileIdx: src.idx } : src.torbox ? { torboxFile: src.file.name } : null);
    swap(cover, [h('div.loading', null, [h('div.blur', { bg: cardArt(wideOf(m)) }), h('div.shade'), h('div.rowx', null, [
      h('div.l', null, [titleMark(m, 96, 460), epLine ? h('div.t-title', { text: epLine, style: 'margin-top:14rem' }) : null,
        h('div.live', null, [h('div.d'), h('div.t-body.muted', { text: torrent ? 'Finding peers' : 'Buffering…' })])]),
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
      : stats.peers ? 'Connected to ' + plural(stats.peers, 'peer') + rate : 'Finding peers';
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
    if (kind === 'opened' && !closed) {
      applyFit(settings().playerScale);
      if (rate !== 1) setRate(rate);
      // Not from the start of it all: reading the sound tracks and converting one take time of their own.
      played = 0;
      clearTimeout(stallT);
      if (src.torbox) stallT = setTimeout(() => {
        if (played < 1 && !(started && p.paused())) leaveTorBox('TorBox didn\'t start — trying peers. If this won\'t play either, this release\'s video may not suit this device: try another.');
      }, TORBOX_STALL_MS);
      return;
    }
    if (closed || (held && kind !== 'error')) return;
    if (kind === 'buffering') el.classList.toggle('stalled', !!detail && started);
    if (kind === 'playing' && !started) {
      started = true;
      clear(cover); cover.style.display = 'none';
      pickAudio();
      skipsOf(m.id, series ? ctx.season : null, series ? ctx.episode : null).then(x => {
        if (closed) return;
        known = x;
        swap(spans, onBar(known, p.duration()).map(s => h('div.span', { style: 'left:' + s.left + '%;width:' + s.width + '%;background:' + s.colour })));
      });
      // Samsung: the file's own subtitle tracks, from AVPlay itself.
      if (p.textTracks && !ownSubs.length) {
        ownSubs = p.textTracks().map(t => ({ id: 'own' + t.id, native: t.id, lang: t.lang, from: 'In the video' }));
        ownSubOn();
      } else if (!src.base || !/\.mkv$/i.test(src.file ? src.file.name : '')) ownSubOn(); // no tracks of its own to wait for
      // The .mkv's chapters: with its sound tracks, or in the bytes the player has read since.
      if (p.chapters().length) setChapters(p.chapters());
      else if (src.base && /\.mkv$/i.test(src.file ? src.file.name : '')) TV.getJSON(src.base + '/' + src.hash + '/' + src.idx + '/subs', 5000).then(r => { if (!closed) setChapters(r.chapters || []); }, () => {});
      // As it starts from the top; not again on Resume.
      if (set.contentWarnings && isImdb(m.id) && p.time() <= 60) {
        Promise.all([tmdbTitle(m.id, m.type), contentGuide(m.id)]).then(r => { if (!closed) warnings(r[0] && r[0].cert, r[1].slice(0, 3)); });
      }
      showBar(controls.querySelector('[data-k="play"]'));
    }
    if (kind === 'playing') { el.classList.remove('stalled'); ended = false; }
    if (kind === 'ended') {
      // Where it stopped, rather than out of the film or on to the next one.
      if (p.duration() > 0 && lastAt < p.duration() - EARLY_END_S && recoveries < MAX_RECOVERIES) { recoveries++; played = 0; p.reload(lastAt); return; }
      ended = true;
      save();
      if (SLEEP[sleepStep] < 0) { sleepStep = 0; close(); }
      else if (drv.guest()) closeLayer(layer); // still in the party: what comes next is the leader's to open (party.js)
      else if (nextEp() && !upCancelled) autoNext(); else close();
    }
    if (kind === 'error') fail(detail);
    if (kind === 'subtitle' && subOn && subOn.native != null && p) {
      const now = p.time();
      cues = detail.text ? [embeddedCue([now * 1000, detail.duration || 3000, detail.text])] : [];
    }
  }
  function fail(msg) {
    if (closed || leaveTorBox('TorBox stopped — streaming from peers instead.')) return;
    close();
    toast(msg || 'This source didn’t play. Try another.');
  }
  // Watch.kt's leaveTorBox: the same file from peers, from where it got to. false when it isn't TorBox's.
  function leaveTorBox(note) {
    if (!src || !src.torbox || gone) return false;
    toast(note);
    playHit(Object.assign({}, ctx, { start: lastAt }), Object.assign({}, hit, { fromPeers: true, wantFile: src.file.name }), allHits);
    return true;
  }
  function cleanup() {
    closed = true;
    [hideT, pausedT, scrubT, flashT, stallT].forEach(clearTimeout);
    [tick, saveT, statsT, ownT].forEach(clearInterval);
    drv.stop();
    if (p) p.stop();
    setRate(1);
    document.body.classList.remove('playing');
    if (playing && playing.layer === layer) playing = null;
  }
  playing.layer = layer;
  // What is on, on the phone used as the remote (remote.js), with its own play, seek and next.
  playing.film = {
    title: m.name, sub: epLine, art: cardArt(posterOf(m)),
    at: () => scrubAt != null ? scrubAt : p && started ? p.time() : 0, duration: () => p && started ? p.duration() : 0, paused: () => !p || p.paused(), next: () => series && !led() && !!nextEp(),
    toggle: () => { ctx.untouched = 0; if (started) { toggle(); showBar(); } },
    seek: s => { ctx.untouched = 0; if (!started) return; s = Math.max(0, Math.min(p.duration() - 1, s)); if (!drv.onSeek(s)) p.seek(s); update(); showBar(seek); },
    goNext: () => { ctx.untouched = 0; goNext(); }
  };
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
  function madeBy() { return kidsOn() ? Promise.resolve([]) : tmdbTitle(m.id, m.type).then(t => (t && t.studios) || []); }
  function paintPaused() {
    if (bar || askL || !p || !p.paused()) return;
    const t = p.time(), d = p.duration(), ep = series && episodes()[epIndex()], plot = (ep && (ep.overview || ep.description)) || m.description;
    swap(pausedCard, h('div.col', null, [
      h('div.t-over.muted', { text: 'You’re watching' }), h('div', { style: 'margin:12rem 0' }, markAndStudio(m, madeBy(), 90, 420, true)),
      epLine ? h('div.t-title', { text: epLine }) : null, facts(m, '.gap10'),
      plot ? h('div.t-body.muted.clamp4.gap14', { text: plot }) : null,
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
      ctl('more', 'More', moreSheet, { icon: 'ellipsis', on: showStats || settings().playerScale !== 'fit' }));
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
    const part = s => d ? Math.max(0, Math.min(1, s / d)) : 0, frac = part(t), was = part(p.time());
    fill.style.width = Math.min(frac, was) * 100 + '%';
    leap.style.left = Math.min(frac, was) * 100 + '%';
    leap.style.width = Math.abs(frac - was) * 100 + '%';
    knob.style.left = frac * 100 + '%';
    tmL.textContent = clock(t);
    tmR.textContent = d ? '−' + clock(d - t) : '';
    const now = new Date();
    clockEl.textContent = timeOfDay(now);
    endsEl.textContent = d ? 'Ends at ' + timeOfDay(new Date(now.getTime() + (d - p.time()) * 1000 / rate)) : '';
  }
  function update() {
    if (!p || !started) return;
    const d = p.duration(), t = p.time();
    if (t > lastAt && t - lastAt <= 3) played += t - lastAt;
    if (played > 5) recoveries = 0; // it went on well since: the next break is a new one, not the last of three
    if (t > 0 && (!d || t < d)) lastAt = t; // Chrome puts a film that ended at its very end, wherever it broke off
    if (bar || scrubAt != null) paintBar();
    const live = p.time() - subDelay;
    if (pics.length || picOn) showPic(live);
    const lines = cues.filter(c => c.s <= live && c.e >= live).map(c => c.text), cue = lines.join('\n');
    if (shownCue !== cue) {
      shownCue = cue;
      const text = set.hideSounds ? lines.map(withoutSounds).filter(Boolean).join('\n') : cue;
      swap(subsEl, text ? h('span', { text, style: 'font-size:' + SUB_SIZES[settings().subtitles.size] + 'rem' }) : null);
    }
    if (warns) warnTick();
    // By the film's own spot: paused it waits, and rewound out of it the card goes and comes back.
    const left = d - lastAt;
    if (series && !gone && !drv.guest() && d > 60 && left <= UP_NEXT_S && !upCancelled && !askL && SLEEP[sleepStep] >= 0 && nextEp()) {
      if (!upNext) showUpNext();
      upNext.left(left);
      if (left <= NEXT_LEFT_S && !p.paused()) return autoNext();
    } else cancelUpNext(true);
    if (showStats) paintStats();
    if (series && !led() && !nextFound && nextEp() && d > 60 && (p.time() / d >= NEXT_FINISHES || d - p.time() <= 600)) readyNext();
    if (known.length) {
      const on = skipAt(known, p.time(), d, () => series && !drv.guest() && !upCancelled && SLEEP[sleepStep] >= 0 && !!nextEp());
      if (on && on !== skip) skipEl.firstChild.textContent = tr(on.span);
      skip = on;
      // By itself once per episode, as Android: rewound into it, the button instead. A guest's would only be asked about.
      // Never a recap: after months away it is what the viewer needs. Nor the credits.
      if (on && on.span === 'Skip intro' && set.autoSkipIntro && !drv.guest() && !introSkipped && !p.paused()) { skipOn(); toast('Skipped intro'); return; }
      const shown = on && !upNext;
      if (!shown && document.activeElement === skipEl) TV.focus(seek);
      skipEl.style.display = shown ? '' : 'none';
    }
  }
  function skipOn() {
    if (!p || !skip) return;
    if (skip.span === 'Skip intro') introSkipped = true;
    // Nothing after the credits: skipping them is the next episode.
    if (skip.span === 'Skip credits' && toTheEnd(skip, p.duration())) goNext(true);
    else if (!drv.onSeek(skip.end)) p.seek(skip.end);
    skipEl.style.display = 'none';
    if (document.activeElement === skipEl) TV.focus(seek);
  }

  function setChapters(list) {
    const d = p.duration();
    chapters = list;
    swap(ticks, list.filter(c => c.at > 1 && c.at < d).map(c => h('div.tick', { style: 'left:' + c.at / d * 100 + '%' })));
  }

  // What the film holds (PlayerParts.kt's Warnings): the bar glides down, and just behind it each line fades in as it slides
  // down to its place, the next one starting before it has settled; they leave the same way backwards. Gone at once when
  // something else needs the corner, and back after unless it had all been shown.
  function warnings(cert, list) {
    if (!cert && !list.length) return;
    const lines = [cert ? h('div.wcert', { text: cert }) : null].concat(list.map(w => h('div', null, [h('b', { text: w.what }), '  ·  ', h('span', { text: w.word })]))).filter(Boolean);
    warns = { el: h('div.warns', null, [h('div.wbar'), h('div', null, lines)]), turns: lines.length + 3, since: 0 };
    el.appendChild(warns.el);
    warnMove(0);
  }
  // A line starts [ms], its turn, after the one before it and takes three and a half of them; run in reverse when [back].
  // All at once in none.
  function warnMove(ms, back) {
    const all = warns.turns, ease = back ? 'cubic-bezier(.8,0,.6,1)' : 'cubic-bezier(.4,0,.2,1)';
    const part = (what, from, turns) => what + (ms ? ' ' + turns * ms + 'ms ' + ease + ' ' + (back ? all - from - turns : from) * ms + 'ms' : ' 150ms');
    warns.el.firstChild.style.transition = part('opacity', 0, 2) + ', ' + part('transform', 0, all);
    Array.prototype.forEach.call(warns.el.lastChild.children, (x, i) => { x.style.transition = part('opacity', i + 0.5, 3.5) + ', ' + part('transform', i + 0.5, 3.5); });
  }
  function warnTick() {
    const w = warns, clear = !bar && !showStats && !upNext && !askL && topLayer() === layer, passed = Date.now() - w.since;
    const gone = (ms, back) => { warnMove(ms, back); w.el.classList.remove('on'); };
    if (w.leaving) { if (Date.now() > w.leaving) { el.removeChild(w.el); warns = null; } return; }
    if (clear && !w.since) { w.since = Date.now(); warnMove(170); w.el.classList.add('on'); }
    else if (w.since && !clear) { gone(0); w.since = 0; if (passed >= w.turns * 170) w.leaving = Date.now() + 200; }
    else if (w.since && passed >= w.turns * 170 + WARNINGS_MS) { gone(100, true); w.leaving = Date.now() + w.turns * 100 + 100; }
  }

  /* ---- Seeking: the bar scrubs with growing steps; with the bar hidden, ±10 s and the flash ---- */
  function scrub(dir, step) {
    if (!p) return;
    scrubN++;
    step = step || (scrubN < 4 ? 10 : scrubN < 8 ? 30 : scrubN < 12 ? 60 : 120);
    const d = p.duration() || 1e9;
    scrubAt = Math.max(0, Math.min(d - 1, (scrubAt != null ? scrubAt : p.time()) + dir * step));
    seek.classList.add('scrub');
    seek.classList.toggle('back', scrubAt < p.time());
    const words = bubble.children, on = chapterAt(chapters, scrubAt), wide = bubble.parentNode.offsetWidth / remPx();
    words[0].textContent = on ? tr(on.name) : '';
    words[1].textContent = clock(scrubAt);
    words[2].textContent = delta(scrubAt - p.time());
    bubble.style.left = Math.max(0, Math.min(wide - 220, wide * scrubAt / d - 110)) + 'rem';
    update();
    clearTimeout(scrubT);
    scrubT = setTimeout(() => { if (!drv.onSeek(scrubAt)) p.seek(scrubAt); scrubDone(); }, 700);
  }
  function scrubDone() {
    clearTimeout(scrubT);
    scrubAt = null; scrubN = 0;
    seek.classList.remove('scrub'); el.classList.remove('skim');
    if (bar) armHide();
  }
  // Player.kt's nudge: a press jumps at once; held down, the steps grow and one jump is made at the end, as each one has
  // the film loading anew. With the bar hidden, the seek bar alone shows where to.
  function skim(dir) {
    if (!repeats || !started) return jump(dir * 10);
    if (!bar) el.classList.add('skim');
    scrub(dir, stepFor(repeats));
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
    if (k === 'ff' || k === 'rw') { skim(k === 'ff' ? 1 : -1); return true; }
    if (k === 'stop') { close(); return true; }
    if (k === 'back') return false;
    if (k === 'next' || k === 'prev') {
      const v = series && !led() && !upNext && (k === 'next' ? nextEp() : prevEp());
      if (v && (started || Date.now() - openedAt > NEXT_SETTLE_MS)) { if (k === 'next') goNext(); else playEpisode(v, 0); }
      return true;
    }
    if (!started) return true;
    if (upNext && upNext.contains(document.activeElement)) { if (k === 'up' || k === 'down') return true; return false; }
    if (!bar) {
      if (k === 'left' || k === 'right') { skim(k === 'right' ? 1 : -1); return true; }
      if (k === 'ok' && skipEl.style.display !== 'none') { skipOn(); return true; }
      if (k === 'ok') { toggle(); showBar(controls.querySelector('[data-k="play"]')); return true; }
      showBar(k === 'down' ? controls.querySelector('[data-k="play"]') : seek);
      return true;
    }
    armHide();
    if (document.activeElement === seek) {
      if (k === 'left' || k === 'right') { scrub(k === 'right' ? 1 : -1); return true; }
      if (k === 'ok') { toggle(); return true; }
      if (k === 'up' && skipEl.style.display !== 'none') { TV.focus(skipEl); return true; } // it stands over the bar
      if (k === 'up') { clearTimeout(hideT); hideBar(); return true; } // Player.kt: up from the seek bar puts the bar away
    }
    if (document.activeElement === skipEl && k !== 'ok') { if (k === 'down') TV.focus(seek); if (k === 'up') { clearTimeout(hideT); hideBar(); } return true; }
    if (k === 'up' && controls.contains(document.activeElement)) { TV.focus(seek); return true; }
    return false;
  }
  function back() {
    if (upNext) { cancelUpNext(); return; }
    if (scrubAt != null) { scrubDone(); update(); return; } // the jump isn't made after all
    if (bar && started) { clearTimeout(hideT); hideBar(); return; }
    close();
  }

  /* ---- Episodes ---- */
  function episodes() { return episodesOf(ctx.meta).filter(v => v.season > 0 || ctx.season === 0); }
  function epIndex() { return episodes().findIndex(v => v.id === ctx.videoId); }
  function nextEp() { const l = episodes(), i = epIndex(); return i >= 0 ? l.slice(i + 1).find(v => isOut(v)) : null; } // one not out yet has nothing to play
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
      TV.getJSON(src.base + '/' + src.hash + '/next?' + swarmAsk({ meta: ctx.meta, season: v.season, episode: v.episode, videoId: v.id }, best).file, 5000).catch(() => {});
    });
  }
  // done: the rest of this one was skipped, so it counts as watched however long its credits are.
  function goNext(done, untouched) {
    const d = p ? p.duration() : 0;
    playEpisode(nextEp(), 0, d > 0 && (done || p.time() / d >= NEXT_FINISHES), untouched);
  }
  // On by itself as an episode ends, but not all night: after a few with the remote untouched it asks first.
  function autoNext() {
    if (askL || gone) return;
    cancelUpNext(true);
    const n = ctx.untouched || 0;
    if (!set.stillWatching || n < STILL_AFTER - 1 || Party.room) return goNext(false, n + 1);
    while (topLayer() !== layer) closeLayer(topLayer());
    clearTimeout(hideT);
    hideBar();
    p.pause();
    save();
    const go = tvButton('Keep watching', () => { const l = askL; askL = null; closeLayer(l); goNext(); }, { icon: 'play', primary: true });
    const card = h('div.askstill', null, [h('div.t-display', { text: 'Are you still watching?' }), h('div.t-title', { text: m.name }), h('div.row', { 'data-row': '1' }, [go, tvButton('I’m done', close)])]);
    openLayer(askL = { el: card, root: card, onBack: close }, el);
  }
  function playEpisode(v, from, finished, untouched) {
    if (gone) return; // pressed again while its sources are being found
    save(true, finished);
    gone = true;
    const next = { meta: ctx.meta, videoId: v.id, season: v.season, episode: v.episode, epTitle: v.name || v.title || '', still: v.thumbnail, start: from, untouched };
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
      if (!best) {
        gone = false;
        toast('No sources found for ' + epCode(v.season, v.episode) + '.');
        // Played to its end already: play() would start it over on some TVs.
        if (ended) return close();
        if (v.id === (nextEp() || {}).id) upCancelled = true; // not offered again, to be looked for again
        cover.style.display = 'none';
        if (p) p.play();
        return;
      }
      playHit(next, best, r.hits);
    });
  }
  function episodesPanel() {
    const eps = episodesOf(ctx.meta), seasons = eps.map(v => v.season).filter((s, i, all) => all.indexOf(s) === i); // specials after the seasons
    // Read once: a show can have a thousand of them, and each look by ratioOf reads the whole history again.
    const all = history(), ticked = marks();
    const partOf = v => ticked[v.id] || syncedEp(v.id) ? 1 : all[v.id] ? all[v.id].t / all[v.id].d : 0;
    let season = ctx.season;
    const chips = h('div.in'), rows = h('div.in');
    const box = h('div.sheet.epsheet', null, [h('div.t-display', { text: 'Episodes' }), seasons.length > 1 ? h('div.track', { 'data-row': '1' }, chips) : null, h('div.vscroll', { 'data-margin': '24' }, rows)]);
    const l = { el: h('div.sheetwrap', null, box), root: box, onBack: () => closeLayer(l) };
    seasons.forEach(s => {
      const mine = eps.filter(v => v.season === s && isOut(v));
      const c = chip(s ? 'Season ' + s : 'Specials', s === season, () => {
        season = s;
        Array.prototype.forEach.call(chips.children, x => x.classList.toggle('on', x === c));
        paint();
      });
      // A green tick on a season watched through.
      if (mine.length && mine.every(v => partOf(v) >= WATCHED_AT)) c.appendChild(icon('check', 16));
      chips.appendChild(c);
    });
    function paint() {
      const shown = eps.filter(v => v.season === season), at = shown.findIndex(v => v.id === ctx.videoId), s = season;
      let stills = {}; // TMDB's, laid on where they come in: metahub has none past season 1 for much of anime
      slideTo(rows, 'y', 0);
      feedGrid(rows, shown, v => {
        const r = partOf(v), on = v.id === ctx.videoId, hidden = set.hideSpoilers && !on && r < STARTED;
        return h('button.f.fx.ring.eprow' + (on ? '.on' : ''), { 'data-first': on || null, onclick: () => { closeLayer(l); if (!on) playEpisode(v, 0); } }, [
          h('div.epart', null, [h('div.art' + (hidden ? '.spoiler' : ''), { bg: stills[v.episode] || cardArt(v.thumbnail || wideOf(m)) }), r > 0 && r < WATCHED_AT ? progressLine(r) : null, r >= WATCHED_AT ? h('div.done', null, icon('check', 13)) : null]),
          h('div.tx', null, [h('div.t-label.semi.clamp2', { text: hidden ? 'Episode ' + v.episode : v.episode + '. ' + (v.name || v.title || 'Episode ' + v.episode) }),
            r >= WATCHED_AT ? h('div.t-meta.good.semi', { text: 'Watched' }) : null, on ? h('div.t-meta', { text: 'Now playing' }) : null])]);
      }, at + 1 + GRID_FIRST);
      if (s > 0) tmdbStills(m.id, s).then(map => {
        if (season !== s) return;
        stills = map;
        Array.prototype.forEach.call(rows.children, (b, i) => { const u = map[shown[i].episode]; if (u) b.querySelector('.art').style.backgroundImage = 'url(' + JSON.stringify(u) + ')'; });
      });
    }
    paint();
    openLayer(l, el);
    // The row of seasons opens at this one, and up from the list goes to it.
    const now = chips.querySelector('.on');
    if (seasons.length > 1 && now) { chips.parentNode._last = now; TV.reveal(now); }
  }

  /* ---- Up next: half a minute before the end ---- */
  function showUpNext() {
    const v = nextEp(), hidden = spoils(v.id);
    let n = -1;
    const fb = h('div.fillbar', { style: 'width:0%' });
    const go = h('button.f.fx.playfill', { onclick: () => { cancelUpNext(true); goNext(); } }, [fb, icon('play', 18), h('span', { text: 'Play' })]);
    const label = go.querySelector('span');
    upNext = h('div.upnext', null, [h('div.still.art', { bg: cardArt((!hidden && v.thumbnail) || wideOf(m)) }), h('div.col', null, [
      h('div.t-over.muted', { text: 'Next episode' }), h('div.t-title.clamp2', { text: 'E' + v.episode + (hidden ? '' : ' · ' + (v.name || v.title || '')), style: 'margin:4rem 0 14rem' }),
      h('div.row', { 'data-row': '1', style: 'gap:10rem' }, [go, h('button.f.fx.tvbtn', { onclick: () => cancelUpNext() }, h('span', { text: 'Cancel' }))])])]);
    el.appendChild(upNext);
    TV.focus(go);
    upNext.left = s => {
      s = Math.max(0, Math.ceil(s));
      if (s === n) return;
      n = s;
      fb.style.width = (UP_NEXT_S - n) / UP_NEXT_S * 100 + '%';
      label.textContent = tr('Play ' + n + 's');
    };
  }
  // for now: gone on, or rewound out of it. Else the viewer's word for this episode.
  function cancelUpNext(forNow) {
    if (!upNext) return;
    const at = upNext.contains(document.activeElement);
    el.removeChild(upNext);
    upNext = null;
    if (!forNow) upCancelled = true;
    if (at) TV.focus(seek);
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
    try {
      const set = on ? PGS.decode(Uint8Array.from(atob(on.data), ch => ch.charCodeAt(0))) : { w: pgsEl.width, h: pgsEl.height, objects: [] };
      // Up with the rest; a line at the top of the picture stays where it is.
      set.objects.forEach(o => { if (o.y > set.h / 2) o.y -= Math.round(set.h * letters.raise / 100); });
      PGS.draw(pgsEl, set);
      sizePic(set);
    } catch (e) { /* a set it can't read shows nothing */ }
  }
  // The size steps too, normal being the disc's (ExoView.kt's scaledPicture): about the bottom of the line, and inside the frame.
  // ponytail: the frame grows as one, so a set with a line up top as well stays as it is.
  function sizePic(set) {
    const o = set.objects, low = o.length && o.every(x => x.y > set.h / 2), k = SUB_SIZES[settings().subtitles.size] / SUB_SIZES.normal;
    if (!low || k === 1) { pgsEl.style.transform = ''; return; }
    const left = Math.min.apply(null, o.map(x => x.x)), right = Math.max.apply(null, o.map(x => x.x + x.w)), foot = Math.max.apply(null, o.map(x => x.y + x.h)), mid = (left + right) / 2;
    pgsEl.style.transform = 'scale(' + Math.min(k, 2 * Math.min(mid, set.w - mid) / (right - left)) + ')';
    pgsEl.style.transformOrigin = mid / set.w * 100 + '% ' + foot / set.h * 100 + '%';
  }
  // The film's own subtitles, once it lists them: in the Settings language, else the track the film has on, as Android.
  // With none of its own it plays without: online ones are only looked for when asked (Find subtitles).
  function ownSubOn() {
    if (subDone) return;
    // A "Forced" track has only the lines in another language: a full one first, be it one found online last time.
    const inLang = lang => lang && ownSubs.concat(added).filter(x => langCode(x.lang) === lang).sort((a, b) => /forced/i.test(a.from) - /forced/i.test(b.from))[0];
    const want = inLang(set.subLang) || inLang(set.subLang2) || ownSubs.filter(x => x.def)[0]; // the second language only where the first isn't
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
    // SubDL's are ZIPs: the service unpacks those.
    (s.zip ? TV.service().then(b => TV.getJSON(b + '/subfile?url=' + enc(s.url), 30000)).then(r => { if (r.error) throw new Error(r.error); return Uint8Array.from(atob(r.data), ch => ch.charCodeAt(0)); })
      : fetch(s.url).then(r => r.arrayBuffer()).then(b => new Uint8Array(b))).then(b => { if (subOn === s) cues = parseSubs(subText(b, s.lang)); if (!cues.length) toast('Couldn’t read those subtitles.'); }, () => toast('Couldn’t load those subtitles.'));
  }
  // Sync to this line: the press is when a line began; the nearest line in the file is moved to it.
  let syncNote = '', anchored = null;
  function syncLine() {
    if (!p || !cues.length) { syncNote = 'No line near that moment. Press just as someone starts speaking.'; return; }
    const was = subDelay * 1000;
    const hit2 = syncMatch(cues.map(c => Math.round(c.s * 1000)), p.time() * 1000, was, anchored);
    if (!hit2) { syncNote = 'No line near that moment. Press just as someone starts speaking.'; return; }
    anchored = hit2.lineMs;
    if (Math.abs(hit2.delayMs - was) < 150) { syncNote = 'Already in sync.'; return; }
    subDelay = Math.round(hit2.delayMs / 100) / 10;
    syncNote = 'Synced. Subtitles now show ' + Math.abs(hit2.delayMs / 1000).toFixed(1) + ' s ' + (hit2.delayMs >= 0 ? 'later' : 'earlier') + '.';
  }
  // Find subtitles (SubtitleSearchSheet): the addons' and SubDL's, in a language, best match first.
  function findSubs(after) {
    let lang = settings().subLang || 'eng', found = null, asked = 0;
    const online = subtitlesFor(ctx, hit).catch(e => { toast('Subtitle search failed: ' + e.message); return []; });
    const opts = () => [{ value: '\u0000lang', label: 'Language: ' + langName(lang), hint: 'Change' }].concat(found == null ? [{ value: '\u0000wait', label: 'Searching…' }]
      : found.length ? found.map(s => ({ value: s.url, label: langName(s.lang), hint: s.name || s.from || '' })) : [{ value: '\u0000none', label: 'Nothing found in this language' }]);
    const l = sheet('Find subtitles', opts(), undefined, v => {
      if (v === '\u0000lang') return sheet('Subtitle language', LANGS.map(x => ({ value: x[0], label: x[1] })), lang, c => { lang = c; setSettings({ subLang: c }); search(); }, { parent: el });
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
    function rowBtn(label, on, onClick, first, mark) {
      return h('button.f.fx.trow2' + (on ? '.on' : ''), { onclick: onClick, 'data-first': first || null }, [h('div.ck' + (mark ? '.ic' : ''), null, mark ? icon(mark, 18) : on ? icon('check', 20) : null), h('div.lb', { text: label })]);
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
      subRows.push(rowBtn('Find subtitles online…', false, () => findSubs(paint), false, 'search'));
      if (subOn && subOn.native == null && !subOn.pgs) subRows.push(rowBtn('Sync to this line — press as someone starts speaking', false, () => { syncLine(); paint(); }, false, 'audio-lines'));
      if (syncNote) subRows.push(h('div.t-meta.faint', { text: syncNote, style: 'padding:6rem 14rem' }));
      const sizes = Object.keys(SUB_SIZES), st = settings().subtitles;
      const sizeAt = sizes.indexOf(st.size);
      const setSize = d => { const n = sizes[Math.max(0, Math.min(sizes.length - 1, sizeAt + d))]; setSettings({ subtitles: Object.assign({}, st, { size: n }) }); shownCue = null; if (picOn) picOn = {}; paint(); };
      const shift = d => { subDelay = d ? Math.round((subDelay + d) * 10) / 10 : 0; paint(); };
      const focused = panel.contains(document.activeElement) ? Array.prototype.indexOf.call(panel.querySelectorAll('.f'), document.activeElement) : -1;
      swap(panel, h('div.cols', null, [
        h('div.tcol', null, [h('div.t-display', { text: 'Audio' }), vscroll(audioCol)]),
        h('div.tcol', null, [h('div.t-display', { text: 'Subtitles' }), vscroll(subRows),
          h('div.steprow', { 'data-row': '1' }, [h('div.k', { text: 'Size' }), h('button.f.fx.step', { onclick: () => setSize(-1) }, icon('minus', 20)), h('div.v', { text: st.size[0].toUpperCase() + st.size.slice(1) }), h('button.f.fx.step', { onclick: () => setSize(1) }, icon('plus', 20))]),
          h('div.steprow', { 'data-row': '1' }, [h('div.k', { text: 'Timing' }), h('button.f.fx.step', { onclick: () => shift(-0.1) }, icon('minus', 20)), h('button.f.fx.v' + (subDelay ? '.off' : ''), { onclick: () => shift(0), text: (subDelay < 0 ? '' : '+') + subDelay.toFixed(1) + ' s' }), h('button.f.fx.step', { onclick: () => shift(0.1) }, icon('plus', 20))])])]));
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
    const chips = h('div.chips', { 'data-row': '1' });
    const box = h('div.sheet', { style: 'width:560rem' }, [h('div.t-display', { text: 'Change stream' }), quals.length ? h('div', { style: 'flex:none;margin-bottom:16rem' }, chips) : null, h('div.vscroll', { 'data-margin': '80' }, rows)]);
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
    sheet('Playback speed', [0.5, 0.75, 1, 1.25, 1.5, 2].map(v => ({ value: v, label: v === 1 ? 'Normal' : v + '×' })), rate, v => { rate = keptRate = v; setRate(v); paintControls(); }, { parent: el });
  }
  function moreSheet() {
    const fit = SCALES.filter(s => s[0] === settings().playerScale)[0] || SCALES[0];
    const on = p && chapterAt(chapters, p.time());
    sheet('More', [chapters.length ? { value: 'chapters', label: 'Chapters', hint: on && on.name } : null,
      { value: 'fit', label: 'Picture', hint: fit[1] },
      { value: 'stats', label: 'Stats', hint: showStats ? 'On' : 'Off' },
      { value: 'sleep', label: 'Sleep timer', hint: sleepLabel() },
      { value: 'over', label: 'Start over', hint: 'From the beginning' }].filter(Boolean), undefined, v => {
      if (v === 'chapters') sheet('Chapters', chapters.map(c => ({ value: c.at, label: c.name, hint: clock(c.at) })), on ? on.at : undefined, at => { if (!drv.onSeek(at)) p.seek(at); }, { parent: el });
      if (v === 'fit') sheet('Picture', SCALES.map(s => ({ value: s[0], label: s[1] })), fit[0], f => { setSettings({ playerScale: f }); applyFit(f); }, { parent: el });
      if (v === 'sleep') {
        sleepStep = (sleepStep + 1) % SLEEP.length;
        clearTimeout(sleepT);
        // Outlives the episode, as on the phone: a timed one still pauses the next.
        sleepEnds = Date.now() + SLEEP[sleepStep] * 60000;
        if (SLEEP[sleepStep] > 0) sleepT = setTimeout(() => { if (playing && playing.pause) playing.pause(); sleepStep = 0; }, SLEEP[sleepStep] * 60000);
        toast(SLEEP[sleepStep] === 0 ? 'Sleep timer off' : SLEEP[sleepStep] < 0 ? 'Stop after this episode' : 'Pause in ' + SLEEP[sleepStep] + ' min');
      }
      if (v === 'stats') { showStats = !showStats; statsEl.style.display = showStats ? '' : 'none'; paintControls(); }
      if (v === 'over' && p) p.seek(0);
    }, { parent: el });
  }
  function sleepLabel() { const s = SLEEP[sleepStep]; return s === 0 ? 'Off' : s < 0 ? 'End of episode' : Math.max(1, Math.ceil((sleepEnds - Date.now()) / 60000)) + ' min left'; }
  function paintStats() {
    const v = document.getElementById('video');
    const row = (k, val) => val ? h('div.r', null, [h('span.k', { text: k }), h('span.v', null, [val])]) : null;
    // The release name says the codec; the element, the size; the file's size over its length, the average bitrate.
    const said = videoOf(hit.release || hit.name), d = p ? p.duration() : 0;
    const fileSize = (src && src.file && (src.file.size || src.file.length)) || hit.size;
    // Downloaded on from the picture, in running time at the film's average rate: the player's own buffer is a few seconds.
    const ahead = stats && stats.edge != null && src.file && d ? Math.max(0, stats.edge / src.file.length * d - p.time()) : null;
    const span = s => s >= 3600 ? Math.floor(s / 3600) + 'h ' + Math.floor(s % 3600 / 60) + 'm' : s >= 60 ? Math.floor(s / 60) + 'm ' + Math.floor(s % 60) + 's' : Math.floor(s) + ' s';
    const heard = (p && p.audioTracks ? p.audioTracks() : []).filter(a => a.on)[0] || {};
    const q = v && v.getVideoPlaybackQuality ? v.getVideoPlaybackQuality() : null;
    let buffered = 0;
    try { if (v && v.buffered.length) buffered = Math.max(0, v.buffered.end(v.buffered.length - 1) - v.currentTime); } catch (e) { /* none yet */ }
    swap(statsEl, [row('Player', TV.platform === 'tizen' ? 'Samsung AVPlay' : TV.platform === 'webos' ? 'webOS media' : 'HTML5 video'),
      row('Video', [said ? said.codec : null, v && v.videoWidth ? v.videoWidth + '×' + v.videoHeight : said ? said.width + '×' + said.height : null, said && said.fps !== 24 ? said.fps + ' fps' : null].filter(Boolean).join('  ·  ')),
      row('Audio', [heard.label, heard.rate ? Math.floor(heard.rate / 1000) + ' kHz' : null].filter(Boolean).join('  ·  ')),
      row('Bitrate', [fileSize && d ? (fileSize * 8 / d / 1e6).toFixed(1) + ' Mb/s average' : null, stats && stats.open ? speed(stats.down) + ' arriving' : null].filter(Boolean).join('  ·  ')),
      row('Frames', q ? q.totalVideoFrames + ' shown  ·  ' + q.droppedVideoFrames + ' dropped' : ''),
      row('Buffer', [ahead != null ? span(ahead) + ' downloaded' : null, buffered ? Math.floor(buffered) + ' s in the player' : null].filter(Boolean).join('  ·  ')),
      row('Position', p ? clock(p.time()) + ' / ' + clock(d) : ''),
      row('Release', hit.name), row('Addon', hit.addon),
      src && src.torbox ? row('Source', 'TorBox') : stats && stats.open ? [row('Swarm', plural(stats.peers, 'peer') + '  ·  ' + plural(stats.seeds, 'seed') + '  ·  ' + (bytes(stats.downloaded) || '0 B') + ' in'),
        row('Pieces', stats.have + ' of ' + stats.pieces)] : row('Source', 'Direct link'),
      row('File', [fileSize ? bytes(fileSize) : null, src && src.file ? String(src.file.name).split(/[\/]/).pop() : null].filter(Boolean).join('  ·  '))]);
  }
}
