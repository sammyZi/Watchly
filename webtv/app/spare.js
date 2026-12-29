// Spare.kt for the TV's page: a title's details from Watchly's own copy (party/cache.js) where this network won't have
// the service they come from. Some networks cut a connection as soon as it names TMDB, and Cinemeta refuses an IP
// address that many share. The service is always asked first; which one was out of reach is remembered, and for that
// long the copy is asked first.
// Our server gives a web page no leave to read its answers, so it is asked through the TV's own service (/plugin/fetch,
// relay.js), on LG and Samsung alike. Nothing it does may be felt: when it fails, nothing is sent to it for a while,
// and the service's own outcome stands.
'use strict';
(() => {
  // The hosts cache.js knows that this app asks. Pictures are not here: a CSS background says nothing of failing.
  const HOSTS = ['v3-cinemeta.strem.io', 'cinemeta-catalogs.strem.io', 'anime-kitsu.strem.fun', 'api.tmdb.org', 'api.tiffara.com'];
  const REFUSALS = [403, 429, 451, 502, 503];
  const MIN = 60e3, DAY = 864e5;
  // Calibration knobs: how long a host is taken for out of reach, how long our server is left alone each time running
  // it fails, and how long the service has before the copy is asked beside it.
  const WHILE = 10 * MIN, AWAY = [MIN, 5 * MIN, 25 * MIN, 60 * MIN], OFFLINE = 10e3, DIRECT = 8000;
  const plain = TV.getJSON, server = ((window.KEYS || {}).PARTY_URL || '').replace(/\/+$/, '');
  const refusing = store.get('refusing', {}); // host → { until, silent }
  let away = 0, failures = 0;

  function failed(until) {
    if (Date.now() < away) return; // the rest of a page's requests, sent before the first of them failed
    away = until || Date.now() + AWAY[Math.min(failures++, AWAY.length - 1)];
  }
  /** The copy's answer: { json } or { missing }; null when it has nothing to say. */
  function fromCopy(url) {
    if (Date.now() < away) return Promise.resolve(null);
    const ask = { url: server + '/cache/' + url.slice(8), headers: { 'x-watchly-wait': '1' } };
    return TV.service().then(base => plain(base + '/plugin/fetch', 15000, { method: 'POST', body: JSON.stringify(ask) })).then(r => {
      // This TV being offline says nothing about our server, and passes sooner.
      if (!r.status) { failed(/No such address/.test(r.statusText) ? Date.now() + OFFLINE : 0); return null; }
      const text = new TextDecoder().decode(Uint8Array.from(atob(r.bodyBase64), c => c.charCodeAt(0)));
      if (!r.headers['x-watchly-cache']) {
        // Cloudflare's error 1027: the free plan's requests are used up until midnight, UTC.
        failed(r.status >= 400 && /1027/.test(text) ? (Math.floor(Date.now() / DAY) + 1) * DAY : 0);
        return null;
      }
      failures = 0;
      if (r.status === 404) return { missing: true };
      try { return r.status === 200 ? { json: JSON.parse(text) } : null; } catch (e) { return null; } // broken off half way
    }).catch(() => { failed(); return null; });
  }
  function read(got) {
    if (got.missing) throw Object.assign(new Error('HTTP 404'), { status: 404 });
    return got.json;
  }
  /** The first time for a while; still no answer at all after that, for a day. */
  function refuse(host, silent) {
    const was = refusing[host], now = Date.now();
    if (was && now < was.until) return;
    refusing[host] = { until: now + (silent && was && was.silent ? DAY : WHILE), silent };
    store.set('refusing', refusing);
  }
  function answered(host, r) {
    if (refusing[host]) { delete refusing[host]; store.set('refusing', refusing); }
    return r;
  }

  TV.getJSON = (url, ms, opts) => {
    const host = (/^https:\/\/([^/]+)\//.exec(url) || [])[1];
    if (!server || HOSTS.indexOf(host) < 0 || (opts && opts.method && opts.method !== 'GET')) return plain(url, ms, opts);
    const direct = () => plain(url, ms, opts).then(r => answered(host, r));
    if (refusing[host] && Date.now() < refusing[host].until) return fromCopy(url).then(got => got ? read(got) : direct());
    const asked = direct();
    return Promise.race([asked, new Promise((_, no) => setTimeout(() => no(new Error('Timed out')), DIRECT))]).catch(e => {
      const silent = !e.status && !(e instanceof SyntaxError);
      if (!silent && REFUSALS.indexOf(e.status) < 0) throw e;
      return fromCopy(url).then(got => {
        if (!got) return asked;
        refuse(host, silent);
        return read(got);
      });
    });
  };
})();
