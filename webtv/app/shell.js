// The shell, as App.kt has it: the terms, Who's watching, the first-launch tour, then the tabs under the
// navigation rail with pages stacked over them; Back takes one off. Keys go to the top layer.
'use strict';
const appEl = document.getElementById('app');
const TABS = [['Search', 'search', searchPage], ['Home', 'house', homePage], ['Library', 'history', libraryPage], ['Notifications', 'bell', notificationsPage], ['Settings', 'settings', settingsPage]];
let tabName = 'Home', tabLayer = null, rail = null;

/* ---------- Pages ---------- */
function viewFirst(l) {
  const v = l.view;
  const t = v && v.first ? v.first() : null;
  if (t) { l.at = t; return TV.focus(t); }
  if (v && v.waits) { if (document.activeElement) document.activeElement.blur(); return; } // Home: the first card, once a row has one
  focusFirst(l);
}
function refocus(v) {
  const l = v.layer;
  if (!l || l !== topLayer()) return;
  if (!l.root.contains(document.activeElement) && !(rail && rail.contains(document.activeElement))) viewFirst(l);
}
function pageLayers() { return layers.filter(l => l.page); }
function openPage(view) {
  if (!view.el.classList.contains('page')) view.el.classList.add('page', 'stop');
  const under = pageLayers().pop();
  const l = { el: view.el, root: view.el, view, page: true, onBack: () => { if (view.onBack && view.onBack()) return; closePage(l); }, onClose: view.onClose, onShow: view.onShow };
  view.layer = l;
  if (under) under.last = document.activeElement;
  openLayer(l);
  if (under) under.el.style.display = 'none';
  viewFirst(l);
  return l;
}
function closePage(l) {
  const pages = pageLayers();
  const under = pages[pages.indexOf(l) - 1];
  if (under) under.el.style.display = '';
  closeLayer(l);
  if (under && under.view && under.view.onShow) under.view.onShow();
}
function openTitle(m) { openPage(detailPage(m)); }

/* ---------- Tabs and the rail ---------- */
function showTab(name) {
  layers.slice().reverse().forEach(l => closeLayer(l));
  tabName = name;
  const t = TABS.filter(x => x[0] === name)[0];
  const view = t[2]();
  const content = h('div.page', null, view.el);
  rail = navRail();
  const el = h('div.page', null, [content, rail]);
  const l = { el, root: content, view, page: true, rail, onClose: view.onClose, onShow: view.onShow,
    onBack: () => { if (closeQr(view.el) || (view.onBack && view.onBack())) return; if (tabName !== 'Home') showTab('Home'); else TV.exit(); } };
  view.layer = l;
  tabLayer = l;
  layers.push(l);
  appEl.appendChild(el);
  viewFirst(l);
}
function refreshTab() { const had = tabName; showTab(had); }
function tabFace(t) {
  const n = t[0] === 'Notifications' ? unread() : 0;
  return [h('div.ic', null, [icon(t[1], 21), n ? h('div.dot') : null]), h('div.lbl', { text: n ? t[0] + ' (' + n + ')' : t[0] })];
}
// The dot as notifications come in, and as they are read, on the rail that is there.
function paintUnread() {
  const b = pstore.who && rail && rail.querySelector('[data-tab="Notifications"]');
  if (b) swap(b, tabFace(TABS.filter(t => t[0] === 'Notifications')[0]));
}
AniList.onChange = paintUnread;
function whoFace(who) { return [avatar(who, 36), h('div.name', { text: who.name })]; }
function navRail() {
  const who = pstore.who;
  const tabs = TABS.map(t => {
    const b = h('button.f.tab' + (t[0] === tabName ? '.on' : ''), { onclick: () => { if (t[0] !== tabName) showTab(t[0]); else leaveRail(); } }, tabFace(t));
    b.dataset.tab = t[0];
    return b;
  });
  // Under the pages, apart from them: actions, not places. The first not for kids: it picks from every film there is.
  const act = (name, label, go) => h('button.f.tab.join', { onclick: () => { leaveRail(); go(); } }, [h('div.ic', null, icon(name, 21)), h('div.lbl', { text: label })]);
  const acts = [kidsOn() ? null : act('dices', "Can't decide?", () => openPage(pressPage())), Party.enabled() && !Party.room ? act('users', 'Join a party', joinPartyScreen) : null].filter(Boolean);
  const el = h('div.rail', null, [h('div.col', null, [
    h('button.f.fx.ring.who', { onclick: () => switchProfile() }, whoFace(who)),
    h('div.grow')
  ].concat(tabs, acts.length ? h('div.railsep') : [], acts).concat([h('div.grow2')]))]);
  el.addEventListener('focusin', () => el.classList.add('open'));
  el.addEventListener('focusout', e => { if (!el.contains(e.relatedTarget)) el.classList.remove('open'); });
  return el;
}
function enterRail() {
  if (!rail) return;
  tabLayer.pageLast = document.activeElement;
  TV.focus(rail.querySelector('.tab.on') || rail.querySelector('.tab'));
}
function leaveRail() {
  rail.classList.remove('open');
  const back = tabLayer.pageLast;
  if (back && tabLayer.root.contains(back) && back.getClientRects().length) TV.focus(back);
  else viewFirst(tabLayer);
}

/* ---------- Who's watching ---------- */
function posterWall() {
  const wall = h('div.wall');
  Promise.all([catalog(shelfUrl('movie')), catalog(shelfUrl('series'))]).then(l => {
    const posters = l[0].slice(0, 14).concat(l[1].slice(0, 14)).filter(m => m.poster);
    if (!posters.length) return;
    const per = Math.ceil(posters.length / 3);
    const rows = [0, 1, 2].map(r => {
      const row = posters.slice(r * per, r * per + per);
      return h('div.wrow' + (r % 2 ? '.back' : ''), null, row.concat(row).map(m => h('div.p.art', { bg: m.poster })));
    });
    swap(wall, [h('div.tilt', null, rows), h('div.wash')]);
  }, () => {});
  return wall;
}
function fourDigits(v) { return String(v).replace(/\D/g, '').slice(0, 4); }
// A look at the wait after too many wrong PINs: say(seconds left, 0 for none), and again as it counts down while [el] is on screen.
function pinClock(id, el, say) {
  let t = 0;
  return function look() {
    clearTimeout(t);
    const left = Math.ceil(pinWaitLeft(id) / 1000);
    say(left);
    if (left) t = setTimeout(() => { if (document.body.contains(el)) look(); }, 500);
  };
}
function tooManyTries(seconds) { return tr('Too many wrong tries. Try again in ' + clock(seconds)); }
function profilesScreen(onPick, onCancel) {
  const box = h('div.center');
  const el = h('div.page.profiles', null, [posterWall(), box]);
  let mode = profiles().length ? 'pick' : 'edit', editing = null, pinFor = null;
  let side = 130, gap = 28; // a face, and the room between two
  let phone = null; // the editor's phone page, shut with it
  const endPhone = () => { if (phone) phone._stop(); phone = null; };
  const l = { el, root: el, page: true, onClose: endPhone, onBack: () => {
    if (closeQr(box)) return;
    if (mode !== 'pick' && profiles().length) { mode = 'pick'; paint(); return; }
    if (onCancel) { closeLayer(l); onCancel(); } else TV.exit();
  } };
  function tile(name, onClick, face, badge) {
    const t = h('div.tile', { style: 'width:' + (side + 10) + 'rem;margin:0 ' + gap / 2 + 'rem' }, [h('button.f.fx.ring.face', { onclick: onClick, onfocus: () => t.classList.add('has'), onblur: () => t.classList.remove('has') }, [face, badge ? h('div.badge', null, icon(badge, 16)) : null]), h('div.nm', { text: name })]);
    return t;
  }
  function paint() {
    endPhone();
    if (mode === 'pick' || mode === 'manage') {
      const managing = mode === 'manage';
      const list = profiles();
      // As big as fits: with five profiles and more the row was wider than the screen.
      const count = list.length + (managing ? 0 : list.length < 6 ? 2 : 1);
      gap = count > 5 ? 16 : 28;
      side = Math.min(140, (960 - 96 - gap * (count - 1)) / count) - 10;
      const tiles = h('div.tiles', { 'data-row': '1' }, list.map(p => tile(p.name, () => {
        // A locked one asks to be changed too: without, anyone could delete it or open it up.
        if (managing) locked(p.pin ? p : pinGuard(), () => edit(p)); else locked(p.pin ? p : null, () => pick(p));
      }, avatar(p, side), managing ? 'pencil' : p.pin ? 'lock' : null)).concat(managing ? [] : [
        tile('Guest', () => locked(pinGuard(), () => pick(GUEST)), avatar(GUEST, side)),
        list.length < 6 ? tile('Add profile', () => locked(pinGuard(), () => edit(null)), h('div.addtile', { style: 'width:' + side + 'rem;height:' + side + 'rem' }, icon('plus', 48))) : null
      ]));
      swap(box, h('div.picker', null, [
        h('div.t-hero', { text: managing ? 'Manage profiles' : 'Who’s watching?' }), tiles,
        h('div.row', { 'data-row': '1', style: 'gap:14rem' }, [tvButton(managing ? 'Done' : 'Manage profiles', () => { mode = managing ? 'pick' : 'manage'; paint(); }, { icon: managing ? 'check' : 'pencil' }), onCancel && !managing ? tvButton('Back', () => l.onBack()) : null])
      ]));
      TV.focus(tiles.querySelector('.face'));
    } else if (mode === 'edit') editor(editing);
    else if (mode === 'pin') pinPad(pinFor.p, pinFor.go);
  }
  function pick(p) { closeLayer(l); onPick(p); }
  function edit(p) { editing = p; mode = 'edit'; paint(); }
  // [go], once the PIN of [by] is right; at once without a [by].
  function locked(by, go) { if (!by) return go(); pinFor = { p: by, go }; mode = 'pin'; paint(); }
  function editor(p) {
    let name = p ? p.name : '', ic = p ? (p.icon || personOf(p)) : PROFILE_ICONS[0], colour = p ? p.colour : COLOURS[0], kids = p ? !!p.kids : false;
    const preview = h('div');
    const paintPreview = () => swap(preview, avatarImage(ic, colour, 160));
    const nameField = field('Name', { value: name, first: true, onInput: v => { name = v.slice(0, 20); } });
    const icons = h('div.icons');
    const paintIcons = () => swap(icons, PROFILE_ICONS.map(a => h('button.f.fx.ring.ic' + (a === ic ? '.on' : ''), { onclick: () => { ic = a; paintIcons(); paintPreview(); TV.focus(icons.querySelector('.ic.on')); } }, avatarImage(a, colour, 56))));
    const colours = h('div.colours', { 'data-row': '1' });
    const paintColours = () => { swap(colours, COLOURS.map(c => h('button.f.fx.ring.c', { style: 'background:' + c, onclick: () => { colour = c; paintColours(); paintIcons(); paintPreview(); TV.focus(colours.querySelector('[data-on]')); }, 'data-on': c === colour || null }, c === colour ? icon('check', 20) : null))); colours._last = colours.querySelector('[data-on]'); };
    const link = field('Link to an image', { width: 340 });
    const kidsNote = h('div.t-meta.faint', { style: 'margin-top:8rem' });
    const kidsRow = h('div.chiprow', { 'data-row': '1' });
    const paintKids = () => {
      swap(kidsRow, [chip('Kids profile', kids, () => { kids = true; paintKids(); TV.focus(kidsRow.firstChild); }, { icon: kids ? 'check' : null }), chip('Everything', !kids, () => { kids = false; paintKids(); TV.focus(kidsRow.lastChild); })]);
      kidsRow._last = kids ? kidsRow.firstChild : kidsRow.lastChild;
      kidsNote.textContent = tr(kids ? 'Family films and series only. No addons, stream search or links from other apps — give your own profile a PIN so it stays that way.' : 'Every title, addons and stream search included.');
    };
    // Kept only if it loads: → a Promise.
    const usePicture = u => new Promise((ok, no) => {
      const img = new Image(), bad = () => no(new Error('Couldn’t load that picture.'));
      if (!/^https?:\/\//.test(u)) return bad();
      img.onload = () => { ic = u; if (!icons.contains(document.activeElement)) paintIcons(); paintPreview(); ok(); };
      img.onerror = bad;
      img.src = u;
    });
    phone = phoneKey('image link', t => usePicture(t.trim()).then(() => 'Saved — that picture is on the TV now. You can close this page.'), { label: 'Paste from phone' });
    paintPreview(); paintIcons(); paintColours(); paintKids();
    const form = vscroll([
      h('div.t-display', { text: p ? 'Edit profile' : 'Add a profile' }),
      h('div.t-meta', { text: p ? 'Change the name, the face or the colour.' : 'Its own library, My List and resume points.', style: 'margin:4rem 0 20rem' }),
      nameField,
      h('div.t-over', { text: 'Icon', style: 'margin:22rem 0 10rem' }), icons,
      h('div.row', { 'data-row': '1', style: 'margin-top:14rem;gap:12rem' }, [link, tvButton('Use link', () => usePicture(link.input.value.trim()).catch(e => toast(e.message)), { icon: 'link' })]), phone,
      h('div.t-over', { text: 'Colour', style: 'margin:20rem 0 10rem' }), colours,
      h('div.t-over', { text: 'Kids', style: 'margin:20rem 0 10rem' }), kidsRow, kidsNote
    ], '.formscroll');
    form.style.height = '400rem';
    form.setAttribute('data-margin', '40');
    const buttons = h('div.row', { 'data-row': '1', style: 'margin-top:24rem;gap:12rem' }, [
      tvButton('Save', () => {
        name = nameField.input.value.trim().slice(0, 20) || 'Me';
        if (p) { updateProfile(p.id, { name, icon: ic, colour, kids }); mode = 'pick'; paint(); }
        else {
          const np = { id: 'p' + Date.now().toString(36), name, icon: ic, colour, kids };
          saveProfiles(profiles().concat([np]));
          pick(np);
        }
      }, { icon: 'check', primary: true }),
      profiles().length ? tvButton('Cancel', () => { mode = 'pick'; paint(); }) : null,
      p ? tvButton('Delete profile', () => sheet('Delete ' + p.name + '?', [{ value: 'no', label: 'Cancel' }, { value: 'yes', label: 'Delete profile' }], undefined, v => {
        if (v !== 'yes') return;
        removeProfile(p.id);
        if (pstore.who && pstore.who.id === p.id) onCancel = null; // the one that was open: nothing to go back to
        mode = profiles().length ? 'pick' : 'edit'; editing = null; paint();
      }), { icon: 'trash-2' }) : null
    ]);
    swap(box, h('div.editor', null, [preview, h('div.form', null, [form, buttons])]));
    TV.focus(nameField);
  }
  function pinPad(p, go) {
    let wrong = false;
    const say = h('div', { style: 'margin:6rem 0 22rem' });
    const look = pinClock(p.id, say, left => {
      say.textContent = left ? tooManyTries(left) : tr(wrong ? 'That’s not the PIN. Try again.' : 'Enter your PIN to open this profile.');
      say.className = 't-body' + (left || wrong ? ' danger' : '');
    });
    const f = field('• • • •', { secret: true, digits: true, width: 220, first: true, onInput: v => {
      const d = pinWaitLeft(p.id) ? '' : fourDigits(v);
      f.input.value = d;
      if (!d) return;
      wrong = false;
      // Opens on the fourth digit: nobody wants to reach for OK after a PIN.
      if (d.length === 4) {
        if (tryPin(p.id, d)) return go();
        wrong = true;
        f.input.value = '';
      }
      look();
    } });
    const hint = h('div.t-body', { style: 'max-width:420rem' });
    const back = tvButton('Back', () => { mode = 'pick'; paint(); });
    back.style.marginLeft = p.hint ? '12rem' : '';
    const show = p.hint ? tvButton('Show hint', () => {
      TV.focus(back); // the button goes once pressed: the remote on to what stays
      show.remove();
      back.style.marginLeft = '';
      hint.textContent = p.hint;
      hint.style.marginTop = '16rem';
    }) : null;
    const row = h('div', { 'data-row': '1', style: 'margin-top:24rem;display:flex' }, [show, back]);
    row._last = row.firstChild;
    look();
    swap(box, h('div.pinpad', null, [avatar(p, 110), h('div.t-display', { text: p.name, style: 'margin-top:16rem' }), say, f, hint, row]));
    TV.focus(f);
    if (!pinWaitLeft(p.id)) f.click(); // shut, there is nothing to type yet
  }
  openLayer(l);
  paint();
}
// Asked often, it looks twice a day: a timer that long would not count the TV's hours asleep.
function lookForEpisodes() { episodeAlerts(toast).then(paintUnread); }
setInterval(lookForEpisodes, 30 * 60e3);
function enterProfile(p) {
  pstore.who = p;
  applyAccent();
  trackersLoad();
  const onHome = () => pstore.who === p && tabLayer && tabName === 'Home' && topLayer() === tabLayer;
  Promise.all([stremioLoad(), nuvioLoad(), p.kids ? loadFamily() : null]).then(() => {
    if (!onHome()) return;
    // Built again only while focus is where it began: moved on from there, the place is kept and Continue Watching filled in.
    if (document.activeElement === (tabLayer.at || document.body)) refreshTab(); else tabLayer.onShow();
  }).then(() => stremioMore).then(() => { if (onHome()) tabLayer.onShow(); }); // a series gone on with on another device
  setTimeout(lookForEpisodes, 8000);
  if (!store.get('toured', false) && !p.guest) return welcome(() => { store.set('toured', true); store.set('whats-new', KEY.VERSION); showTab('Home'); });
  showTab('Home');
  if (whatsNewDue()) whatsNew();
}
function enterFresh(p) { if (p.guest) for (const k in guestMemory) delete guestMemory[k]; enterProfile(p); }
function switchProfile() {
  const was = pstore.who;
  profilesScreen(enterFresh, () => {
    // Back, perhaps from changing itself: made a kids profile or no longer one, every page is another, so it is entered anew.
    const now = pstore.who, face = rail && rail.querySelector('.who');
    if (!now.kids !== !was.kids) return enterProfile(now);
    if (face) swap(face, whoFace(now));
  });
}
// Asked again, as at a launch. The last profile's pages go with it, a film still opening too: a kids profile must not
// land on a grown-up's title.
function askWho() {
  layers.slice().reverse().forEach(l => closeLayer(l));
  tabLayer = rail = pstore.who = null;
  profilesScreen(enterFresh, null);
}

/* ---------- The tour: a welcome over a wall of what's trending, then genres ---------- */
function welcome(done) {
  const posters = h('div.posters');
  const shade = h('div.shade');
  const words = h('div.words');
  const el = h('div.page.welcome', null, [posters, shade, words]);
  let picked = settings().genres.slice();
  const l = { el, root: el, page: true, onBack: () => { if (step === 2) { step = 1; paint(); } } };
  let step = 1;
  Promise.all([catalog(shelfUrl('movie')), catalog(shelfUrl('series'))]).then(r => {
    const all = r[0].slice(0, 12).concat(r[1].slice(0, 12)).filter(m => m.poster);
    swap(posters, [0, 1].map(i => h('div.r', null, all.slice(i * 8, i * 8 + 8).map(m => h('div.p.art', { bg: m.poster })))));
  }, () => {});
  function paint() {
    shade.style.background = 'linear-gradient(to bottom, rgba(0,0,0,' + (step === 2 ? .8 : .35) + ') 0%, rgba(0,0,0,.85) 45%, #000 100%)';
    if (step === 1) {
      swap(words, [h('div.brand', { text: 'WATCHLY' }), h('div.t-hero', { text: 'Your media player' }),
        h('div.lead', { text: 'Browse trending films, series and anime, and play them from the addons and servers you choose. Watchly comes with none.', style: 'margin-bottom:26rem' }),
        tvButton('Get started', () => { step = 2; paint(); }, { icon: 'arrow-right', primary: true, first: true })]);
    } else {
      const chips = h('div.chips', null, GENRES.map(g => {
        const on = picked.indexOf(g) >= 0;
        return chip(g, on, () => { picked = on ? picked.filter(x => x !== g) : picked.concat([g]); const at = Array.prototype.indexOf.call(chips.children, document.activeElement); paint(); TV.focus(words.querySelector('.chips').children[at]); }, { icon: on ? 'check' : null });
      }));
      swap(words, [h('div.brand', { text: 'WATCHLY' }), h('div.t-hero', { text: 'What do you like?' }),
        h('div.lead', { text: 'Pick a few — your home screen leads with them. Change them any time in Settings.', style: 'margin-bottom:20rem' }), chips,
        h('div.row', { 'data-row': '1', style: 'margin-top:24rem;gap:12rem' }, [
          tvButton(picked.length ? 'Continue with ' + picked.length : 'Continue', () => { setSettings({ genres: GENRES.filter(g => picked.indexOf(g) >= 0) }); closeLayer(l); done(); }, { icon: 'arrow-right', primary: true }),
          tvButton('Skip', () => { closeLayer(l); done(); })])]);
    }
    focusFirst(l);
  }
  openLayer(l);
  paint();
}

/* ---------- What each version brings (the phone's WhatsNew.kt): once after an update, and again from Settings ---------- */
// A version with nothing here shows nothing: add its notes when it ships.
const NOTES = {
  '2.5.1': [
    ['play', 'Steadier playback', 'Leaving a film while it looks for peers no longer stops the next one from playing.'],
    ['circle-check', 'The remote', 'Every quick press of OK counts, focus stays where it was, and nothing freezes when a film ends.'],
    ['link', 'Accounts in step', 'What you watch is sent to Stremio, and Nuvio accounts with several profiles can sign in.'],
    ['users', 'Watch party', 'Guests stay in the party when an episode ends.'],
    ['lock', 'Safer profiles', 'Deleting a profile asks first, and a locked one needs its PIN to be changed.']]
};
function whatsNewDue() { return !!NOTES[KEY.VERSION] && store.get('whats-new', null) !== KEY.VERSION; }
function whatsNew() {
  const l = { page: true, onBack: close };
  function close() { store.set('whats-new', KEY.VERSION); closeLayer(l); }
  l.el = l.root = h('div.page.news', null, [h('div.t-display', { text: 'What\'s new' }), h('div.t-body.ver', { text: 'New in version ' + KEY.VERSION })]
    .concat(NOTES[KEY.VERSION].map(n => h('div.new', null, [icon(n[0], 26), h('div', null, [h('div.t-title.bold', { text: n[1] }), h('div.t-body', { text: n[2] })])])),
      tvButton('Continue', close, { icon: 'arrow-right', primary: true, first: true })));
  openLayer(l);
  focusFirst(l);
}

/* ---------- The terms, before anything else ---------- */
function agreement(done) {
  loadLegal().then(j => {
    const agreed = store.get('agreed', null);
    if (agreed === j.updated) return done();
    const inner = h('div.in');
    const el = h('div.page.agree', null, vscroll(inner));
    inner.style.padding = 'calc(var(--sy) + 30rem) calc(var(--sx) + 24rem)';
    let reading = null;
    const l = { el, root: el, page: true, onBack: () => { if (reading) { reading = null; paint(); } else TV.exit(); } };
    function paint() {
      if (reading) {
        swap(inner, [h('div.row', { style: 'gap:18rem;margin-bottom:24rem' }, [tvButton('Back', () => { reading = null; paint(); }, { icon: 'arrow-left', first: true }), h('div.t-display', { text: reading[0] })]),
          h('div.legal', null, legalText(j, reading[1]))]);
      } else {
        swap(inner, [h('div.t-display', { text: agreed ? 'Our terms have changed' : 'Before you start' }),
          h('div.lead', { text: j.summary, style: 'margin-top:14rem' }), h('div.lead', { text: j.accept, style: 'margin-top:12rem' }),
          h('div.row', { 'data-row': '1', style: 'margin-top:28rem;gap:14rem' }, [
            tvButton('I accept', () => { if (agreed && store.get('count-last', null) === null) store.set('count-last', ''); store.set('agreed', j.updated); closeLayer(l); done(); }, { icon: 'check', primary: true, first: true }),
            tvButton('Privacy policy', () => { reading = ['Privacy policy', 'privacy']; paint(); }, { icon: 'shield' }),
            tvButton('Terms and conditions', () => { reading = ['Terms and conditions', 'terms']; paint(); }, { icon: 'file-text' }),
            tvButton('Legal notice', () => { reading = ['Legal notice', 'notice']; paint(); }, { icon: 'scale' })])]);
      }
      slideTo(inner, 'y', 0);
      focusFirst(l);
    }
    openLayer(l);
    paint();
  }, () => done());
}

/* ---------- Keys ---------- */
let keyCount = 0, okAt = 0, okDown = false;
document.addEventListener('keydown', e => {
  keyCount++;
  const k = TV.keyName(e);
  const a = document.activeElement;
  if (k === 'ok') {
    // Held down it is one press: a TV that doesn't say so sends more of them with no key up between.
    const again = e.repeat || (okDown && Date.now() - okAt < 400);
    okDown = true; okAt = Date.now();
    if (again) return e.preventDefault();
  }
  if (a && a.tagName === 'INPUT') {
    // Typing: the keyboard has the keys; Enter / Done submits, and Up / Down / Back leave the box.
    if (k === 'ok' || k === 'done') { e.preventDefault(); a._submit(); TV.focus(a._wrap); return; }
    if (k === 'cancel' || (k === 'back' && e.keyCode !== 8) || k === 'up' || k === 'down') {
      e.preventDefault();
      TV.focus(a._wrap);
      const l0 = topLayer();
      if (k === 'up' || k === 'down') TV.move(l0.root || l0.el, k);
      return;
    }
    return;
  }
  const l = topLayer();
  if (!k || !l) return;
  e.preventDefault();
  if (l.onKey && l.onKey(k)) return;
  const inRail = l.rail && l.rail.contains(a);
  if (k === 'left' || k === 'right' || k === 'up' || k === 'down') {
    if (inRail) {
      if (k === 'right') leaveRail();
      else if (k === 'up' || k === 'down') TV.move(l.rail, k);
      return;
    }
    const moved = TV.move(l.root || l.el, k);
    if (!moved && k === 'left' && l.rail) enterRail();
    return;
  }
  if (k === 'ok') { if (a && (l.el.contains(a)) && a.click) a.click(); return; }
  if (k === 'back') {
    if (inRail) return leaveRail();
    if (l.onBack) l.onBack(); else closeLayer(l);
  }
});
// A mouse or a Magic Remote pointer: pointing focuses, on a real move only. The Magic Remote's pointer
// jitters, so it never takes focus off what holds it — a text box being typed in kept losing the keyboard.
// Resting on a card half off screen brings it in: the only way a pointer scrolls a row.
let pointerAt = '', restT = 0;
document.addEventListener('mousemove', e => {
  const xy = e.screenX + ',' + e.screenY;
  if (xy === pointerAt) return; // the page moved under a still pointer
  pointerAt = xy;
  const f = e.target.closest && e.target.closest('.f');
  const l = topLayer();
  if (!f || !l || !l.el.contains(f) || f.contains(document.activeElement)) return;
  try { f.focus({ preventScroll: true }); } catch (x) { f.focus(); }
  clearTimeout(restT);
  restT = setTimeout(() => { if (document.activeElement === f) TV.focus(f); }, 400);
});
document.addEventListener('keyup', e => { if (TV.keyName(e) === 'ok') okDown = false; });
// With the pointer showing, OK may come as both the key and a click: the key acted, by a click of its own (not trusted),
// so the pointer's is dropped.
document.addEventListener('click', e => { if (e.isTrusted && Date.now() - okAt < 400) { e.stopPropagation(); e.preventDefault(); } }, true);
document.addEventListener('wheel', e => {
  const l = topLayer();
  if (l) TV.move(l.root || l.el, e.deltaY > 0 ? 'down' : 'up');
});

/* ---------- Boot ---------- */
window.addEventListener('online', sendWaiting);
applyAccent();
loadLanguage().then(() => agreement(() => { dailyCount(); checkUpdate(toast); profilesScreen(enterProfile, null); }));
Remote.start();
// A TV keeps the app in the background for days: counted as it comes back too, and Home looks for what is new.
// Back from standby, the TV's home screen or another app, "Who's watching?" is asked again (App.kt): whoever has the
// remote now may not be whoever left. Not over a film on screen: that is somebody coming back to it.
document.addEventListener('visibilitychange', () => {
  if (document.hidden) return Remote.stop();
  Remote.start();
  dailyCount();
  if (!pstore.who) return;
  sendWaiting();
  checkUpdate(toast);
  lookForEpisodes();
  if (!document.body.classList.contains('playing')) askWho();
});
