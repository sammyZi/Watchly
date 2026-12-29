// A film whose sound this TV can't play (DTS, TrueHD; on some, FLAC): another of its tracks instead, else the track
// converted to Dolby Digital as it plays (service/audio/), else a word that there will be none. Of an .mkv the tracks
// are read before it opens; anything else, and a film whose tracks can't be read, plays as it is.
'use strict';

/* ---------- Which track, and how ---------- */
const SOUNDS = [[/^A_DTS/, 'DTS'], [/^A_(TRUEHD|MLP)/, 'Dolby TrueHD'], [/^A_FLAC/, 'FLAC'], [/^A_OPUS/, 'Opus'], [/^A_EAC3/, 'Dolby Digital Plus'],
  [/^A_AC3/, 'Dolby Digital'], [/^A_AAC/, 'AAC'], [/^A_MPEG\/L3/, 'MP3'], [/^A_PCM/, 'PCM'], [/^A_VORBIS/, 'Vorbis']];
const RISKY = ['DTS', 'Dolby TrueHD', 'FLAC', 'Opus']; // what a TV may refuse, for one that refused a film
function soundName(t) { const s = SOUNDS.filter(x => x[0].test(t.codec))[0]; return s ? s[1] : String(t.codec).replace(/^A_/, ''); }
function soundLabel(t) {
  const ch = { 1: 'Mono', 2: 'Stereo', 6: '5.1', 7: '6.1', 8: '7.1' }[t.channels];
  return [langName(t.language), t.name, soundName(t) + (ch ? ' ' + ch : '')].filter(Boolean).join('  ·  ');
}
/** 'play', 'convert', or null: this TV can do nothing with it. tv: { no: [the sounds it can't play], convert }. */
function soundHow(t, tv) {
  if (tv.no.indexOf(soundName(t)) < 0) return 'play';
  return tv.convert && /^A_(DTS|TRUEHD|FLAC)$/.test(t.codec) && t.channels <= (t.codec === 'A_FLAC' ? 6 : 8) ? 'convert' : null;
}
/** The track to hear: the viewer's language if the film has it, else the film's own; in it, one that plays before one
 *  to convert, and either before another language. null: none of them. */
function pickSound(tracks, lang, how) {
  const films = tracks.filter(t => !/comment|descri/i.test(t.name)), all = films.length ? films : tracks;
  const own = all.filter(t => t.def)[0] || all[0];
  const speaks = l => all.filter(t => langCode(t.language) === l).sort((a, b) => (b === own) - (a === own));
  const mine = (lang && speaks(lang).length ? speaks(lang) : own ? speaks(langCode(own.language)) : []);
  const can = (list, w) => list.filter(t => how(t) === w)[0];
  return can(mine, 'play') || can(mine, 'convert') || can(all, 'play') || can(all, 'convert') || null;
}

/* ---------- A TV's player, with that ---------- */
/** [p] (TV.player()) for one film. film: { name, lang, say(text) }. As p, and: event 'opened' once a file is given to the
 *  TV, which forgets its picture's fit and its speed each time; knows() once the film's tracks are known. */
function withSound(p, film) {
  let fn = () => {}, turn = 0, url = '', tracks = null, tv = { no: [], convert: false }, now = null;
  let strict = false, asIs = false; // it refused the film: no risky sound in it now; it refused one with tracks taken out
  const failed = {}; // tracks that wouldn't convert, by number
  let moving = null; // a file being opened: { t, d, paused, again, hold }
  let holding = null; // the caller's hold, while the film waits for enough of it to come in
  let session = null, textOn = null, asked = 0, chapters = [];
  const tizen = TV.platform === 'tizen';
  const how = t => failed[t.number] ? null : soundHow(t, strict ? { no: RISKY, convert: tv.convert } : tv);
  const isNow = t => !!now && t.number === now.number;

  function choose() {
    const own = tracks.filter(t => t.def)[0] || tracks[0], t = pickSound(tracks, film.lang, how);
    if (!own) return null;
    if (!t) film.say('This TV can’t play this film’s sound (' + soundName(own) + '). Another source may have sound.');
    else if (how(t) === 'convert') film.say('This TV can’t play ' + soundName(t) + ' sound: it is converted to Dolby Digital.');
    // Another language picked in Settings is no news.
    else if (how(own) !== 'play' && (!film.lang || langCode(t.language) === langCode(own.language))) film.say('This TV can’t play ' + soundName(own) + ' sound: playing ' + soundName(t) + ' instead.');
    return t;
  }

  /* ---- The converter: the service rewrites the file, a worker here does the sound ---- */
  function endSession() {
    if (!session) return;
    clearInterval(session.poll);
    if (session.worker) session.worker.terminate();
    TV.getJSON(session.base + '/audio/stop?id=' + session.id, 5000).catch(() => {});
    session = null;
  }
  function work(s) {
    let g = 0, busy = false;
    const start = c => {
      // From a blob: a worker may not come straight from another address than the app's.
      const at = URL.createObjectURL(new Blob(['importScripts(' + JSON.stringify(s.base + '/audio-transcode/assets/worker.js') + ');'], { type: 'application/javascript' }));
      s.worker = new Worker(at);
      URL.revokeObjectURL(at);
      g = c.g;
      const broke = why => { if (session === s) { console.warn('sound: ' + why); s.worker.terminate(); s.worker = null; if (!retry()) fn('error', 'Playback failed (sound)'); } };
      s.worker.onerror = e => broke(e.message);
      s.worker.onmessage = e => {
        const m = e.data;
        if (session !== s) return;
        if (m.type === 'generation') g = m.g; // a jump: the same worker goes on from there
        if (m.type) return;
        if (m.error || m.ret !== 0) return broke(m.error || (m.logs || []).join(' ') || 'ffmpeg ' + m.ret);
        s.worker.terminate(); // the end of the film; a jump back asks for another
        s.worker = null;
      };
      s.worker.postMessage({ base: s.base, path: s.path, g: c.g, downmix: !!s.downmix, format: s.format, bitrate: s.bitrate, follow: true, cpuBudget: 0.95 });
    };
    s.poll = setInterval(() => {
      if (busy) return;
      busy = true;
      TV.getJSON(s.base + s.path + '/control?time=' + api.time(), 5000).then(c => {
        busy = false;
        if (session !== s) return;
        if (c.error) { console.warn('sound: ' + c.error); if (!retry()) fn('error', 'Playback failed (sound)'); } else if (c.g > g && !s.worker) start(c);
      }, () => { busy = false; });
    }, 300);
  }
  // Samsung's player holds the whole app still while it jumps: the sound there is made ready first, and kept until it lands.
  function beforeSeek(t, go) {
    const s = session, n = ++asked;
    let tries = 0;
    if (!s) return go();
    const ready = () => TV.getJSON(s.base + s.path + '/prepare?time=' + t, 180000).then(r => {
      if (session === s && n === asked) go(() => TV.getJSON(s.base + s.path + '/release?g=' + r.g, 5000).catch(() => {}));
    }, e => {
      if (session !== s || n !== asked) return;
      if (/409/.test(e.message) && ++tries < 4) return ready(); // a read of the player's came between: no fault of the sound's
      console.warn('sound: ' + e.message);
      if (!retry()) fn('error', 'Playback failed (' + e.message + ')');
    });
    ready();
  }

  /* ---- Opening ---- */
  // LG's player lists no tracks, or won't change them: it gets the film with only the one in it. Samsung's does.
  function plain(t) { return tizen || asIs || (tracks[0] === t && (t.def || !tracks.some(x => x.def)) && tracks.every(x => how(x) === 'play')); }
  function source(my) {
    const t = now, convert = !!t && how(t) === 'convert';
    if (!t || (!convert && plain(t))) return Promise.resolve(url);
    return TV.service().then(base => TV.getJSON(base + '/audio/open?track=' + t.number + (convert ? '&convert=1' + (tizen ? '&ahead=60' : '') : '') + '&url=' + enc(url), 185000).then(s => {
      if (my !== turn) return url;
      session = Object.assign(s, { base, convert });
      if (convert) work(session);
      return base + s.path + '/media.mkv';
    })).catch(e => {
      if (my !== turn) return url;
      console.warn('sound: ' + e.message);
      if (!convert) { asIs = true; return url; }
      failed[t.number] = true;
      now = choose();
      return source(my);
    });
  }
  function open() {
    const my = ++turn, m = moving;
    asked++;
    endSession();
    source(my).then(u => {
      if (my !== turn) return;
      if (p.beforeSeek) p.beforeSeek(session && session.convert ? beforeSeek : null);
      const at = m.t;
      p.load(u, at, m.hold || m.again ? go => {
        if (my !== turn) return;
        moving = null;
        if (m.t !== at) p.seek(m.t);
        if (m.hold) { holding = m.hold; return m.hold(go); }
        if (m.paused) fn('buffering', false); else go();
      } : null);
      fn('opened');
    });
  }
  function again(t) {
    if (!moving) moving = holding ? { t: api.time(), d: 0, hold: holding } : { t: api.time(), d: api.duration(), paused: api.paused(), again: true };
    now = t;
    fn('buffering', true);
    open();
  }
  // The TV refused the file, or the converter gave up: the next best way to play it. false: there is none.
  function retry() {
    if (!tracks || !tracks.length) return false;
    if (session && session.convert) failed[now.number] = true;
    else if (session) asIs = true;
    else if (!strict && tracks.some(t => RISKY.indexOf(soundName(t)) >= 0)) strict = true;
    else return false;
    again(choose());
    return true;
  }
  // A TV says "format" of a link that is gone too: the service is asked whether there is a file at all.
  function failed4good(detail) {
    const my = turn;
    if (/\/[0-9a-f]{40}\/\d+/i.test(url)) return fn('error', detail); // a torrent's
    TV.service().then(base => TV.getJSON(base + '/audio/tracks?url=' + enc(url), 6000)).then(() => detail,
      e => /range-http-[45]|ECONN|ENOTFOUND|EHOST|EAI_AGAIN|range-timeout/.test(e.message) ? 'This link no longer works. Try another source.' : detail)
      .then(d => { if (my === turn) fn('error', d); });
  }
  p.on((kind, detail) => {
    if (kind === 'error') return void (retry() || failed4good(detail));
    if (kind === 'ready' && moving && !moving.hold && !moving.again) moving = null;
    fn(kind, detail);
    // Samsung's own list, once it plays: what it can't play it leaves out.
    if (kind !== 'playing' || moving) return;
    holding = null;
    if (!tizen) return;
    if (textOn != null) p.setText(textOn);
    if (!tracks || !now || session) return;
    const list = p.audioTracks(), from = list.length === tracks.length ? tracks : tracks.filter(t => how(t) === 'play');
    if (!list.length) return void retry();
    const x = list.length === from.length && list[from.indexOf(now)];
    if (x && !x.on) p.setAudio(x.id);
  });

  const api = {
    on: f => { fn = f; },
    load: (u, start, hold) => {
      const my = ++turn, own = /^http:\/\/127\.0\.0\.1/.test(u);
      url = u;
      moving = { t: start, d: 0, paused: false, hold };
      if (/\.(mp4|m4v|mov|avi|webm|ts|m2ts|m3u8|mpd|wmv)$/i.test(film.name || u.split(/[?#]/)[0])) return open();
      // A torrent's first bytes come when they come, and the player waits for the same ones; a link's come at once or it isn't asked.
      const late = new Promise((_, no) => setTimeout(() => no(new Error('the tracks took too long')), own ? 180000 : 10000));
      Promise.race([late, Promise.all([TV.service().then(base => TV.getJSON(base + '/audio/tracks?url=' + enc(u), 180000)), TV.sound()])]).then(r => {
        if (my !== turn) return;
        tv = r[1];
        chapters = r[0].chapters || [];
        if (!r[0].tracks.length) return;
        tracks = r[0].tracks;
        now = choose();
      }).catch(e => console.warn('sound: ' + e.message)).then(() => { if (my === turn) open(); });
    },
    play: () => { if (moving && moving.again) moving.paused = false; else p.play(); },
    pause: () => { if (moving && moving.again) moving.paused = true; else p.pause(); },
    paused: () => moving && moving.again ? moving.paused : p.paused(),
    time: () => moving ? moving.t : p.time(),
    duration: () => moving ? moving.d : p.duration(),
    // The same film given to the TV once more, from t: a stream that broke off.
    reload: t => { moving = { t, d: api.duration(), paused: false, again: true }; again(now); },
    seek: t => { if (moving) moving.t = Math.max(0, t); else p.seek(t); },
    stop: () => { turn++; asked++; endSession(); if (p.beforeSeek) p.beforeSeek(null); p.on(() => {}); p.stop(); },
    knows: () => !!tracks,
    chapters: () => chapters, // where they came with the tracks
    audioTracks: () => tracks ? tracks.map(t => ({ id: t.number, label: soundLabel(t) + (how(t) === 'convert' ? ' → Dolby Digital' : ''), rate: t.rate, on: isNow(t) })) : p.audioTracks(),
    setAudio: id => {
      if (!tracks) return p.setAudio(id);
      const t = tracks.filter(x => x.number === id)[0];
      if (isNow(t)) return;
      if (!how(t)) return film.say('This TV can’t play ' + soundName(t) + ' sound.');
      again(t);
    }
  };
  if (p.textTracks) { api.textTracks = () => p.textTracks(); api.setText = id => { textOn = id; p.setText(id); }; }
  return api;
}
