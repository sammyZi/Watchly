// A phone as this TV's remote, as Remote.kt has it: Watchly on the phone finds the TV on the home network or reads its
// code, and from then on its arrows are key presses of the app's own, and what it types goes into the box with the
// focus, past the TV's keyboard. The service holds the line to it (service/remote.js) and hands over what it says.
'use strict';
const Remote = (() => {
  const CODES = { up: 38, down: 40, left: 37, right: 39, ok: 13, back: 461 };
  let run = 0, on = {}, last = '', stateT = 0, telling = false, heardAt = 0, name = 'TV', onCode = null, onPhones = null;
  let box = null, boxId = 0;
  const asides = {}; // phones with a title's page open, there for its "Play on TV", and not in use as the remote
  const inUse = () => Object.keys(on).some(i => !asides[i]);

  const phones = () => store.get('remote-phones', []);
  function savePhones(l) { store.set('remote-phones', l); if (onPhones) onPhones(); }
  function id() {
    let v = store.get('remote-id', null);
    if (!v) store.set('remote-id', v = Array.prototype.map.call(crypto.getRandomValues(new Uint8Array(8)), b => ('0' + b.toString(16)).slice(-2)).join(''));
    return v;
  }
  // The body goes as plain text: as JSON, a browser asks the service first whether it may.
  const call = (what, body, ms) => TV.service().then(b => TV.getJSON(b + '/remote/' + what, ms || 8000, { method: 'POST', body: JSON.stringify(body || {}) }));
  const pause = ms => new Promise(r => setTimeout(r, ms));
  const open = () => call('open', { id: id(), name, phones: phones() });

  /** While Watchly is on screen: phones can find this TV, and what they say is asked for as it comes. */
  async function start() {
    const mine = ++run;
    name = await TV.model();
    // A set that has no service won't get one by asking on: once each time the app comes to the front.
    try { await TV.service(); } catch (e) { return; }
    while (mine === run) {
      try {
        const r = await open();
        if (!r.port) { await pause(10000); continue; } // no network yet
        // Nothing for a while: opened again, which does nothing unless the TV's address has changed.
        for (;;) {
          const got = await call('next', null, 40000);
          if (mine !== run) return;
          if (!got.news) break;
          got.news.forEach(hear);
        }
      } catch (e) { await pause(5000); }
    }
  }
  function stop() {
    run++;
    Object.keys(on).forEach(gone);
    code(null);
    call('close').catch(() => {});
  }

  function hear(n) {
    if (n.paired) {
      savePhones(phones().filter(p => p.key !== n.paired.key).concat([n.paired]));
      if (n.code && onCode) onCode(n.paired.name);
    } else if (n.ask) code(n.ask);
    else if (n.asked) code(null);
    else if (n.on) { on[n.on] = {}; if (n.aside) asides[n.on] = true; else heardAt = Date.now(); last = ''; watch(); }
    else if (n.off) gone(n.off);
    else if (n.from && on[n.from]) { heardAt = Date.now(); act(n.m, on[n.from]); tell(); }
  }
  function gone(i) {
    const held = on[i];
    delete on[i]; delete asides[i];
    Object.keys(held || {}).forEach(k => press(k, true, 0, held)); // gone with a finger still on an arrow
    watch();
  }
  // Nobody touches the TV's own remote meanwhile, and its screen saver would come on.
  function watch() {
    const any = Object.keys(on).length > 0;
    TV.awake(inUse());
    clearInterval(stateT);
    if (any) { tell(); stateT = setInterval(tell, 200); }
  }

  /* ---- What the phone shows ---- */
  function field() {
    const a = document.activeElement, f = a && a.closest ? a.closest('.field') : null;
    if (f !== box) { box = f; boxId++; }
    return f;
  }
  function canGo() { return !!tabLayer && layers[0] === tabLayer && !playing && !document.querySelector('.profiles,.welcome,.agree,.news'); }
  // A film on gives way; not one in a watch party, which is everyone's.
  function canWatch() { return !!tabLayer && layers[0] === tabLayer && !Party.room && !document.querySelector('.profiles,.welcome,.agree,.news'); }
  function state() {
    const f = field(), film = playing && playing.film, i = f && f.input, secret = !!i && i.type === 'password';
    return { name, nav: canGo(), titles: canWatch(), volume: TV.hasVolume(),
      // A password already in the box stays on the TV.
      field: f ? { id: boxId, hint: i.getAttribute('placeholder') || '', secret, digits: i.getAttribute('inputmode') === 'numeric', open: f.classList.contains('editing'), value: secret ? '' : i.value } : undefined,
      // To the second, so nothing is sent between two of them.
      film: film ? { title: film.title, sub: film.sub, art: film.art || undefined, next: film.next(), paused: film.paused(), at: Math.floor(film.at()), duration: Math.floor(film.duration()) } : undefined };
  }
  function tell() {
    if (telling || !Object.keys(on).length) return;
    const s = state(), text = JSON.stringify(s);
    if (text === last) return;
    last = text;
    telling = true;
    call('state', s).catch(() => { last = ''; }).then(() => { telling = false; });
  }

  /* ---- What it is told ---- */
  function act(m, held) {
    const f = field(), film = playing && playing.film;
    const mine = f && Number(m.id) === boxId; // for the box it was typed for: the focus may have moved on since
    if (m.t === 'key') press(m.k, !!m.up, Number(m.n) || 0, held);
    else if (m.t === 'text' && mine) { f.input.value = String(m.v || '').slice(0, 2000); f.input.dispatchEvent(new Event('input')); }
    else if (m.t === 'submit' && mine) { TV.focus(f); f.classList.remove('editing'); f.input._submit(); }
    else if (m.t === 'go' && canGo()) {
      showTab(m.to === 'search' ? 'Search' : 'Home');
      const to = field();
      if (to && m.to === 'search') to.click();
    } else if (m.t === 'watch' && canWatch()) watchTitle(m);
    else if (m.t === 'play' && film) film.toggle();
    else if (m.t === 'next' && film && film.next()) film.goNext();
    else if (m.t === 'seek' && film && isFinite(m.to)) film.seek(Number(m.to));
    else if (m.t === 'volume') TV.volume(Number(m.by) || 0);
  }
  function watchTitle(m) {
    if (!m.id || typeof m.id !== 'string' || m.id.length > 200) return;
    if (playing) playing.close(true);
    showTab('Home');
    const at = Number(m.at);
    openPage(detailPage({ id: m.id, type: String(m.type || (m.kind === 'movie' ? 'movie' : 'series')), name: String(m.title || '').slice(0, 300), poster: /^https:/.test(m.poster) ? m.poster : undefined },
      { ep: m.episode == null ? null : { season: Number(m.season), episode: Number(m.episode) }, at: at > 0 && isFinite(at) ? at : 0 }));
  }
  function press(k, up, n, held) {
    if (!CODES[k]) return;
    // An up with no down before it is somebody else's: let go already.
    if (up) { if (!held[k]) return; delete held[k]; } else held[k] = true;
    const f = field();
    if (k === 'back' && !up && f && f.classList.contains('editing') && document.activeElement === f) { f.classList.remove('editing'); return; }
    const e = new KeyboardEvent(up ? 'keyup' : 'keydown', { bubbles: true, cancelable: true, repeat: !up && n > 0 });
    Object.defineProperty(e, 'keyCode', { value: CODES[k] });
    // Back at the end of the way leaves Watchly, and a phone can't open it again.
    TV.stays = true;
    try { (document.activeElement || document.body).dispatchEvent(e); } finally { TV.stays = false; }
  }
  // The TV's own remote picked up again: the next box opens the TV's keyboard.
  document.addEventListener('keydown', e => { if (e.isTrusted) heardAt = 0; }, true);

  /* ---- The digits a phone is asked for, over whatever is on; nothing here to press, so the focus stays where it was ---- */
  let card = null;
  function code(ask) {
    if (card) document.body.removeChild(card);
    card = ask && h('div.remotecode', null, h('div', null, [h('div.t-label.muted', { text: 'Type this code on ' + ask.name }), h('div.digits', { text: ask.code })]));
    if (card) document.body.appendChild(card);
  }

  /* ---- Settings → Phone remote: the phones that have been paired, and the code that pairs another ---- */
  function page() {
    const pair = h('div'), list = h('div');
    let url = null, asked = false, note = '', shown = 0;
    const close = () => { if (asked) call('withdraw').catch(() => {}); asked = false; url = null; onCode = null; shown++; };
    function offer() {
      const mine = ++shown;
      asked = true;
      note = '';
      onCode = who => { close(); note = who + ' is a remote for this TV now.'; paint(); };
      const none = () => { if (mine === shown) { note = 'The TV isn\'t on a network a phone can reach.'; paint(); } };
      open().then(r => r.port ? call('offer') : {}).then(r => { if (mine !== shown) return; url = r.url || null; if (url) paint(); else none(); }, none);
    }
    function paint() {
      const had = pair.contains(document.activeElement);
      swap(pair, [
        h('div.row', { 'data-row': '1' }, tvButton(asked ? 'Cancel' : 'Add a phone', () => { if (asked) { close(); note = ''; } else offer(); paint(); }, { icon: asked ? 'x' : 'smartphone', primary: !asked })),
        url ? h('div.qrbox', { style: 'margin-top:14rem' }, [QR.canvas(url, 168), h('div.t-meta.faint', { style: 'max-width:520rem;margin-left:22rem',
          text: 'Scan with your phone\'s camera and tap "Open Watchly on this phone" on the page that opens. Your phone needs to be on the same Wi-Fi as the TV.' })]) : null,
        note ? h('div.t-meta.faint', { text: note, style: 'margin-top:10rem' }) : null
      ]);
      if (had) TV.focus(pair.querySelector('.tvbtn'));
      if (url) TV.reveal(pair);
    }
    function paintPhones() {
      const had = list.contains(document.activeElement);
      swap(list, phones().map(p => h('div.row', { 'data-row': '1', style: 'align-items:center;margin-top:16rem' }, [icon('smartphone', 20),
        h('div.t-label.one', { text: p.name, style: 'margin:0 14rem;max-width:420rem' }),
        tvButton('Remove', () => { savePhones(phones().filter(x => x.key !== p.key)); open().catch(() => {}); })])));
      if (had) TV.focus(list.querySelector('.tvbtn') || pair.querySelector('.tvbtn'));
    }
    onPhones = paintPhones;
    paint();
    paintPhones();
    const el = section('Phone remote', 'Use Watchly on your phone as the remote for this TV, and its keyboard to type and search. Works while Watchly is open on the TV, with both on the same Wi-Fi.', [
      h('div.t-body', { text: 'In Watchly on your phone, go to Settings → TV remote and choose this TV. Or scan a code:', style: 'max-width:720rem;margin-bottom:14rem' }), pair, list]);
    el._back = () => { if (!asked) return false; close(); note = ''; paint(); return true; };
    el._stop = () => { close(); onPhones = null; };
    return el;
  }

  return { start, stop, page, driving: () => inUse() && Date.now() - heardAt < 10000 };
})();
