// The watch party, as Party.kt and PartyDriver.kt have it — the same rooms as the phone, TV and Windows apps, so
// they all share one party. Everyone streams the torrent themselves; the leader's play, pause and spot go round
// through the relay in party/ (a Cloudflare Worker), sealed with AES-GCM under a key made from the party code alone,
// so the relay sees noise. A guest follows: the same play and pause, a small gap closed by speed, a big one by a jump.
'use strict';
const PARTY = { BEAT_MS: 10000, SKIP: 2, SETTLE_MS: 10000, DEAD: 0.15, NUDGE: 0.08, STUCK_MS: 2000, EMPTY_MS: 6000, GONE_MS: 75000, CHAT_MAX: 300, MAGNET_MAX: 4000, STRETCH: 100000 };
const PARTY_REACTIONS = ['😂', '😮', '😱', '❤️', '👏', '🔥'];
const CODE_ALPHABET = '0123456789ABCDEFGHJKMNPQRSTVWXYZ'; // Crockford's: no I, L, O or U

/* ---------- Bytes ---------- */
// SHA-256, synchronous: a code is stretched by 100,000 rounds, too many round trips through crypto.subtle.
const sha256 = (function () {
  const K = [], H = [];
  const frac = x => ((x - Math.floor(x)) * 4294967296) | 0;
  for (let n = 2, found = 0; found < 64; n++) {
    let prime = true;
    for (let d = 2; d * d <= n; d++) if (n % d === 0) { prime = false; break; }
    if (!prime) continue;
    if (found < 8) H[found] = frac(Math.sqrt(n));
    K[found++] = frac(Math.cbrt ? Math.cbrt(n) : Math.pow(n, 1 / 3));
  }
  const W = new Int32Array(64);
  return function (bytes) {
    const len = bytes.length, words = ((len + 8) >> 6 << 4) + 16;
    const m = new Int32Array(words);
    for (let i = 0; i < len; i++) m[i >> 2] |= bytes[i] << (24 - (i & 3) * 8);
    m[len >> 2] |= 0x80 << (24 - (len & 3) * 8);
    m[words - 1] = len * 8;
    let h0 = H[0], h1 = H[1], h2 = H[2], h3 = H[3], h4 = H[4], h5 = H[5], h6 = H[6], h7 = H[7];
    for (let j = 0; j < words; j += 16) {
      let a = h0, b = h1, c = h2, d = h3, e = h4, f = h5, g = h6, hh = h7;
      for (let i = 0; i < 64; i++) {
        if (i < 16) W[i] = m[j + i];
        else {
          const x = W[i - 15], y = W[i - 2];
          W[i] = ((((x >>> 7) | (x << 25)) ^ ((x >>> 18) | (x << 14)) ^ (x >>> 3)) + W[i - 7] + (((y >>> 17) | (y << 15)) ^ ((y >>> 19) | (y << 13)) ^ (y >>> 10)) + W[i - 16]) | 0;
        }
        const t1 = (hh + (((e >>> 6) | (e << 26)) ^ ((e >>> 11) | (e << 21)) ^ ((e >>> 25) | (e << 7))) + ((e & f) ^ (~e & g)) + K[i] + W[i]) | 0;
        const t2 = ((((a >>> 2) | (a << 30)) ^ ((a >>> 13) | (a << 19)) ^ ((a >>> 22) | (a << 10))) + ((a & b) ^ (a & c) ^ (b & c))) | 0;
        hh = g; g = f; f = e; e = (d + t1) | 0; d = c; c = b; b = a; a = (t1 + t2) | 0;
      }
      h0 = (h0 + a) | 0; h1 = (h1 + b) | 0; h2 = (h2 + c) | 0; h3 = (h3 + d) | 0; h4 = (h4 + e) | 0; h5 = (h5 + f) | 0; h6 = (h6 + g) | 0; h7 = (h7 + hh) | 0;
    }
    const out = new Uint8Array(32);
    [h0, h1, h2, h3, h4, h5, h6, h7].forEach((v, i) => { out[i * 4] = v >>> 24; out[i * 4 + 1] = v >>> 16; out[i * 4 + 2] = v >>> 8; out[i * 4 + 3] = v; });
    return out;
  };
})();
function utf8(s) { return new TextEncoder().encode(s); }
function joinBytes(a, b) { const o = new Uint8Array(a.length + b.length); o.set(a); o.set(b, a.length); return o; }
function toHex(b) { let s = ''; for (let i = 0; i < b.length; i++) s += (b[i] < 16 ? '0' : '') + b[i].toString(16); return s; }
function fromHex(s) { const o = new Uint8Array(s.length >> 1); for (let i = 0; i < o.length; i++) o[i] = parseInt(s.substr(i * 2, 2), 16); return o; }
function randomBytes(n) { return crypto.getRandomValues(new Uint8Array(n)); }

/* ---------- Codes: "K7Q2-M9XD" is the room and its key ---------- */
function newPartyCode() { return Array.prototype.map.call(randomBytes(8), b => CODE_ALPHABET[b & 31]).join(''); }
function showPartyCode(c) { return c.slice(0, 4) + '-' + c.slice(4); }
// As typed: any case, spaces or dashes, I/L for 1 and O for 0. Null if it isn't one.
function partyCodeOf(typed) {
  const s = String(typed || '').trim().toUpperCase().replace(/[\s-]/g, '').replace(/[IL]/g, '1').replace(/O/g, '0');
  return s.length === 8 && s.split('').every(c => CODE_ALPHABET.indexOf(c) >= 0) ? s : null;
}
// Every app makes the same id and key from a code; the relay sees the id only.
function codeRoom(code) {
  let h = sha256(utf8('watchly-party:' + code));
  for (let i = 0; i < PARTY.STRETCH; i++) h = sha256(h);
  return { id: toHex(sha256(joinBytes(utf8('room'), h)).subarray(0, 16)), key: sha256(joinBytes(utf8('key'), h)).subarray(0, 16) };
}
// An older invite link (https://…/j/<id>#<key> or watchly://party/<id>?k=<key>): its two 32-hex runs.
function parseInvite(link) { const r = String(link || '').toLowerCase().match(/[0-9a-f]{32}/g); return r && r.length >= 2 ? [r[0], r[1]] : null; }
// Room.link on Android: the film's id and name after the ?, for a chat app's preview; the key after the #, which no server sees.
function partyLink(r) {
  const m = r.film || (r.lastTold && r.lastTold.media);
  const q = m && /^tt\d{1,10}$/.test(m.imdb || '') ? '?i=' + m.imdb + '&t=' + enc(String(m.title || '').slice(0, 80)) : '';
  return KEY.PARTY_URL.replace(/\/+$/, '') + '/j/' + r.id + q + '#' + r.keyHex;
}
// Hex of iv (12) + ciphertext + tag (16), as Kotlin and .NET write it.
function seal(key, text) {
  const iv = randomBytes(12);
  return crypto.subtle.encrypt({ name: 'AES-GCM', iv }, key, utf8(text)).then(ct => toHex(joinBytes(iv, new Uint8Array(ct))));
}
function unseal(key, hex) {
  if (!/^[0-9a-f]+$/i.test(hex) || hex.length < 58) return Promise.resolve(null);
  const b = fromHex(hex);
  return crypto.subtle.decrypt({ name: 'AES-GCM', iv: b.subarray(0, 12) }, key, b.subarray(12)).then(p => new TextDecoder().decode(p), () => null);
}
function catchUpRate(drift, rate) { return Math.abs(drift) < PARTY.DEAD ? rate : rate * (1 + Math.max(-PARTY.NUDGE, Math.min(PARTY.NUDGE, drift / 4))); }
function posAt(s, now) { return s.playing && s.stamp > 0 ? s.pos + Math.max(0, now - s.stamp) / 1000 * s.rate : s.pos; }
function fileBase(n) { return String(n || '').split(/[\\/]/).pop().toLowerCase(); }

/* ---------- A room ---------- */
class Room {
  constructor(id, key, leader, code) {
    Object.assign(this, { id, keyHex: toHex(key), leader, code: code || null, people: 1, connected: false, accepted: leader, ownSource: false, over: false,
      members: {}, bases: {}, chat: [], unread: 0, lastState: null, lastTold: null, film: null, self: toHex(randomBytes(6)), status: 'opening',
      closed: false, since: Date.now(), ahead: Date.now() - performance.now(), fresh: 0, samples: [], ws: null, pingT: 0 });
    this.offset = this.ahead;
    this.key = crypto.subtle.importKey('raw', key, { name: 'AES-GCM' }, false, ['encrypt', 'decrypt']);
  }
  now() { return this.mono() + this.offset; }
  // This device's own clock, which may stand still in standby where Android's goes on. The TV's time of day running away
  // from it shows that: the time slept is added, and what was measured before is dropped, as it would outvote what comes.
  // Or somebody set the TV's clock: asked anew at once, the answer puts that right as well.
  mono() {
    const t = performance.now(), ahead = Date.now() - t, jump = ahead - this.ahead;
    this.ahead = ahead;
    if (Math.abs(jump) > 1000) {
      if (jump > 0) this.offset += jump;
      this.samples = [];
      this.fresh = Math.floor(t);
      this.askTime();
    }
    return t;
  }
  askTime() { try { this.ws.send(JSON.stringify({ t: 'time', c: Math.round(performance.now()) })); } catch (e) { /* closing, or not in yet */ } }
  connect() {
    if (this.closed) return;
    let ws;
    try { ws = new WebSocket(KEY.PARTY_URL.replace(/\/+$/, '').replace(/^http/, 'ws') + '/room/' + this.id); } catch (e) { return this.lost(null); }
    this.ws = ws;
    ws.onopen = () => {
      if (ws !== this.ws) return;
      this.connected = true;
      Party.emit('room');
      // Quick pings until the clock settles, then one every half minute — with the heartbeat that keeps this one listed.
      let n = 0;
      const ping = () => {
        if (ws !== this.ws || this.closed) return;
        this.askTime();
        if (n === 0 || n >= 5) this.here();
        const cutoff = Date.now() - PARTY.GONE_MS;
        Object.keys(this.members).forEach(k => { const m = this.members[k]; if (!m.me && m.seen < cutoff) this.gone(k); });
        this.pingT = setTimeout(ping, ++n < 5 ? 1000 : 30000);
      };
      ping();
      if (!this.leader) {
        this.hello();
        // No one else here and no word from a leader: the party is over.
        setTimeout(() => { if (!this.closed && ws === this.ws && this.people <= 1 && !this.lastState) { this.over = true; Party.emit('over'); } }, PARTY.EMPTY_MS);
      }
    };
    ws.onmessage = e => this.receive(String(e.data));
    ws.onclose = ws.onerror = () => this.lost(ws);
  }
  // Dropped (Wi-Fi, a sleep): in again a few seconds on, for as long as the party lasts.
  lost(ws) {
    if (ws !== this.ws) return;
    this.connected = false;
    clearTimeout(this.pingT);
    Party.emit('room');
    setTimeout(() => { if (!this.closed && ws === this.ws) this.connect(); }, 3000);
  }
  close() {
    this.send({ t: 'bye', id: this.self });
    if (this.leader) this.send({ t: 'end' });
    this.closed = true;
    clearTimeout(this.pingT);
    const ws = this.ws;
    this.ws = null;
    setTimeout(() => { try { if (ws) ws.close(1000); } catch (e) { /* gone */ } }, 400); // after the goodbyes are sealed and sent
  }
  send(o) {
    const ws = this.ws;
    if (!ws) return;
    this.key.then(k => seal(k, JSON.stringify(o))).then(s => { if (ws.readyState === 1) ws.send(s); }).catch(() => {});
  }
  tell(s) {
    this.lastTold = s;
    this.send({ t: 'state', pos: s.pos, playing: s.playing, rate: s.rate, stamp: s.stamp, wait: s.wait, asks: s.asks, by: s.by,
      uri: s.media.uri, file: s.media.file, title: s.media.title, imdb: s.media.imdb, kind: s.media.kind, poster: s.media.poster });
  }
  ask(what, pos) { this.send({ t: 'ask', from: this.myName(), what, pos: pos || 0 }); }
  hello() { this.send({ t: 'hello', from: this.myName() }); }
  stuck(on) { this.send({ t: 'stuck', from: this.myName(), on }); }
  myName() { return this.members[this.self] ? this.members[this.self].name : Party.me(); }
  setStatus(now) { if (now !== this.status) { this.status = now; this.here(); } }
  say(text) {
    const t = String(text || '').trim().slice(0, PARTY.CHAT_MAX);
    if (!t) return;
    const me = this.myName();
    this.send({ t: 'chat', from: me, text: t });
    this.line({ from: me, text: t, at: Date.now(), mine: true });
  }
  react(emoji) {
    if (PARTY_REACTIONS.indexOf(emoji) < 0) return;
    const me = this.myName();
    this.send({ t: 'react', from: me, emoji });
    Party.emit('react', { from: me, emoji });
  }
  // The name as given, never the number: each app numbers the room for itself, the same way.
  here() {
    this.send({ t: 'here', id: this.self, from: Party.me(), leader: this.leader, status: this.status });
    this.bases[this.self] = Party.me();
    this.members[this.self] = { id: this.self, name: Party.me(), leader: this.leader, status: this.status, seen: Date.now(), me: true };
    this.renumber();
    Party.emit('room');
  }
  // Two Sams are "Sam 1" and "Sam 2" on every device: the leader first, then by id.
  renumber() {
    const groups = {};
    Object.keys(this.members).forEach(k => { const m = this.members[k]; const b = (this.bases[k] || m.name).trim().toLowerCase(); (groups[b] = groups[b] || []).push(m); });
    Object.keys(groups).forEach(g => {
      const list = groups[g].sort((x, y) => (y.leader ? 1 : 0) - (x.leader ? 1 : 0) || (x.id < y.id ? -1 : x.id > y.id ? 1 : 0));
      list.forEach((m, i) => { const base = this.bases[m.id] || m.name; m.name = list.length === 1 ? base : base + ' ' + (i + 1); });
    });
  }
  line(l) {
    this.chat.push(l);
    if (this.chat.length > 200) this.chat.shift();
    if (!l.mine && l.from) this.unread++;
    Party.emit('chat', l);
  }
  gone(id) {
    const m = this.members[id];
    if (!m) return;
    delete this.members[id];
    delete this.bases[id];
    this.line({ from: null, text: m.name + ' left', at: Date.now() });
    this.renumber();
    Party.emit('room');
  }
  receive(text) {
    // The relay's own messages, the count and the clock, are the plain ones.
    if (text.charAt(0) === '{') {
      let j = null;
      try { j = JSON.parse(text); } catch (e) { return; }
      if (j.t === 'count' && j.n > 0) { this.people = j.n; Party.emit('room'); }
      if (j.t === 'time') this.clock(Number(j.c), Number(j.s), this.mono());
      return;
    }
    this.key.then(k => unseal(k, text)).then(plain => {
      if (!plain || this.closed) return;
      let j = null;
      try { j = JSON.parse(plain); } catch (e) { return; }
      const from = j.from || 'Someone';
      if (j.t === 'state' && !this.leader && j.uri && j.file) {
        const s = { pos: Number(j.pos) || 0, playing: !!j.playing, rate: Number(j.rate) > 0 ? Number(j.rate) : 1, stamp: Number(j.stamp) || 0, wait: j.wait || [], asks: j.asks !== false, by: j.by || '',
          media: { uri: j.uri, file: j.file, title: j.title || j.file, imdb: j.imdb || null, kind: j.kind || null, poster: j.poster || null } };
        this.lastState = s;
        this.over = false;
        Party.emit('state', s);
      }
      if (j.t === 'ask' && this.leader) Party.emit('ask', { from, what: j.what, pos: Number(j.pos) || 0 });
      if (j.t === 'hello' && this.leader) Party.emit('hello', from);
      if (j.t === 'stuck' && this.leader) Party.emit('stuck', { from, on: !!j.on });
      if (j.t === 'end' && !this.leader) { this.over = true; Party.emit('ended'); }
      if (j.t === 'here' && j.id && j.id !== this.self) {
        const fresh = !this.members[j.id];
        this.bases[j.id] = from;
        this.members[j.id] = { id: j.id, name: from, leader: !!j.leader, status: j.status || 'watching', seen: Date.now() };
        this.renumber();
        if (fresh) {
          // Not for those already here when this one came in: they didn't just join.
          if (Date.now() - this.since > 5000) this.line({ from: null, text: this.members[j.id].name + ' joined', at: Date.now() });
          this.here(); // so the newcomer has everyone without waiting for the next heartbeat
        }
        Party.emit('room');
      }
      if (j.t === 'bye') this.gone(j.id);
      if (j.t === 'chat') { const t = String(j.text || '').trim().slice(0, PARTY.CHAT_MAX); if (t) this.line({ from, text: t, at: Date.now() }); }
      if (j.t === 'react' && PARTY_REACTIONS.indexOf(j.emoji) >= 0) Party.emit('react', { from, emoji: j.emoji });
    });
  }
  // NTP's sum on one ping; the shortest round trip of the last eight wins.
  clock(sent, server, back) {
    if (!(sent > 0) || !(server > 0) || back < sent || sent < this.fresh) return; // asked before the jump: its way back has the sleep in it
    this.samples.push([back - sent, server - (sent + back) / 2]);
    if (this.samples.length > 8) this.samples.shift();
    this.offset = this.samples.reduce((x, y) => y[0] < x[0] ? y : x)[1];
  }
}

/* ---------- The party this TV is in ---------- */
const Party = {
  room: null, last: null, subs: [],
  available() { return !!(KEY.PARTY_URL && window.crypto && crypto.subtle && window.WebSocket && window.TextEncoder); },
  enabled() { return this.available() && settings().partyOn && !kidsOn(); },
  me() { return String(settings().partyName || '').trim() || (pstore.who && pstore.who.name) || 'Someone'; },
  on(f) { this.subs.push(f); return () => { this.subs = this.subs.filter(x => x !== f); }; },
  emit(kind, d) { this.subs.slice().forEach(f => { try { f(kind, d); } catch (e) { console.warn('party', e); } }); },
  host(film) { const code = newPartyCode(), r = codeRoom(code); return this.enter(new Room(r.id, r.key, true, code), film); },
  // From a code, or an older invite link; null if it is neither.
  join(typed) {
    const code = partyCodeOf(typed);
    let id, key;
    if (code) { const r = codeRoom(code); id = r.id; key = r.key; } else { const inv = parseInvite(typed); if (!inv) return null; id = inv[0]; key = fromHex(inv[1]); }
    if (this.room && this.room.id === id) return this.room;
    // A leader opening its own party's code is back in it as its leader.
    if (this.last && this.last.id === id && this.last.leader) { this.rejoin(); return this.room; }
    return this.enter(new Room(id, key, false, code));
  },
  enter(r, film) {
    if (this.room) this.room.close();
    this.room = r;
    r.film = film || null;
    this.last = null;
    r.connect();
    this.emit('room');
    return r;
  },
  // Out of it: kept in [last] to rejoin — a leader reopens the same room, so everyone's code still works.
  leave(ended) {
    const r = this.room;
    if (!r) return;
    if (r.accepted) this.last = { id: r.id, keyHex: r.keyHex, leader: r.leader, ended: !!ended, media: (r.lastTold && r.lastTold.media) || r.film, own: r.ownSource, code: r.code };
    r.close();
    this.room = null;
    this.emit('room');
  },
  rejoin() {
    const l = this.last;
    if (!l) return;
    this.last = null;
    const r = new Room(l.id, fromHex(l.keyHex), l.leader, l.code);
    r.accepted = true;
    r.ownSource = l.own;
    this.enter(r, l.media);
    if (l.leader && l.media) openPartyMedia(l.media, 0);
  }
};

/* ---------- The film a party plays ---------- */
function magnetHash(uri) {
  const m = /xt=urn:btih:([0-9a-z]+)/i.exec(uri || '');
  if (!m) return null;
  if (/^[0-9a-f]{40}$/i.test(m[1])) return m[1].toLowerCase();
  if (m[1].length !== 32) return null;
  // Base32, as some magnets carry it.
  let bits = '', out = '';
  m[1].toUpperCase().split('').forEach(c => { const v = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'.indexOf(c); bits += ('0000' + (v < 0 ? 0 : v).toString(2)).slice(-5); });
  for (let i = 0; i + 4 <= bits.length; i += 4) out += parseInt(bits.substr(i, 4), 2).toString(16);
  return out;
}
// The playing torrent as a guest can open it; null for a plain link (it may hold someone's key).
function partyMediaOf(ctx, hit, fileName) {
  if (!hit || hit.direct || !hit.stream || !hit.stream.infoHash || !fileName) return null;
  const m = ctx.meta;
  let uri = 'magnet:?xt=urn:btih:' + hit.stream.infoHash.toLowerCase() + '&dn=' + enc(fileName);
  // The release's own trackers, where most of its peers are — as many as fit the relay's message.
  (hit.stream.sources || []).filter(x => /^tracker:/.test(x)).forEach(x => { const add = '&tr=' + enc(x.slice(8)); if (uri.length + add.length <= PARTY.MAGNET_MAX) uri += add; });
  return { uri, file: fileName, title: m.name, imdb: isImdb(m.id) ? m.id.split(':')[0] : null, kind: m.type, poster: posterOf(m) || null };
}
function openPartyMedia(media, start) {
  const hash = magnetHash(media.uri);
  if (!hash) return toast('The party’s film can’t be opened here.');
  const trs = (media.uri.match(/[?&]tr=[^&]+/g) || []).map(x => 'tracker:' + decodeURIComponent(x.replace(/^[?&]tr=/, '')));
  const meta = { id: media.imdb || 'party:' + hash, type: media.kind === 'series' || media.kind === 'tv' ? 'series' : 'movie', name: media.title, poster: media.poster || '' };
  const hit = { id: 'party', name: media.file, stream: { infoHash: hash, sources: trs }, wantFile: media.file };
  // The leader names the file, not the episode. One whose name doesn't say has no place in the history: unplaced.
  const ep = meta.type === 'series' ? epOfName(media.file) : null;
  playHit(Object.assign({ meta, videoId: meta.id + (ep ? ':' + ep.season + ':' + ep.episode : ''), start: start || 0, unplaced: meta.type === 'series' && !ep }, ep), hit, [hit]);
}

/* ---------- A guest: what the leader plays, once the viewer says yes (App.kt) ---------- */
let partyOpened = null, partyOffer = null;
Party.on((kind, d) => {
  const r = Party.room;
  if (!r || r.leader) { partyOpened = null; if (partyOffer) { closeLayer(partyOffer); partyOffer = null; } return; }
  if (kind === 'state') {
    if (!r.accepted) { if (!partyOffer) joinOffer(r, d); return; }
    if (r.ownSource || (partyOpened && partyOpened.room === r && partyOpened.file === d.media.file)) return;
    partyOpened = { room: r, file: d.media.file };
    openPartyMedia(d.media, posAt(d, r.now()));
  }
  if (kind === 'ended' || kind === 'over') {
    if (partyOffer) { closeLayer(partyOffer); partyOffer = null; }
    if (!r.accepted) { Party.leave(); toast('That watch party has closed.'); return; }
    if (kind === 'ended') { Party.leave(true); toast('The watch party has ended — Rejoin is in Settings → Watch party.'); }
    else if (!partyOpened) { Party.leave(true); Party.last = null; toast('That watch party has closed.'); }
  }
});
function joinOffer(r, s) {
  const people = Math.max(r.people, Object.keys(r.members).length);
  partyOffer = sheet('Join ' + (s.by || 'this') + '’s watch party?', [
    { value: 0, label: 'Join and watch ' + s.media.title, hint: people + ' watching · ' + (s.playing ? 'playing' : 'paused') + ' at ' + clock(s.pos) },
    s.media.imdb ? { value: 1, label: 'Pick my own source', hint: 'Another release of ' + s.media.title + ', kept in step' } : null,
    { value: 2, label: 'Not now' }
  ].filter(Boolean), undefined, v => {
    partyOffer = null;
    if (Party.room !== r) return;
    if (v === 2) return Party.leave();
    r.accepted = true;
    if (v === 1) { r.ownSource = true; openTitle({ id: s.media.imdb, type: s.media.kind === 'series' || s.media.kind === 'tv' ? 'series' : 'movie', name: s.media.title }); return; }
    const now = r.lastState || s;
    partyOpened = { room: r, file: now.media.file };
    openPartyMedia(now.media, posAt(now, r.now()));
  }, { onDismiss: () => { partyOffer = null; if (Party.room === r) Party.leave(); } });
}

/* ---------- The party's side of one player (PartyDriver.kt) ---------- */
// P: the player's hooks. box: where its cards go over the picture; parent: the player's element, for the cards that take the remote.
function partyDriver(P, box, parent) {
  let leaderState = null, leaderPlaying = null, detached = false, stuck = false, starvedAt = 0, held = false, heldT = 0, wasLoaded = false;
  let applied = 0, jumped = 0, lastPaused = null, lastRate = null, lastT = null, choiceL = null, askL = null, peekT = 0, panelOpen = false;
  const waitingFor = [], skipped = {};
  const cards = h('div'), fx = h('div'), peekEl = h('div.ppeek');
  add(box, [cards, fx, peekEl]);
  const room = () => Party.room;
  const isLeader = () => !!room() && room().leader;
  const isGuest = () => !!room() && !room().leader;

  function tell() {
    const r = room();
    const media = r && r.leader ? P.media() : null;
    if (!media) return;
    const wait = waitingFor.concat(stuck ? [r.myName()] : []);
    r.tell({ pos: P.time(), playing: !P.paused() && P.loaded() && !stuck, media, rate: P.rate(), stamp: r.now(), wait, asks: settings().partyAsks !== 'off', by: r.myName() });
  }
  function goOnWithout() {
    waitingFor.forEach(w => { skipped[w] = 1; });
    waitingFor.length = 0;
    held = false;
    clearTimeout(heldT);
    P.setPaused(false);
    paintCards();
  }
  // Leader: anyone loading holds the film, for as long as Settings allow; it plays on when they are through.
  function hold() {
    if (!isLeader() || !P.loaded()) return;
    if (waitingFor.length && !P.paused() && !held) {
      held = true;
      P.setPaused(true);
      clearTimeout(heldT);
      heldT = setTimeout(() => { P.say('Went on without ' + waitingFor.join(', ')); goOnWithout(); }, Math.max(1, settings().partyWaitSec) * 1000);
    } else if (!waitingFor.length && held) { held = false; clearTimeout(heldT); P.setPaused(false); }
    paintCards();
  }
  function allow(a) {
    if (a.what === 'pause') P.setPaused(true);
    else if (a.what === 'play') { if (held) goOnWithout(); else P.setPaused(false); }
    else if (a.what === 'seek') P.jump(a.pos);
  }
  // Guest: the leader's play and pause, followed on each change; who did what said.
  function follow(s) {
    const r = room();
    const same = fileBase(s.media.file) === fileBase(P.fileName()) || (r.ownSource && s.media.imdb && s.media.imdb === P.imdb());
    if (!same) return;
    const before = leaderState;
    leaderState = s;
    const who = s.by || 'The leader';
    const sped = s.rate !== P.rate();
    if (sped) P.showRate(s.rate);
    if (before && !s.wait.length && !before.wait.length) {
      if (sped) P.say(who + ' set the speed to ' + s.rate + '×');
      else if (s.playing !== before.playing) P.say(s.playing ? who + ' pressed play' : who + ' paused');
      else if (Math.abs(s.pos - posAt(before, s.stamp)) > 3) P.say(who + ' jumped to ' + clock(s.pos));
    }
    // Not on a film still loading, which starts by itself as it is ready: watch() says it again then.
    if (s.playing !== leaderPlaying && P.loaded()) { leaderPlaying = s.playing; if (!detached) P.setPaused(!s.playing); }
    paintCards();
  }
  // Guest, once a second: a small gap closed by speed, a big one by a jump — never mid-load, never twice in ten seconds.
  function steer() {
    const r = room(), s = leaderState;
    if (!r || r.leader || !P.loaded() || !s) return;
    const settled = Date.now() - jumped > PARTY.SETTLE_MS;
    const set = x => { if (x !== applied) P.steerRate(x); applied = x; };
    const jump = to => { jumped = Date.now(); set(s.rate); P.jump(to); };
    const here = P.time();
    if (detached) set(s.rate);
    else if (!s.playing && P.paused()) { set(s.rate); if (Math.abs(s.pos - here) > 0.5 && settled) jump(s.pos); }
    else if (P.paused() || stuck || P.starved() || !s.playing) set(s.rate);
    else {
      const at = posAt(s, r.now()), drift = at - here;
      if (Math.abs(drift) > PARTY.SKIP) { if (settled) jump(at); else set(catchUpRate(drift, s.rate)); }
      else set(settings().partySmooth ? catchUpRate(drift, s.rate) : s.rate);
    }
  }
  // Twice a second: loading long enough to hold the party, what this player is doing, and a leader's changes told at once.
  function watch() {
    const r = room();
    if (!r || !P.loaded()) return;
    if (!wasLoaded) { wasLoaded = true; if (!r.leader) { if (r.lastState) follow(r.lastState); r.hello(); } }
    if (P.starved()) { if (!starvedAt) starvedAt = Date.now(); } else starvedAt = 0;
    const nowStuck = !!starvedAt && Date.now() - starvedAt > PARTY.STUCK_MS;
    if (nowStuck !== stuck) { stuck = nowStuck; if (!r.leader) r.stuck(stuck && !detached); else tell(); }
    r.setStatus(detached ? 'behind' : stuck ? 'loading' : P.paused() ? 'paused' : 'watching');
    if (r.leader) {
      const t = P.time(), paused = P.paused(), rt = P.rate();
      const expected = lastT == null ? t : lastT + (paused ? 0 : 0.5 * rt);
      if (paused !== lastPaused || rt !== lastRate || Math.abs(t - expected) > 1.5) tell();
      lastPaused = paused; lastRate = rt; lastT = t;
    }
  }
  const watchT = setInterval(watch, 500), steerT = setInterval(steer, 1000), beatT = setInterval(() => { if (isLeader()) tell(); }, PARTY.BEAT_MS);

  const off = Party.on((kind, d) => {
    const r = room();
    if (!r) {
      // Out of the party: the viewer's own speed again.
      if (leaderState) { leaderState = null; detached = false; P.showRate(1); P.steerRate(1); P.repaint(); }
      closeCards();
      paintCards();
      return;
    }
    if (r.leader) {
      if (kind === 'hello') tell();
      if (kind === 'stuck') {
        if (!d.on) { const i = waitingFor.indexOf(d.from); if (i >= 0) waitingFor.splice(i, 1); delete skipped[d.from]; }
        else if (settings().partyWaitSec > 0 && !skipped[d.from] && waitingFor.indexOf(d.from) < 0) waitingFor.push(d.from);
        hold();
        tell();
      }
      if (kind === 'ask') {
        const mode = settings().partyAsks;
        if (mode === 'allow') { allow(d); P.say(d.from + ': ' + (d.what === 'seek' ? 'jumped to ' + clock(d.pos) : d.what)); }
        else if (mode !== 'off') askCard(d);
      }
    } else if (kind === 'state') follow(d);
    if (kind === 'react' && settings().partyShowReactions) floatUp(d);
    if (kind === 'chat' && !d.mine && d.from && settings().partyShowChat && !panelOpen) peek(d);
    if (kind === 'room') paintCards();
  });

  /* ---- Over the picture ---- */
  function paintCards() {
    const r = room(), me = r ? r.myName() : '';
    const heldFor = isLeader() ? (held ? waitingFor.slice() : []) : isGuest() && leaderState && !leaderState.playing ? leaderState.wait : [];
    const others = heldFor.filter(x => x !== me);
    swap(cards, [
      heldFor.length ? h('div.pbanner', null, [spinner(20), h('span', { text: others.length === 0 ? 'Everyone is waiting while yours loads'
        : heldFor.indexOf(me) >= 0 ? 'Waiting for you and ' + others.join(', ') : 'Waiting for ' + others.join(', ') + ' to load' + (isLeader() ? ' — press Play to go on' : '') })]) : null,
      isGuest() && detached ? h('div.ppill', null, [icon('user', 18), h('span', { text: 'On your own — Catch up is on the bar' })]) : null
    ].filter(Boolean));
  }
  function floatUp(d) {
    const f = h('div.pfloat', { style: 'left:' + (55 + Math.random() * 35) + '%' }, [h('div', { text: d.emoji }), h('div.t-meta.white', { text: d.from })]);
    fx.appendChild(f);
    setTimeout(() => { if (f.parentNode) f.parentNode.removeChild(f); }, 3200);
  }
  function peek(l) {
    swap(peekEl, [nameDot(l.from, 30), h('div.bd', null, [h('div.t-meta.bold', { text: l.from }), h('div.t-label.clamp2', { text: l.text })])]);
    peekEl.classList.add('on');
    clearTimeout(peekT);
    peekT = setTimeout(() => peekEl.classList.remove('on'), 5000);
  }
  function closeCards() { [choiceL, askL].forEach(l => { if (l) closeLayer(l); }); choiceL = askL = null; }
  // A guest's pause or jump: for this one alone, or asked of the leader.
  function choiceCard(to) {
    if (choiceL) closeLayer(choiceL);
    const asks = !leaderState || leaderState.asks !== false;
    const verb = to != null ? 'jump' : 'pause';
    const card = h('div.pcard', null, [
      h('div.t-title.bold', { text: to != null ? 'Jump to ' + clock(to) : 'Pause' }),
      h('div.t-meta.faint', { text: asks ? 'Just for you, or ask the leader to ' + verb + ' for everyone?' : 'Only the leader can ' + verb + ' the party — or ' + verb + ' just for you, and catch up after.', style: 'margin:6rem 0 18rem' }),
      h('div.row', { 'data-row': '1', style: 'gap:14rem;justify-content:center' }, [
        tvButton('Just me', () => { done(); justMe(to); }, { icon: 'user', first: true }),
        asks ? tvButton('Everyone', () => { done(); everyone(to); }, { icon: 'users', primary: true }) : null])]);
    const l = choiceL = { el: h('div.pcardwrap', null, card), root: card, onBack: () => done() };
    function done() { if (choiceL === l) choiceL = null; closeLayer(l); }
    openLayer(l, parent);
    setTimeout(() => { if (choiceL === l) done(); }, 8000);
  }
  function justMe(to) {
    detached = true;
    if (to != null) P.jump(to); else P.setPaused(true);
    P.say('Watching on your own — Catch up any time');
    P.repaint();
    paintCards();
  }
  function everyone(to) {
    const r = room();
    if (!r) return;
    if (to != null) r.ask('seek', to); else r.ask('pause');
    P.say(to != null ? 'Asked to jump to ' + clock(to) + ' for everyone' : 'Asked to pause for everyone');
  }
  function askCard(a) {
    if (askL) closeLayer(askL);
    const what = a.what === 'pause' ? 'pause' : a.what === 'play' ? 'play' : 'jump to ' + clock(a.pos);
    const card = h('div.pask', null, [icon('users', 22), h('div.t-label.semi', { text: a.from + ' asks to ' + what, style: 'margin:0 18rem 0 10rem' }),
      h('div.row', { 'data-row': '1', style: 'gap:10rem' }, [tvButton('No', () => done()), tvButton('Allow', () => { done(); allow(a); }, { primary: true, first: true })])]);
    const l = askL = { el: h('div.paskwrap', null, card), root: card, onBack: () => done() };
    function done() { if (askL === l) askL = null; closeLayer(l); }
    openLayer(l, parent);
    setTimeout(() => { if (askL === l) done(); }, 10000);
  }
  paintCards();

  return {
    tell, goOnWithout,
    guest: isGuest,
    detached: () => detached,
    held: () => held,
    canPickSpeed: () => !isGuest(),
    setPanel(on) { panelOpen = on; if (on && room()) room().unread = 0; },
    heldFor: () => isLeader() ? (held ? waitingFor.slice() : []) : isGuest() && leaderState && !leaderState.playing ? leaderState.wait : [],
    // Play/pause pressed: true if the party took it.
    onToggle() {
      const r = room();
      if (!r || !P.loaded()) return false;
      if (r.leader) { if (!held) return false; goOnWithout(); return true; }
      if (detached) return false;
      if (P.paused() && leaderPlaying === true) { P.setPaused(false); r.hello(); }
      else if (!P.paused()) choiceCard(null);
      else if (leaderState && leaderState.asks === false) P.say('Only the leader controls this party');
      else { r.ask('play'); P.say('Asked to play'); }
      return true;
    },
    // A jump asked for: a guest is asked whose jump it is.
    onSeek(to) { if (!isGuest() || detached) return false; choiceCard(Math.max(0, to)); return true; },
    catchUp() {
      detached = false;
      const playing = leaderState ? leaderState.playing : true;
      leaderPlaying = playing;
      P.setPaused(!playing);
      if (room()) room().hello();
      P.say('Catching up with the party');
      P.repaint();
      paintCards();
    },
    stop() {
      off();
      [watchT, steerT, beatT].forEach(clearInterval);
      clearTimeout(heldT); clearTimeout(peekT);
      closeCards();
      if (stuck && isGuest()) room().stuck(false);
    }
  };
}
// A round dot with a name's first letter, in a colour of its own.
function nameDot(name, size) {
  let n = 0;
  String(name).split('').forEach(c => { n = (n * 31 + c.charCodeAt(0)) | 0; });
  return h('div.namedot', { text: String(name || '?').charAt(0).toUpperCase(), style: 'width:' + size + 'rem;height:' + size + 'rem;line-height:' + size + 'rem;font-size:' + Math.round(size * 0.45) + 'rem;background:hsl(' + (Math.abs(n) % 360) + ',55%,42%)' });
}

/* ---------- The party panel, down the right of the picture (Player.kt) ---------- */
function partyPanel(drv, parent, film, media) {
  const panel = h('div.ppanel');
  const l = { el: h('div.ppanelwrap', null, panel), root: panel, onBack: () => closeLayer(l), onClose: () => { off(); drv.setPanel(false); } };
  const draft = field('Message', { onSubmit: send });
  function send() { const r = Party.room; if (r) r.say(draft.input.value); draft.input.value = ''; }
  function paint() {
    const r = Party.room;
    const at = panel.contains(document.activeElement) ? Array.prototype.indexOf.call(panel.querySelectorAll('.f'), document.activeElement) : -1;
    if (!r) {
      swap(panel, h('div.pstart', null, [
        h('div.t-title.bold', { text: 'Watch ' + film + ' together' }),
        h('div.t-meta.faint', { text: 'Start a party and share its code. Everyone who types it into Watchly plays the film in step with you, with chat and reactions. No account, and only play, pause and the spot are shared — encrypted.', style: 'margin:10rem 0 24rem' }),
        tvButton('Start a watch party', () => {
          const m = media();
          if (!m) return toast('Only a torrent can be watched together — this one is a plain link.');
          Party.host(m);
          drv.tell();
        }, { icon: 'users', primary: true, first: true })]));
    } else {
      const s = settings();
      const people = Object.keys(r.members).map(k => r.members[k]).sort((a, b) => (b.leader - a.leader) || (b.me ? 1 : 0) - (a.me ? 1 : 0) || a.name.toLowerCase().localeCompare(b.name.toLowerCase()));
      const heldFor = drv.heldFor();
      const status = m => ({ watching: ['Watching', 'good'], paused: ['Paused', 'faint'], loading: ['Loading…', 'warn'], behind: ['On their own', 'blue'] })[m.status] || ['Opening…', 'faint'];
      const chat = h('div.pchat', null, r.chat.length ? r.chat.slice(-40).map(c => c.from ? h('div.pline', null, [nameDot(c.from, 26), h('div', null, [h('div.t-meta.bold', { text: c.from + (c.mine ? ' (you)' : '') }), h('div.t-label', { text: c.text })])])
        : h('div.t-meta.faint.psys', { text: c.text })) : [h('div.t-meta.faint', { text: 'Say hello. Only the people in this party see it.' })]);
      swap(panel, [
        h('div.pleft', null, [
          h('div.t-title.bold', { text: r.leader ? 'Your watch party' : 'Watch party' }),
          h('div.t-meta' + (r.connected ? '.faint' : '.warnc'), { text: r.connected ? Math.max(people.length, r.people) + ' watching · encrypted' : 'Reconnecting…', style: 'margin-bottom:14rem' }),
          r.code ? h('div', null, [h('div.t-over', { text: 'Party code' }), h('div.t-display.pcode', { text: showPartyCode(r.code) }),
            h('div.t-meta.faint', { text: 'Join with it in Watchly: Settings → Watch party.', style: 'margin:4rem 0 14rem' })]) : null,
          r.keyHex ? QR.canvas(partyLink(r), r.code ? 140 : 200) : null,
          r.keyHex ? h('div.t-meta.faint', { text: r.code ? 'Or scan with a phone.' : 'Scan with a phone to join — it opens Watchly.', style: 'margin:8rem 0 16rem' }) : null,
          heldFor.length ? h('div.t-meta.warnc', { text: 'Waiting for ' + heldFor.join(', '), style: 'margin-bottom:8rem' }) : null,
          heldFor.length && r.leader ? h('div', { style: 'margin-bottom:10rem' }, tvButton('Go on without them', () => { drv.goOnWithout(); paint(); })) : null,
          tvButton(r.leader ? 'End party' : 'Leave', () => { Party.leave(); closeLayer(l); }, { icon: 'log-out' })
        ]),
        h('div.pright', null, [
          h('div.t-over', { text: 'People', style: 'margin-bottom:8rem' }),
          h('div.ppeople', null, people.slice(0, 6).map(m => h('div.pperson', null, [nameDot(m.name, 30), h('div.t-label.semi', { text: m.name + (m.me ? ' (you)' : '') }),
            m.leader ? icon('crown', 15) : null, h('div.t-meta.' + status(m)[1] + 'c', { text: '  ·  ' + status(m)[0] })]))
            .concat(people.length > 6 ? [h('div.t-meta.faint', { text: 'and ' + (people.length - 6) + ' more' })] : [])
            .concat(people.length <= 1 ? [h('div.t-meta.faint', { text: 'No one else yet — share the code to invite.' })] : [])),
          h('div.row.preacts', { 'data-row': '1' }, PARTY_REACTIONS.map((e, i) => h('button.f.fx.ring.preact', { onclick: () => r.react(e), 'data-first': i === 0 || null, text: e }))),
          h('div.t-over', { text: 'Chat', style: 'margin:14rem 0 8rem' }), chat,
          h('div.row', { 'data-row': '1', style: 'gap:10rem;margin-top:10rem' }, [draft, tvButton('Send', send, { icon: 'send-horizontal' })]),
          h('div.row', { 'data-row': '1', style: 'gap:10rem;margin-top:12rem;align-items:center' }, [h('div.t-meta.faint', { text: 'On the picture' }),
            chip('Chat', s.partyShowChat, () => { setSettings({ partyShowChat: !s.partyShowChat }); paint(); }),
            chip('Reactions', s.partyShowReactions, () => { setSettings({ partyShowReactions: !s.partyShowReactions }); paint(); })])
        ])
      ]);
      chat.scrollTop = chat.scrollHeight;
      r.unread = 0;
    }
    const all = panel.querySelectorAll('.f');
    if (at >= 0 && all[at]) TV.focus(all[at]); else if (!panel.contains(document.activeElement)) focusFirst(l);
  }
  // Repainted as the room changes — but never while a message is being typed.
  const off = Party.on(kind => { if (kind === 'room' || kind === 'chat') { if (draft.classList.contains('editing')) return; paint(); } });
  drv.setPanel(true);
  openLayer(l, parent);
  paint();
}

/* ---------- Join by code, from the rail (PartyJoin.kt) ---------- */
function joinPartyScreen() {
  let code = '', error = '';
  const slots = h('div.pslots');
  const err = h('div.t-label.dangerc', { style: 'margin-top:14rem;min-height:20rem' });
  const box = field('Type the code', { icon: 'users', first: true, onInput: v => { code = v.toUpperCase().replace(/[^0-9A-Z]/g, '').slice(0, 8); error = ''; paintSlots(); }, onSubmit: join });
  box.style.flex = '1';
  const el = h('div.pjoin', null, h('div.pjoinbox', null, [
    h('div.pseats', null, [avatar(pstore.who, 76), h('div.pseat', null, icon('plus', 26)), h('div.pseat', null, icon('plus', 26))]),
    h('div.t-title.bold', { text: 'Join a watch party', style: 'margin-top:22rem;font-size:30rem;line-height:38rem' }),
    h('div.t-label.muted', { text: 'Enter the 8-character code your friend shared.', style: 'margin-top:8rem' }),
    slots, err,
    h('div.row', { 'data-row': '1', style: 'gap:12rem;margin-top:14rem;width:100%' }, [box, tvButton('Join', join, { icon: 'log-in', primary: true })]),
    h('div.t-meta.faint', { text: 'Only play, pause and where you are are shared, encrypted. The TV shows what’s on before anything plays.\nTo host, start a party from the player.', style: 'margin-top:24rem;text-align:center;white-space:pre-line' })
  ]));
  const l = { el, root: el, onBack: () => closeLayer(l) };
  function paintSlots() {
    const kids = [];
    for (let i = 0; i < 8; i++) {
      if (i === 4) kids.push(h('div.pdash', { text: '–' }));
      kids.push(h('div.pslot' + (error ? '.wrong' : i === code.length ? '.next' : code[i] ? '.has' : ''), null, [h('div.ch', { text: code[i] || '' }), h('div.ln')]));
    }
    swap(slots, kids);
    err.textContent = error || ' ';
  }
  function join() {
    code = box.input.value.toUpperCase().replace(/[^0-9A-Z]/g, '').slice(0, 8);
    if (code.length < 8) { error = 'The code is 8 letters and numbers.'; return paintSlots(); }
    if (!partyCodeOf(code)) { error = 'That isn’t a watch party code.'; return paintSlots(); }
    closeLayer(l);
    toast('Joining the watch party…');
    setTimeout(() => Party.join(code), 50); // the code's stretch takes a moment: the toast first
  }
  paintSlots();
  openLayer(l);
}

/* ---------- Settings → Watch party (Pages.kt) ---------- */
function partySettings(repaint) {
  const s = settings(), me = pstore.who, inParty = Party.room;
  const kids = [section('Watch party', 'Off, the player has no party button. Turning it off leaves any party you’re in.',
    options([true, false], s.partyOn, v => v ? 'On' : 'Off', v => { setSettings({ partyOn: v }); if (!v) { Party.leave(); Party.last = null; } repaint(); }))];
  if (!s.partyOn) return kids;
  const last = Party.last;
  if (last && !inParty) kids.push(section(last.leader ? 'You ended your watch party' : last.ended ? 'The watch party has ended' : 'You left the watch party',
    last.leader ? 'Reopen it — the code everyone has still works.' : 'Rejoin to watch together again.',
    h('div.row', { 'data-row': '1', style: 'gap:10rem;margin-top:12rem' }, [tvButton(last.leader ? 'Reopen the party' : 'Rejoin the party', () => { Party.rejoin(); repaint(); }, { icon: 'users', primary: true }),
      tvButton('Forget it', () => { Party.last = null; repaint(); })])));
  if (inParty) kids.push(section('Join a watch party', 'You’re in a party now. Leave it from the party button in the player.', h('div', { style: 'margin-top:12rem' }, tvButton('Leave the party', () => { Party.leave(); repaint(); }, { icon: 'log-out' }))));
  else {
    const said = h('div.t-meta.faint', { style: 'margin-top:8rem' });
    const f = field('K7Q2-M9XD', { width: 260 });
    kids.push(section('Join a watch party', 'Type the 8-character code the leader shares. An older invite link? Scan the code below with your phone and paste it there. The TV asks before it plays anything.', [
      h('div.row', { 'data-row': '1', style: 'gap:10rem;margin-top:12rem' }, [f, tvButton('Join', () => {
        if (!partyCodeOf(f.input.value) && !parseInvite(f.input.value)) { said.textContent = 'That isn’t a party code — it’s 8 letters and numbers, like K7Q2-M9XD.'; return; }
        said.textContent = 'Joining…';
        setTimeout(() => { Party.join(f.input.value); said.textContent = 'Joining — the TV asks before anything plays.'; }, 50);
      }, { icon: 'users', primary: true })]), said,
      phoneKey('watch party link', link => Party.join(link) == null ? 'That isn\'t a whole watch party link — copy all of it.' : 'Joining — look at the TV.', { label: 'Paste the link from your phone' })]));
  }
  const name = field(me.name, { value: s.partyName, width: 420, onInput: v => setSettings({ partyName: v.slice(0, 24) }) });
  kids.push(section('Your name', 'What the others see. Left blank, it is the profile’s name, ' + me.name + '.', name));
  kids.push(section('Guests’ requests', 'When you lead a party and a guest asks to pause, play or jump.',
    options(['ask', 'allow', 'off'], s.partyAsks, v => ({ ask: 'Ask me', allow: 'Allow at once', off: 'Ignore' })[v], v => setSettings({ partyAsks: v }))));
  kids.push(section('Wait for slow connections', 'When you lead, the film pauses for anyone whose stream stops to load, for this long at most.',
    options([0, 30, 60, 120], s.partyWaitSec, v => v === 0 ? 'Don’t wait' : v < 60 ? v + ' s' : v / 60 + ' min', v => setSettings({ partyWaitSec: v }))));
  kids.push(section('On the picture', 'Chat messages and reactions over the film while the party panel is shut.',
    h('div.row', { 'data-row': '1', style: 'gap:10rem' }, [chip('Chat messages', s.partyShowChat, () => { setSettings({ partyShowChat: !s.partyShowChat }); repaint(); }),
      chip('Reactions', s.partyShowReactions, () => { setSettings({ partyShowReactions: !s.partyShowReactions }); repaint(); })])));
  kids.push(section('Smooth catch-up', 'As a guest, a small gap to the leader closes by playing up to 8% faster or slower. Off, the player jumps instead.',
    options([true, false], s.partySmooth, v => v ? 'On' : 'Off', v => setSettings({ partySmooth: v }))));
  return kids;
}
