// The Android TV app's building blocks for the web: Focusable, TvButton, Chip, Field, Sheet, Avatar,
// IMDb marks, Facts, the toast — and the stores. Plain ES2017 for Chrome 56 (Tizen 4) and up.
'use strict';

/* ---------- The app's words in the viewer's language (I18n.kt) ---------- */
// i18n/en.txt lists every phrase, one a line, {} where a name or number goes; each <tag>.txt has the same lines
// translated, with {1} {2}… for those parts. Applied as text is drawn (h's text and placeholder, add's strings),
// so a film's title, not in the list, shows as it is.
const LANGUAGES = { en: 'English', es: 'Español', pt: 'Português', fr: 'Français', de: 'Deutsch', it: 'Italiano', ru: 'Русский', tr: 'Türkçe',
  ar: 'العربية', hi: 'हिन्दी', id: 'Bahasa Indonesia', ja: '日本語', ko: '한국어', zh: '简体中文' };
const ENGLISH_NAMES = { en: 'English', es: 'Spanish', pt: 'Portuguese', fr: 'French', de: 'German', it: 'Italian', ru: 'Russian', tr: 'Turkish', ar: 'Arabic', hi: 'Hindi', id: 'Indonesian', ja: 'Japanese', ko: 'Korean', zh: 'Chinese' };
const I18N = { exact: null, forms: [], seen: {}, size: 0 };
// The picked language, "" for the TV's own; for every profile, as on Android.
function pickedLanguage() { return store.get('language', ''); }
function languageTag() {
  const own = String(navigator.language || 'en').slice(0, 2).toLowerCase();
  return pickedLanguage() || (LANGUAGES[own] ? own : 'en');
}
// The list has most apostrophes straight, the code has them curly: a phrase is looked up as if all were straight.
function straight(s) { return s.replace(/’/g, '\''); }
function useLanguage(en, to) {
  const exact = {}, forms = [];
  // A file a line short would shift every word after it: then nothing is translated rather than wrongly.
  if (to.length === en.length) en.forEach((e, i) => {
    if (e.indexOf('{}') >= 0) forms.push([new RegExp('^' + e.split('{}').map(p => p.replace(/[.*+?^${}()|[\]\\]/g, '\\$&').replace(/['’]/g, '[\'’]')).join('(.+?)') + '$'), to[i], e.replace(/\{\}/g, '').length]);
    else exact[straight(e)] = to[i];
  });
  forms.sort((a, b) => b[2] - a[2]); // most words first: "{} of {} watched" before "{} watched"
  I18N.exact = exact; I18N.forms = forms; I18N.seen = {}; I18N.size = 0;
}
function loadLanguage() {
  const tag = languageTag();
  if (tag === 'en') { I18N.exact = null; return Promise.resolve(); }
  const lines = t => fetch('i18n/' + t + '.txt').then(r => r.text()).then(s => s.replace(/\r/g, '').replace(/\n$/, '').split('\n'));
  return Promise.all([lines('en'), lines(tag)]).then(p => useLanguage(p[0], p[1])).catch(() => { /* English, then */ });
}
function tr(s) {
  if (!I18N.exact || typeof s !== 'string' || !s.trim()) return s;
  if (s in I18N.seen) return I18N.seen[s];
  const word = x => I18N.exact[straight(x)];
  let out = word(s);
  if (out == null) { const t = s.trim(); if (word(t) != null) out = s.replace(t, word(t)); }
  if (out == null && s.length <= 200) { // overviews are long; no phrase with a gap is
    for (const f of I18N.forms) {
      const m = f[0].exec(s);
      if (!m) continue;
      out = f[1];
      for (let i = 1; i < m.length; i++) out = out.split('{' + i + '}').join(word(m[i]) != null ? word(m[i]) : m[i]);
      break;
    }
  }
  if (out == null) out = s;
  // ponytail: emptied at 3000 rather than kept as an LRU; titles and overviews pass through too.
  if (++I18N.size > 3000) { I18N.seen = {}; I18N.size = 0; }
  I18N.seen[s] = out;
  return out;
}

/* ---------- DOM ---------- */
// Chrome before 84 (webOS 4 to 6, Tizen 5.5 and 6) knows no gap in a flex box: there GAP_CSS, which build.mjs makes from
// style.css (gap.js), gives the same room as margins, and a gap in an element's own style gets a class of it.
const NO_GAP = (() => {
  try {
    const box = document.createElement('div');
    box.style.cssText = 'position:absolute;display:flex;flex-direction:column;row-gap:9px';
    box.appendChild(document.createElement('div'));
    box.appendChild(document.createElement('div'));
    document.body.appendChild(box);
    const none = box.offsetHeight === 0;
    document.body.removeChild(box);
    if (none && typeof GAP_CSS === 'string') {
      const css = document.createElement('style');
      css.textContent = GAP_CSS;
      document.head.insertBefore(css, document.head.querySelector('link')); // before style.css, whose own margins win
    }
    return none;
  } catch (e) { return false; }
})();
function gapClass(style) {
  const m = /(?:^|;)\s*gap:\s*([^;]+)/.exec(style);
  return m ? 'g' + (m[1].trim() + (/column/.test(style) ? 'c' : '') + (/flex-wrap/.test(style) ? 'w' : '')).replace(/\W/g, '_') : '';
}
function h(tag, props, kids) {
  const bits = tag.split('.');
  const el = document.createElement(bits[0] || 'div');
  if (bits.length > 1) el.className = bits.slice(1).join(' ');
  for (const k in props || {}) {
    const v = props[k];
    if (v == null || v === false) continue;
    if (k === 'text') el.textContent = tr(String(v));
    else if (k === 'placeholder') el.setAttribute(k, tr(v));
    else if (k === 'bg') { if (v) el.style.backgroundImage = 'url(' + JSON.stringify(v) + ')'; }
    else if (k === 'style') {
      el.style.cssText += ';' + v; // added: a [bg] given before it was wiped, and the services' logos with it
      if (NO_GAP && gapClass(v)) el.classList.add(gapClass(v));
    }
    else if (k.indexOf('on') === 0) el[k] = v;
    else el.setAttribute(k, v === true ? '' : v);
  }
  add(el, kids);
  if (el.classList.contains('f') && !el.hasAttribute('tabindex')) el.tabIndex = -1;
  return el;
}
function add(el, kids) {
  [].concat(kids == null ? [] : kids).forEach(c => {
    if (c == null || c === false) return;
    if (Array.isArray(c)) return add(el, c);
    el.appendChild(typeof c === 'object' ? c : document.createTextNode(tr(String(c))));
  });
  return el;
}
function clear(el) { while (el.firstChild) el.removeChild(el.firstChild); return el; }
function swap(el, kids) { return add(clear(el), kids); }
// A long row or grid is built as it is walked, as Compose's lazy lists are: [first] of its cells now, and always [ahead]
// past the one in focus (TV.reveal). Home alone was 499 cards at once, each a picture held in the TV's memory.
function feed(box, list, make, first, ahead) {
  clear(box);
  const upTo = n => { while (box.children.length < n && box.children.length < list.length) box.appendChild(make(list[box.children.length], box.children.length)); };
  box._feed = cell => {
    if (box.children.length >= list.length) return;
    let past = 0;
    for (let c = cell.nextElementSibling; c && past < ahead; c = c.nextElementSibling) past++;
    upTo(box.children.length + ahead - past);
  };
  upTo(first);
  return box;
}
const ROW_FIRST = 8, ROW_AHEAD = 7, GRID_FIRST = 30, GRID_AHEAD = 24; // a row shows 4 or 5 cards, a grid 5 across and 2 or 3 down
function feedRow(box, list, make) { return feed(box, list, make, ROW_FIRST, ROW_AHEAD); }
function feedGrid(box, list, make, first) { return feed(box, list, make, Math.max(GRID_FIRST, first || 0), GRID_AHEAD); }

const SVGNS = 'http://www.w3.org/2000/svg';
function icon(name, size) {
  const s = document.createElementNS(SVGNS, 'svg');
  s.setAttribute('class', 'i');
  s.setAttribute('viewBox', '0 0 24 24');
  s.style.width = s.style.height = (size || 20) + 'rem';
  (ICONS[name] || []).forEach(d => {
    const p = document.createElementNS(SVGNS, 'path');
    p.setAttribute('d', d);
    s.appendChild(p);
  });
  return s;
}

/* ---------- Stores: global, and per profile as Android's Kv.useProfile ---------- */
const store = {
  get(k, d) { try { const v = localStorage.getItem('watchly.' + k); return v ? JSON.parse(v) : d; } catch (e) { return d; } },
  set(k, v) {
    try {
      if (v == null) return localStorage.removeItem('watchly.' + k);
      const s = JSON.stringify(v);
      for (;;) {
        // Full (a TV gives the app about 5 MB): what was only kept to show sooner makes room. Nothing did, so once the
        // catalogues had filled it, every resume spot after was lost without a word.
        try { return localStorage.setItem('watchly.' + k, s); } catch (e) { if (!store.makeRoom()) return; }
      }
    } catch (e) { /* no storage at all */ }
  },
  // When a kept answer ({ at, … }) was kept; 0: it isn't there. Read off its start, not parsed: some are a megabyte.
  at(k) { try { return Number((/^\{"at":(\d+)/.exec(localStorage.getItem('watchly.' + k) || '') || [])[1]) || 0; } catch (e) { return 0; } },
  // The oldest quarter of the kept answers (data.js's cached and kept), gone; false when there are none left.
  makeRoom() {
    const old = [];
    for (let i = 0; i < localStorage.length; i++) { const k = localStorage.key(i); if (/^watchly\.[ck]\./.test(k)) old.push([k, store.at(k.slice(8))]); }
    old.sort((a, b) => a[1] - b[1]).slice(0, Math.ceil(old.length / 4)).forEach(x => localStorage.removeItem(x[0]));
    return old.length > 0;
  }
};
// TMDB's terms: nothing of theirs is kept longer than six months.
try { Object.keys(localStorage).forEach(k => { const at = /^watchly\.[ck]\./.test(k) && store.at(k.slice(8)); if (at && Date.now() - at > 180 * 864e5) localStorage.removeItem(k); }); } catch (e) { /* no storage at all */ }
const guestMemory = {};
const pstore = {
  who: null,
  key(k) { return 'p.' + (pstore.who ? pstore.who.id : 'none') + '.' + k; },
  get(k, d) { if (pstore.who && pstore.who.guest) return k in guestMemory ? guestMemory[k] : d; return store.get(pstore.key(k), d); },
  set(k, v) { if (pstore.who && pstore.who.guest) guestMemory[k] = v; else store.set(pstore.key(k), v); }
};

/* ---------- Words ---------- */
function pad2(n) { return (n < 10 ? '0' : '') + n; }
function clock(s) {
  s = Math.max(0, Math.floor(s || 0));
  const hh = Math.floor(s / 3600), mm = Math.floor(s / 60) % 60;
  return (hh ? hh + ':' + pad2(mm) : mm) + ':' + pad2(s % 60);
}
function delta(s) { return (s >= 0 ? '+' : '−') + clock(Math.abs(s)); }
function leftLabel(s) { const m = Math.max(1, Math.round(s / 60)); return m >= 60 ? Math.floor(m / 60) + 'h ' + (m % 60) + 'm left' : m + 'm left'; }
function timeOfDay(d) { return d.toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' }); }
function bytes(n) {
  if (!n) return '';
  const u = ['B', 'KB', 'MB', 'GB', 'TB'];
  let i = 0;
  while (n >= 1024 && i < u.length - 1) { n /= 1024; i++; }
  return (n >= 10 || i < 3 ? Math.round(n) : n.toFixed(1)) + ' ' + u[i];
}
function speed(bps) { return bps >= 1048576 ? (bps / 1048576).toFixed(1) + ' MB/s' : Math.round(bps / 1024) + ' KB/s'; }
function enc(s) { return encodeURIComponent(s); }
function epCode(s, e) { return 'S' + s + ':E' + e; }
function ago(at) {
  const m = Math.floor((Date.now() - at) / 60000);
  return m < 1 ? 'now' : m < 60 ? m + ' min ago' : m < 1440 ? Math.floor(m / 60) + ' h ago' : Math.floor(m / 1440) + ' d ago';
}
function plural(n, one, many) { return n + ' ' + (n === 1 ? one : many || one + 's'); }

/* ---------- Toast: bottom right, the red alert mark, seven seconds ---------- */
let toastTimer;
function toast(msg) {
  const t = document.getElementById('toast');
  swap(t, [icon('circle-alert', 20), h('div.t-label', { text: msg })]);
  t.className = 'on';
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { t.className = ''; }, 7000);
}

/* ---------- Focus and scrolling ---------- */
// Containers scroll by transform, as Compose's lists do: .track (a row, the focused card held at its left
// edge), .vscroll (a page: minimal scroll, or pinned to a [data-pin] block), .homerows (the row on top).
function offsetIn(el, box) {
  let x = 0, y = 0;
  for (let n = el; n && n !== box; n = n.offsetParent) { x += n.offsetLeft; y += n.offsetTop; }
  return { x, y };
}
function slideTo(inner, axis, v) {
  if (inner['_' + axis] === v) return;
  inner['_' + axis] = v;
  inner.style.transform = 'translate(' + (-(inner._x || 0)) + 'px,' + (-(inner._y || 0)) + 'px)';
}
let liveTrack = null; // the row being walked: its own layer on the GPU while it is, so a step slides it and draws nothing again
TV.reveal = function (el) {
  for (let n = el; n.parentNode; n = n.parentNode) if (n.parentNode._feed) { n.parentNode._feed(n); break; }
  const track = el.closest('.track');
  if (track !== liveTrack) {
    if (liveTrack) liveTrack.classList.remove('live');
    if (track) track.classList.add('live');
    liveTrack = track;
  }
  if (track) {
    const inner = track.firstElementChild;
    const cs = getComputedStyle(track);
    const room = track.clientWidth - parseFloat(cs.paddingLeft) - parseFloat(cs.paddingRight);
    const cell = el.closest('.track > .in > *') || el;
    const x = offsetIn(cell, inner).x;
    slideTo(inner, 'x', Math.max(0, Math.min(x, inner.scrollWidth - room)));
  }
  const rows = el.closest('.homerows');
  if (rows) {
    const row = el.closest('.trow') || el;
    slideTo(rows.firstElementChild, 'y', offsetIn(row, rows.firstElementChild).y);
    if (rows._reach) rows._reach(row);
    return;
  }
  const vs = el.closest('.vscroll');
  if (vs) {
    const inner = vs.firstElementChild;
    const pin = el.closest('[data-pin]');
    let y;
    if (pin && vs.contains(pin)) y = offsetIn(pin, inner).y - Number(pin.getAttribute('data-pin') || 0) * remPx();
    else {
      const at = offsetIn(el, inner).y, cur = inner._y || 0, hgt = vs.clientHeight, m = Number(vs.getAttribute('data-margin') || 60) * remPx();
      y = cur;
      if (at - cur < m) y = at - m;
      else if (at + el.offsetHeight - cur > hgt - m) y = at + el.offsetHeight - hgt + m;
    }
    slideTo(inner, 'y', Math.max(0, Math.min(y, Math.max(0, inner.scrollHeight - vs.clientHeight))));
  }
};
function remPx() { return window.innerWidth / 960; }
function vscroll(kids, cls) { return h('div.vscroll' + (cls || ''), null, h('div.in', null, kids)); }
function track(kids, cls) { return h('div.track' + (cls || ''), null, h('div.in', null, kids)); }

/* ---------- Components ---------- */
function tvButton(label, onClick, o) {
  o = o || {};
  return h('button.f.fx.tvbtn' + (o.primary ? '.primary.ring' : ''), { onclick: onClick, onfocus: o.onFocus, 'data-first': o.first }, [o.icon ? icon(o.icon, 18) : null, h('span', { text: label })]);
}
function chip(label, on, onClick, o) {
  o = o || {};
  return h('button.f.fx.chip' + (on ? '.on' : ''), { onclick: onClick, 'data-first': o.first, onfocus: o.onFocus }, [o.icon ? icon(o.icon, 16) : null, h('span', { text: label })]);
}
// One of several, as a row of chips; coming in from above or below lands on the one in force.
function options(values, current, label, onPick) {
  const row = h('div.chiprow', { 'data-row': '1' });
  values.forEach(v => {
    const c = chip(label(v), v === current, () => { onPick(v); Array.prototype.forEach.call(row.children, x => x.classList.toggle('on', x === c)); });
    if (v === current) row._last = c;
    row.appendChild(c);
  });
  return row;
}
// A text box the remote lands on; OK opens the TV's keyboard (the input itself takes focus).
function field(placeholder, o) {
  o = o || {};
  const input = h('input' + (o.secret ? '.secret' : ''), { type: o.secret ? 'password' : 'text', placeholder, tabindex: '-1', autocomplete: 'off', spellcheck: 'false', inputmode: o.digits ? 'numeric' : null });
  if (o.value) input.value = o.value;
  const trail = h('div');
  const wrap = h('div.f.field', { style: o.width ? 'width:' + o.width + 'rem' : null, 'data-first': o.first }, [o.icon ? icon(o.icon, 22) : null, input, trail]);
  // A phone in use as the remote types here itself (remote.js): the TV's keyboard would only cover the page.
  wrap.onclick = () => { wrap.classList.add('editing'); if (!Remote.driving()) input.focus(); };
  input.addEventListener('blur', () => wrap.classList.remove('editing'));
  wrap.addEventListener('blur', e => { if (e.relatedTarget !== input) wrap.classList.remove('editing'); });
  input.addEventListener('input', () => { if (o.onInput) o.onInput(input.value); });
  input._submit = () => { if (o.onSubmit) o.onSubmit(input.value); };
  input._wrap = wrap;
  wrap.input = input;
  wrap.trail = trail;
  return wrap;
}
function imdbMark(r) { return r ? h('div.imdbmark', null, [h('b', { text: 'IMDb' }), h('span', { text: r })]) : null; }
function imdbBadge(r) { return h('div.imdbbadge', null, [h('b', { text: 'IMDb' }), h('span', { text: r })]); }
function progressLine(frac, height) {
  return h('div.progress', { style: height ? 'height:' + height + 'rem' : null }, h('i', { style: 'width:' + Math.round(Math.max(0, Math.min(1, frac)) * 100) + '%' }));
}
// "107 min" as "1h 47m" from the hour up; anything else as it came. Cinemeta gives some series "1 min": not under five.
function runtimeLabel(s) {
  const m = /^(\d+)\s*min$/i.exec(String(s || '').trim());
  if (!m) return s || '';
  const n = Number(m[1]);
  return n < 5 ? '' : n < 60 ? s : Math.floor(n / 60) + 'h' + (n % 60 ? ' ' + n % 60 + 'm' : '');
}
// Year · runtime · genres, dot-separated, the rating badge first.
function factsOf(m) {
  const out = [];
  const year = m.releaseInfo || m.year;
  if (year) out.push(String(year).slice(0, 9));
  if (runtimeLabel(m.runtime)) out.push(runtimeLabel(m.runtime));
  (m.genres || m.genre || []).slice(0, 3).forEach(g => out.push(g));
  return out;
}
function facts(m, cls) {
  return h('div.facts' + (cls || ''), null, [m.imdbRating ? imdbBadge(m.imdbRating) : null].concat(factsOf(m).map((f, i) => h('span.fact', { text: (i ? '  •  ' : '') + f }))));
}
// The title's logo when there is one, else its name set large.
// [onShown]: told once it is on show, with the logo's picture, or with nothing for a name.
function titleMark(m, maxH, maxW, style, onShown) {
  const name = h('div.' + (style || 't-hero') + '.clamp2', { text: m.name || '' });
  const url = logoOf(m);
  if (!url) { if (onShown) onShown(); return name; }
  const box = h('div', null, name);
  const img = new Image();
  img.className = 'titlemark';
  img.style.height = maxH + 'rem';
  img.style.width = maxW + 'rem';
  img.onload = () => { swap(box, img); if (onShown) onShown(img); };
  if (onShown) img.onerror = () => onShown();
  img.src = url;
  return box;
}
function spinner(size) { return h('div.spin', { style: size ? 'width:' + size + 'rem;height:' + size + 'rem' : null }); }

/* ---------- Avatars: the Open Peeps people and the dressed animals, on the profile's colour ---------- */
const PEOPLE = ['nova', 'theo', 'raj', 'maya', 'leo', 'kofi', 'ivy', 'rosa', 'amara', 'sana', 'jin', 'omar', 'zoe', 'gus', 'dev', 'kai'];
const PROFILE_ICONS = PEOPLE.concat(['ari', 'bea', 'gia', 'iris', 'kemi', 'mila', 'nico', 'quinn', 'ravi', 'tess', 'uma', 'suki']).map(n => 'people/' + n)
  .concat(['bear', 'fox', 'pig', 'owl', 'lion', 'cat', 'elephant', 'cow', 'dog', 'panda', 'rabbit', 'koala', 'tiger', 'monkey', 'penguin', 'frog'].map(n => 'animals/' + n));
const COLOURS = ['#e50914', '#2b8cff', '#f5a623', '#3ecf8e', '#a855f7', '#ff6b6b'];
function personOf(p) {
  if (p.icon && PROFILE_ICONS.indexOf(p.icon) >= 0) return p.icon;
  let sum = 0;
  (p.id + p.name).split('').forEach(c => { sum += c.charCodeAt(0); });
  return 'people/' + PEOPLE[sum % PEOPLE.length];
}
function hexA(hex, a) {
  const n = parseInt(hex.slice(1), 16);
  return 'rgba(' + (n >> 16 & 255) + ',' + (n >> 8 & 255) + ',' + (n & 255) + ',' + a + ')';
}
function avatarImage(iconName, colour, size) {
  const src = /^(https?:|data:)/.test(iconName) ? iconName : 'img/' + iconName + '.png';
  return h('div.avatar', { style: 'width:' + size + 'rem;height:' + size + 'rem;border-radius:' + size * 0.22 + 'rem' }, [
    h('div.tint', { style: 'background:' + hexA(colour || COLOURS[0], 0.28) }),
    h('img', { src, alt: '', style: /^(https?:|data:)/.test(iconName) ? 'object-fit:cover' : null })
  ]);
}
function avatar(p, size) {
  if (p.guest) {
    return h('div.avatar.guest', { style: 'width:' + size + 'rem;height:' + size + 'rem;border-radius:' + size * 0.22 + 'rem' }, [
      h('div.tint', { style: 'background:' + hexA('#7a7a7a', 0.28) }), icon('user', size * 0.5)
    ]);
  }
  return avatarImage(p.icon && /^(https?:|data:)/.test(p.icon) ? p.icon : personOf(p), p.colour, size);
}

/* ---------- Layers: pages and the panels over them (a sheet, a panel in the player) ---------- */
// Each layer: { el, onKey(k) -> true if handled, onBack(), root }. The top one gets the keys.
const layers = [];
function topLayer() { return layers[layers.length - 1]; }
function openLayer(l, parent) {
  const prev = topLayer();
  if (prev) prev.last = document.activeElement;
  layers.push(l);
  (parent || document.getElementById('app')).appendChild(l.el);
  focusFirst(l);
  return l;
}
function closeLayer(l) {
  const i = layers.indexOf(l);
  if (i < 0) return;
  // A panel open in it goes first: left in the list, out of sight, it went on taking the remote's keys.
  layers.slice(i + 1).reverse().forEach(x => { if (l.el.contains(x.el)) closeLayer(x); });
  layers.splice(i, 1);
  if (l.onClose) l.onClose();
  if (l.el.parentNode) l.el.parentNode.removeChild(l.el);
  const t = topLayer();
  if (t && i === layers.length) {
    if (t.last && t.el.contains(t.last) && t.last.getClientRects().length) TV.focus(t.last);
    else focusFirst(t);
    if (t.onShow) t.onShow();
  }
}
function focusFirst(l) {
  const root = l.root || l.el;
  const target = root.querySelector('.f[data-first]') || root.querySelector('.f');
  if (target) TV.focus(target);
}

// A choice, down the right edge: the remote stays in it until a pick or Back.
function sheet(title, opts, selected, onPick, o) {
  o = o || {};
  const list = h('div.in');
  const box = vscroll(list);
  box.setAttribute('data-margin', '80');
  const el = h('div.sheetwrap', null, h('div.sheet', null, [h('div.t-display', { text: title }), box]));
  const layer = { el, root: el.querySelector('.sheet'), onBack() { closeLayer(layer); if (o.onDismiss) o.onDismiss(); } };
  function paint(options, sel) {
    clear(list);
    if (!options.length) list.appendChild(o.busy ? h('div', { style: 'display:flex;justify-content:center;padding-top:40rem' }, spinner(44)) : h('div.note', { text: o.empty || 'Nothing to choose from.' }));
    options.forEach(op => {
      const on = o.many ? sel.indexOf(op.value) >= 0 : sel !== undefined && op.value === sel;
      list.appendChild(h('button.f.fx.opt' + (on ? '.on' : ''), {
        'data-first': (on && !o.many) || null,
        // o.many: sel is the ticked ones, which onPick changes. The list stays, and Back is done.
        onclick() { if (o.many) { onPick(op.value); paint(options, sel); TV.focus(list.children[options.indexOf(op)]); return; } if (!o.stay) closeLayer(layer); onPick(op.value); }
      }, [h('div.chk', null, on ? icon('check', 20) : null), h('div.tx', null, [h('div.lbl.clamp2', { text: op.label }), op.hint ? h('div.hint', { text: op.hint }) : null])]));
    });
  }
  paint(opts, selected);
  layer.repaint = (options, sel) => { paint(options, sel); focusFirst(layer); };
  openLayer(layer, o.parent);
  return layer;
}
