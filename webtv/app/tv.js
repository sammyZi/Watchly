// What differs between an LG TV, a Samsung TV and a desktop browser: remote keys, starting the
// torrent service, and the video player. Plain ES2017 with no ?. or ?? — Samsung 2018 sets run Chrome 56.
var TV = (function () {
  'use strict';
  var isTizen = !!window.tizen;
  var isWebOS = !!window.PalmSystem;
  var SERVICE = 'http://127.0.0.1:6987';
  var WEBOS_SERVICE = 'luna://com.watchly.tv.service';

  // ---- Remote keys ----
  var KEYS = {
    37: 'left', 38: 'up', 39: 'right', 40: 'down', 13: 'ok',
    461: 'back', 10009: 'back', 27: 'back', 8: 'back',
    415: 'play', 19: 'pause', 10252: 'playpause', 179: 'playpause', 413: 'stop', 417: 'ff', 412: 'rw',
    10233: 'next', 10232: 'prev', 176: 'next', 177: 'prev', // Samsung's, and everyone else's
    65376: 'done', 65385: 'cancel' // Samsung's on-screen keyboard
  };
  function keyName(e) { return KEYS[e.keyCode] || null; }

  if (isTizen) {
    // One by one: a name this set doesn't know fails a whole batch.
    ['MediaPlayPause', 'MediaPlay', 'MediaPause', 'MediaStop', 'MediaFastForward', 'MediaRewind', 'MediaTrackNext', 'MediaTrackPrevious'].forEach(function (k) {
      try { tizen.tvinputdevice.registerKey(k); } catch (e) { /* the remote's own keys still work */ }
    });
  }

  function exit() {
    if (api.stays) return;
    try {
      if (isTizen) tizen.application.getCurrentApplication().exit();
      else if (isWebOS) window.PalmSystem.platformBack();
      // A desktop browser: nothing to leave to.
    } catch (e) { /* nothing to leave to */ }
  }

  // ---- Network ----
  /** A service that ended is started again and asked once more: every film after said "Failed to fetch" until the app was reopened. */
  function getJSON(url, ms, opts) {
    var asked = ready;
    return ask(url, ms, opts).catch(function (e) {
      if (!asked || url.indexOf(SERVICE + '/') || !(e instanceof TypeError)) throw e; // fetch's word for no answer at all
      if (ready === asked) ready = null;
      return service().then(function () { return ask(url, ms, opts); });
    });
  }
  function ask(url, ms, opts) {
    return Promise.race([
      fetch(url, opts).then(function (r) {
        if (!r.ok) return r.json().catch(function () { return {}; }).then(function (b) { throw Object.assign(new Error(b.error || ('HTTP ' + r.status)), { status: r.status }); });
        return r.json();
      }),
      new Promise(function (_, reject) { setTimeout(function () { reject(new Error('Timed out')); }, ms || 15000); })
    ]);
  }
  function postJSON(url, body, ms) {
    return getJSON(url, ms, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
  }

  // ---- The torrent service ----
  var bridges = []; // webOS drops a call whose bridge is collected, so the keep-alive's stays here
  function luna(uri, params, cb) {
    var b = new window.PalmServiceBridge();
    b.onservicecallback = function (m) { if (cb) { try { cb(JSON.parse(m)); } catch (e) { cb({ returnValue: false }); } } };
    b.call(uri, JSON.stringify(params || {}));
    bridges.push(b);
    return b;
  }

  function launch() {
    if (isWebOS) {
      luna(WEBOS_SERVICE + '/start', {});
      luna(WEBOS_SERVICE + '/keepAlive', { subscribe: true });
    } else if (isTizen) {
      var id = tizen.application.getCurrentApplication().appInfo.packageId + '.Torrent';
      var tryOp = function (op, next) {
        try {
          tizen.application.launchAppControl(new tizen.ApplicationControl(op), id, null, function () { if (next) next(); });
        } catch (e) { if (next) next(); }
      };
      var asked = function () { tryOp('http://tizen.org/appcontrol/operation/default', function () { tryOp('http://tizen.org/appcontrol/operation/service'); }); };
      // Tizen 9 and 10 answer that with success and start nothing: there it is the Service class of the TV's own wrt:service
      // module, which only a module script can reach. start() may never answer, so what tells is /status, as below.
      var version = 0;
      try { version = parseInt(tizen.systeminfo.getCapability('http://tizen.org/feature/platform.version'), 10); } catch (e) { /* an old set */ }
      if (!(version >= 9)) return asked();
      window.startWatchlyService = function (Service) {
        try { new Service(id).start().catch(asked); } catch (e) { asked(); }
      };
      var s = document.createElement('script');
      s.type = 'module';
      s.text = "import { Service } from 'wrt:service'; startWatchlyService(Service);";
      s.onerror = asked;
      document.head.appendChild(s);
    }
    // A browser: `npm run service` on the same PC.
  }

  /** A video in the TV's own YouTube app; rejects when there is none. */
  function youtube(id) {
    return new Promise(function (ok, no) {
      if (isWebOS) return luna('luna://com.webos.applicationManager/launch', { id: 'youtube.leanback.v4', params: { contentTarget: 'https://www.youtube.com/tv?v=' + id } }, function (r) { if (r.returnValue) ok(); else no(); });
      if (!isTizen) return window.open('https://www.youtube.com/watch?v=' + id, '_blank') ? ok() : no();
      var app = function (op, uri, who, data, fail) {
        try { tizen.application.launchAppControl(new tizen.ApplicationControl('http://tizen.org/appcontrol/operation/' + op, uri, null, null, data), who, ok, fail); } catch (e) { fail(); }
      };
      // Samsung's number for YouTube; without it, the TV's browser.
      app('default', null, '111299001912', [new tizen.ApplicationControlData('PAYLOAD', ['v=' + id])], function () { app('view', 'https://www.youtube.com/watch?v=' + id, null, [], no); });
    });
  }

  /** Resolves once the service answers; rejects with what to tell the viewer after ~15 s. */
  var ready = null;
  function service() {
    if (ready) return ready;
    launch();
    ready = new Promise(function (resolve, reject) {
      var tries = 0;
      (function poll() {
        ask(SERVICE + '/status', 2000).then(function () { resolve(SERVICE); }, function () {
          if (++tries < 15) return setTimeout(poll, 1000);
          ready = null;
          reject(new Error(isTizen || isWebOS
            ? 'Torrent streaming did not start on this TV (Samsung needs a 2019 or later set).'
            : 'Torrent service not running: start it with `npm run service`.'));
        });
      })();
    });
    return ready;
  }
  window.addEventListener('pagehide', function () {
    try { navigator.sendBeacon(SERVICE + '/stop'); } catch (e) { /* the service is gone already */ }
  });

  document.addEventListener('visibilitychange', function () { document.body.classList.toggle('away', document.hidden); });

  // ---- Players: one interface, AVPlay on Samsung and <video> everywhere else ----
  // on(fn) gets fn('ready'|'buffering'|'playing'|'ended'|'error', detail).

  function html5Player() {
    var v = document.getElementById('video');
    var emit = function () {};
    v.addEventListener('waiting', function () { emit('buffering', true); });
    v.addEventListener('playing', function () { emit('buffering', false); emit('playing'); });
    // A jump that lands sends canplay, not always playing: the spinner went on turning over a film that played.
    var lastT = -1;
    v.addEventListener('canplay', function () { emit('buffering', false); });
    v.addEventListener('timeupdate', function () { if (!v.paused && v.currentTime !== lastT) emit('buffering', false); lastT = v.currentTime; });
    var first = null; // what the file being opened does with its first metadata: the one before it may never have got there
    var staged = false; // an address given ahead of its load (LG, below): what comes of it doesn't count yet
    v.addEventListener('loadedmetadata', function () { if (staged) return; var f = first; first = null; if (f) f(); emit('ready'); });
    v.addEventListener('ended', function () { emit('ended'); });
    v.addEventListener('error', function () {
      if (staged || !v.getAttribute('src')) return;
      var code = v.error ? v.error.code : 0;
      emit('error', code === 4 ? 'This TV cannot play this file’s format' : 'Playback failed (' + code + ')');
    });
    return {
      on: function (fn) { emit = fn; },
      // hold(go): once the file is open and at its spot, the caller says when to play. Play is asked for at once all the
      // same — some sets open nothing before it — and paused as the file opens, so nothing shows until then.
      load: function (url, start, hold) {
        first = function () {
          if (start > 0) v.currentTime = start;
          if (hold) { v.pause(); hold(function () { var q = v.play(); if (q && q.catch) q.catch(function () {}); }); }
        };
        v.style.display = 'block';
        staged = isWebOS && url.indexOf('/audio-transcode/') >= 0;
        v.src = url;
        var play = function () {
          var p = v.play();
          if (p && p.catch) p.catch(function () { /* autoplay refused: the viewer presses OK */ });
        };
        if (!staged) return play();
        // A film with its sound converted: webOS 6 opens it only step by step — its address, then LG's own number for
        // the player, then load, then play.
        var tries = 0;
        (function wait() {
          if (v.getAttribute('src') !== url) return;
          if (!v.mediaId && ++tries < 5) return setTimeout(wait, 300);
          staged = false;
          try { v.load(); } catch (e) { /* play says what is wrong */ }
          play();
        })();
      },
      play: function () { var p = v.play(); if (p && p.catch) p.catch(function () {}); },
      pause: function () { v.pause(); },
      paused: function () { return v.paused; },
      time: function () { return v.currentTime || 0; },
      duration: function () { return isFinite(v.duration) ? v.duration : 0; },
      seek: function (s) { v.currentTime = Math.max(0, s); },
      stop: function () { first = null; v.pause(); v.removeAttribute('src'); v.load(); v.style.display = 'none'; },
      audioTracks: function () {
        var t = v.audioTracks, out = [];
        if (!t) return out;
        for (var i = 0; i < t.length; i++) out.push({ id: i, label: t[i].label || t[i].language || 'Track ' + (i + 1), on: t[i].enabled });
        return out;
      },
      setAudio: function (id) { var t = v.audioTracks; for (var i = 0; t && i < t.length; i++) t[i].enabled = i === id; }
    };
  }

  function avPlayer() {
    var av = window.webapis.avplay;
    var emit = function () {};
    var obj = document.createElement('object');
    obj.type = 'application/avplayer';
    obj.id = 'avplay';
    document.body.insertBefore(obj, document.body.firstChild);
    // The picture lies behind the page, seen through this object: nothing over it or around it may be painted (style.css).
    document.documentElement.style.background = 'transparent';
    // While a file opens or a jump is on its way AVPlay takes no other call: one made then can hold the whole app still.
    // What is asked meanwhile gets what was last known, and what is to be done waits its turn (whenFree).
    var turn = 0, isOpen = false, busy = null, later = [], known = { t: 0, d: 0, state: 'NONE', at: 0 };
    function begin() { return busy = {}; }
    function free(mine) {
      if (busy !== mine) return;
      busy = null;
      known.at = 0;
      while (!busy && later.length) later.shift()();
    }
    function whenFree(fn) {
      if (!isOpen) return;
      var go = function () { try { fn(av); } catch (e) { /* not in this state, or this set hasn't it */ } known.at = 0; };
      if (busy) later.push(go); else go();
    }
    // Each question goes to the TV and back, and the player asks a dozen a tick: they are put together, five times a second.
    function look() {
      if (!isOpen || busy || Date.now() - known.at < 200) return known;
      known.at = Date.now();
      try { known.state = av.getState(); known.t = av.getCurrentTime() / 1000; known.d = av.getDuration() / 1000; } catch (e) { /* as it was */ }
      return known;
    }
    function shut() {
      turn++;
      later = [];
      busy = null;
      known = { t: 0, d: 0, state: 'NONE', at: 0 };
      if (!isOpen) return;
      isOpen = false;
      // One still opening is only closed: there is nothing to stop yet.
      try { if (av.getState() !== 'IDLE') av.stop(); } catch (e) { /* closed all the same */ }
      try { av.close(); } catch (e) { /* closed already */ }
    }
    document.addEventListener('visibilitychange', function () {
      var hidden = document.hidden;
      whenFree(function () { if (hidden) av.suspend(); else av.restore(); });
    });
    // A jump asked for and not landed yet: until it lands the TV still tells the old spot, and Back pressed right after
    // a jump kept that one.
    var sought = null;
    // Set while the sound is being converted (sound.js): before(s, go) makes ready what a jump to s needs, then go(after).
    // The film stands still until the jump lands; resume: whether it goes on by itself then.
    var before = null, resume = null;
    function jump(s, then) {
      var my = turn;
      var go = function (after) {
        whenFree(function () {
          var mine = begin(), over = false;
          var end = function () {
            if (over) return;
            over = true;
            clearTimeout(late);
            if (after) after();
            if (my !== turn) return;
            free(mine);
            then();
          };
          var late = setTimeout(end, 30000); // should the TV never say it landed
          try { av.seekTo(Math.floor(s * 1000), end, end); } catch (e) { end(); }
        });
      };
      if (before) before(s, go); else go();
    }
    return {
      on: function (fn) { emit = fn; },
      beforeSeek: function (fn) { before = fn; },
      load: function (url, start, hold) {
        sought = null;
        resume = null;
        shut();
        var my = turn;
        obj.style.display = 'block';
        try {
          av.open(url);
          isOpen = true;
          av.setListener({
            onbufferingstart: function () { emit('buffering', true); },
            onbufferingcomplete: function () { emit('buffering', false); },
            onstreamcompleted: function () { emit('ended'); },
            onerror: function (e) { if (my === turn) emit('error', 'Playback failed (' + e + ')'); },
            oncurrentplaytime: function () {},
            // The file's own subtitles, shown by the app: AVPlay hands over each line as it comes up.
            onsubtitlechange: function (duration, text) { emit('subtitle', { text: String(text || ''), duration: Number(duration) || 0 }); },
            onevent: function () {}
          });
          av.setDisplayMethod('PLAYER_DISPLAY_MODE_LETTER_BOX');
          av.setDisplayRect(0, 0, 1920, 1080); // after the method, which on some sets puts it back
          var opening = begin();
          var ready = function () {
            if (my !== turn || busy !== opening) return;
            free(opening);
            var go = function () { if (my !== turn) return; av.play(); known.at = 0; emit('ready'); emit('playing'); };
            var open = function () { if (hold) hold(go); else go(); };
            if (start > 0) jump(start, open); else open();
          };
          av.prepareAsync(ready, function (e) { if (my === turn) emit('error', 'This TV cannot play this file (' + e + ')'); });
          // Some Tizen 6 sets get the file ready and never say so.
          (function asked() {
            setTimeout(function () {
              if (my !== turn || busy !== opening) return;
              var is = '';
              try { is = av.getState(); } catch (e) { /* asked again */ }
              if (is === 'READY') ready(); else asked();
            }, 500);
          })();
        } catch (e) {
          emit('error', 'Playback failed (' + (e.name || e) + ')');
        }
      },
      whenFree: whenFree,
      play: function () { if (resume != null) { resume = true; return; } whenFree(function () { av.play(); }); if (busy) known.state = 'PLAYING'; },
      pause: function () { if (resume != null) { resume = false; return; } whenFree(function () { av.pause(); }); if (busy) known.state = 'PAUSED'; },
      paused: function () { return resume != null ? !resume : look().state !== 'PLAYING'; },
      time: function () { return sought ? sought.to : look().t; },
      duration: function () { return look().d; },
      seek: function (s) {
        s = Math.max(0, s);
        var mine = sought = { to: s };
        // Pressed again and again, only the last one is still to be made once the first has landed.
        if (!before) return whenFree(function () { if (sought === mine) jump(s, function () { if (sought === mine) sought = null; }); });
        if (resume == null) resume = look().state === 'PLAYING';
        whenFree(function () { av.pause(); });
        emit('buffering', true);
        jump(s, function () {
          if (sought !== mine) return; // another jump since
          var on = resume;
          sought = null;
          resume = null;
          if (on) whenFree(function () { av.play(); });
          emit('buffering', false);
        });
      },
      stop: function () { sought = null; resume = null; shut(); obj.style.display = 'none'; },
      audioTracks: function () {
        var out = [];
        if (busy) return out;
        try {
          var cur = -1;
          av.getCurrentStreamInfo().forEach(function (s) { if (s.type === 'AUDIO') cur = s.index; });
          av.getTotalTrackInfo().forEach(function (t) {
            if (t.type !== 'AUDIO') return;
            var x = {};
            try { x = JSON.parse(t.extra_info); } catch (e) {}
            out.push({ id: t.index, label: (x.language || 'Track ' + (out.length + 1)) + (x.channels ? ' · ' + x.channels + 'ch' : ''), rate: Number(x.sample_rate) || 0, on: t.index === cur });
          });
        } catch (e) { /* not ready yet */ }
        return out;
      },
      setAudio: function (id) { whenFree(function () { av.setSelectTrack('AUDIO', id); }); },
      textTracks: function () {
        var out = [];
        if (busy) return out;
        try {
          av.getTotalTrackInfo().forEach(function (t) {
            if (t.type !== 'TEXT') return;
            var x = {};
            try { x = JSON.parse(t.extra_info); } catch (e) {}
            out.push({ id: t.index, lang: x.track_lang || '' });
          });
        } catch (e) { /* not ready yet */ }
        return out;
      },
      // -1: none.
      setText: function (id) {
        whenFree(function () {
          if (id < 0) av.setSilentSubtitle(true);
          else { av.setSelectTrack('TEXT', id); av.setSilentSubtitle(false); }
        });
      }
    };
  }

  var player = null;
  function getPlayer() {
    if (!player) player = isTizen && window.webapis && window.webapis.avplay ? avPlayer() : html5Player();
    return player;
  }

  // ---- Samsung's webapis.js comes from the TV itself, before the player is first needed ----
  var webapisLoaded = new Promise(function (resolve) {
    if (!isTizen) return resolve();
    var s = document.createElement('script');
    s.src = '$WEBAPIS/webapis/webapis.js';
    s.onload = s.onerror = function () { resolve(); };
    document.head.appendChild(s);
  });

  // ---- The sound this TV can't play, for sound.js: { no: [its names], convert: whether the converter runs here } ----
  // LG: none has TrueHD; DTS came back on a few and left again, so the set is asked (webOS 4, by its Chrome 53, has it).
  // webOS 6 (Chrome 79) refuses a whole .mkv for a FLAC or Opus track. Samsung: neither DTS nor TrueHD since 2018.
  var hears = null;
  function sound() {
    if (hears) return hears;
    var chrome = Number((/Chrome\/(\d+)/.exec(navigator.userAgent) || [])[1]) || 0;
    var no = ['DTS', 'Dolby TrueHD'].concat(isWebOS && chrome === 79 ? ['FLAC', 'Opus'] : []);
    var tv = function (has) { return { no: no.filter(function (n) { return has.indexOf(n) < 0; }), convert: typeof WebAssembly === 'object' && typeof Worker === 'function' }; };
    if (!isWebOS || chrome < 68) return hears = Promise.resolve(tv(isWebOS ? ['DTS'] : []));
    return hears = new Promise(function (resolve) {
      setTimeout(function () { resolve(tv([])); }, 1800);
      luna('luna://com.webos.service.config/getConfigs', { configNames: ['tv.model.edidType'] }, function (r) {
        var says = String((r && r.configs && r.configs['tv.model.edidType']) || '').toLowerCase();
        resolve(tv([says.indexOf('dts') >= 0 ? 'DTS' : '', says.indexOf('truehd') >= 0 ? 'Dolby TrueHD' : '']));
      });
    });
  }

  // ---- For a phone used as the remote (remote.js) ----
  /** What to call this TV on a phone: "LG 43UR75006LC". */
  function model() {
    return new Promise(function (ok) {
      var say = function (m) { ok((isTizen ? 'Samsung' : isWebOS ? 'LG' : 'Watchly') + ' ' + (m || 'TV')); };
      setTimeout(say, 2000);
      try {
        if (isWebOS) luna('luna://com.webos.service.tv.systemproperty/getSystemInfo', { keys: ['modelName'] }, function (r) { say(r && r.modelName); });
        else if (isTizen) tizen.systeminfo.getPropertyValue('BUILD', function (b) { say(b && b.model); }, function () { say(); });
        else say();
      } catch (e) { say(); }
    });
  }
  function hasVolume() { return isWebOS || !!(isTizen && tizen.tvaudiocontrol); }
  var muted = false;
  /** One step up (1) or down (-1); 0: the sound off, or on again. */
  function volume(by) {
    try {
      if (isWebOS) {
        // LG tells no app whether the sound is off: known only from what was asked for here, and a step up brings it back.
        muted = !by && !muted;
        luna('luna://com.webos.audio/' + (by > 0 ? 'volumeUp' : by < 0 ? 'volumeDown' : 'setMuted'), by ? {} : { muted: muted });
      } else if (isTizen) {
        var a = tizen.tvaudiocontrol;
        if (by > 0) a.setVolumeUp(); else if (by < 0) a.setVolumeDown(); else a.setMute(!a.isMute());
      }
    } catch (e) { /* this set lets no app */ }
  }
  /** The screen saver kept away, on Samsung; LG has no way to ask. */
  function awake(on) {
    webapisLoaded.then(function () {
      try { var c = window.webapis.appcommon, s = c.AppCommonScreenSaverState; c.setScreenSaver(on ? s.SCREEN_SAVER_OFF : s.SCREEN_SAVER_ON); } catch (e) { /* not a Samsung */ }
    });
  }

  // ---- Spatial navigation: arrows move to the nearest .f element that way ----
  function visible(el) { return el.getClientRects().length > 0; }

  function firstIn(el) {
    var f = el.querySelectorAll('.f');
    for (var i = 0; i < f.length; i++) if (visible(f[i])) return f[i];
    return null;
  }

  // Measuring every card on the page was four fifths of a key press. A row of cards (.track) is walked by its order,
  // and from above or below it counts as one thing: only what isn't in a row is measured by itself.
  function move(root, dir) {
    var cur = document.activeElement;
    if (!cur || !root.contains(cur) || !cur.classList.contains('f')) { var f0 = firstIn(root); focus(f0); return !!f0; }
    var mine = cur.closest('.track'), along = dir === 'right' || dir === 'left';
    if (mine && along) {
      var cell = cur;
      while (cell.parentNode.parentNode !== mine) cell = cell.parentNode;
      while ((cell = dir === 'right' ? cell.nextElementSibling : cell.previousElementSibling)) {
        var hit = cell.classList.contains('f') ? (visible(cell) ? cell : null) : firstIn(cell);
        if (hit) { focus(hit); return true; }
      }
      return false;
    }
    var all = Array.prototype.filter.call(root.querySelectorAll('.f'), function (el) { return along || !el.closest('.track'); });
    if (!along) all = all.concat(Array.prototype.filter.call(root.querySelectorAll('.track'), function (t) { return t !== mine && t.querySelector('.f'); }));
    all = all.filter(visible);
    var r = cur.getBoundingClientRect();
    var best = null, bestScore = Infinity;
    all.forEach(function (el) {
      if (el === cur) return;
      var b = el.getBoundingClientRect();
      var primary, off;
      var cx = (r.left + r.right) / 2, cy = (r.top + r.bottom) / 2;
      // Only what lies wholly past this one's middle counts as that way: a neighbour a fraction of a
      // pixel taller must not pass for the row above.
      if (dir === 'right' || dir === 'left') {
        // As Android's FocusFinder: it must also start past this one's edge — a chip above whose left edge
        // lines up with this card's is not "to the left".
        if (dir === 'right' ? b.left < cx || b.right <= r.right + 1 : b.right > cx || b.left >= r.left - 1) return;
        primary = dir === 'right' ? b.left - r.right : r.left - b.right;
        off = Math.max(r.top, b.top) > Math.min(r.bottom, b.bottom) ? Math.abs((b.top + b.bottom) / 2 - cy) : 0;
      } else {
        if (dir === 'down' ? b.top < cy || b.bottom <= r.bottom + 1 : b.bottom > cy || b.top >= r.top - 1) return;
        primary = dir === 'down' ? b.top - r.bottom : r.top - b.bottom;
        off = el.classList.contains('track') ? Math.max(0, b.left - cx, cx - b.right) : Math.abs((b.left + b.right) / 2 - cx);
        // A row this lies over or under is straight ahead, wherever its buttons are: On and Off are at a page's far edge.
        var line = el.closest('[data-row]'), box = line && !line.contains(cur) && line.getBoundingClientRect();
        if (box && box.left <= cx && box.right >= cx) off = 0;
      }
      var score = Math.max(0, primary) * 2 + off;
      if (score < bestScore) { bestScore = score; best = el; }
    });
    if (!best) return false;
    // Coming into a row from above or below: back to where the row was left, else its first item.
    var row = best.closest('[data-row]');
    if (row && !row.contains(cur) && (dir === 'up' || dir === 'down')) {
      best = row._last && row.contains(row._last) && visible(row._last) ? row._last : row.querySelector('.f') || best;
    }
    if (best.classList.contains('track')) best = firstIn(best) || cur;
    focus(best);
    return true;
  }

  // Pages scroll by transforms (see app's reveal), never by the browser: a focus that scrolled an
  // overflow box itself (Chrome 56 has no preventScroll) is put back. Asking each box lays the page out, so not elsewhere.
  var keepsStill = false;
  try { document.createElement('div').focus({ get preventScroll() { keepsStill = true; return true; } }); } catch (e) { /* put back, then */ }
  function focus(el) {
    if (!el) return;
    try { el.focus({ preventScroll: true }); } catch (e) { el.focus(); }
    if (!keepsStill) for (var p = el.parentElement; p; p = p.parentElement) { if (p.scrollTop) p.scrollTop = 0; if (p.scrollLeft) p.scrollLeft = 0; }
    var row = el.closest('[data-row]');
    if (row) row._last = el;
    if (api.reveal) api.reveal(el);
  }

  var api = {
    platform: isTizen ? 'tizen' : isWebOS ? 'webos' : 'browser',
    keyName: keyName,
    exit: exit,
    getJSON: getJSON,
    postJSON: postJSON,
    service: service,
    youtube: youtube,
    player: function () { return webapisLoaded.then(getPlayer); },
    /** fn(avplay) once Samsung's player can take it; nothing on another TV. */
    avplay: function (fn) { if (player && player.whenFree) player.whenFree(fn); },
    sound: sound,
    model: model,
    hasVolume: hasVolume,
    volume: volume,
    awake: awake,
    stays: false, // Back never leaves the app
    move: move,
    focus: focus,
    reveal: null
  };
  return api;
})();
