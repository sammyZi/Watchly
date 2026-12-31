// Which episode a file or a release says it is, and which file of a torrent to play (Search.kt's parseEpisode to
// pickEpisodeFile). The torrent service picks by it too: ES5, as Samsung's Tizen 5.5 runs that on Node 4, and with no
// lookbehind, which neither has.
'use strict';
var PICK = (function () {
  var VIDEO = /\.(mkv|mp4|m4v|avi|mov|webm|ts|m2ts|wmv|flv|mpg|mpeg)$/i;
  // Sample, trailer and extras sit beside the film in a lot of releases.
  var JUNK = /\b(sample|trailer|extras?|featurette|behind[. _-]?the[. _-]?scenes)\b/i;
  var ASK = -2; // pick's word for: several videos, and none says it is the episode

  // "Show.S01E02v2.mkv", "Show.1x02.mkv" → { season, episode }; null when the name says none.
  function parseEpisode(name) {
    var m = /\bs(\d{1,2})[ ._-]*e(\d{1,4})(?:v\d)?\b/i.exec(name) || /\b(\d{1,2})x(\d{1,2})\b/i.exec(name);
    return m ? { season: Number(m[1]), episode: Number(m[2]) } : null;
  }
  // The number of a release that names no season, as anime is released: "Show - 1071 (1080p)", "Show E1071", "Show S2 [29]",
  // "Show_588_[720p]". Mostly counted straight through the show.
  function parseAbsolute(name) {
    if (parseEpisode(name)) return null;
    var m = /(?:^|[\s_\])])-[\s_]*(\d{1,4})(?:v\d)?(?=[\s_.\[(]|$)/i.exec(name) || /\b(?:episode|ep|e)[ ._-]?(\d{1,4})(?:v\d)?\b/i.exec(name) || /(?:^|[\s_])\[(\d{1,4})(?:v\d)?]/.exec(name);
    var bare = /[\s_](\d{2,4})(?:v\d)?[\s_]*(?=[\[(]|$)/gi;
    while (!m && (m = bare.exec(name)) && /season[\s_]{0,3}$/i.test(name.slice(0, m.index))) { bare.lastIndex = m.index + 1; m = null; } // not "Season 12 [1080p]"
    var n = m ? Number(m[1]) : 0;
    return n >= 1 && n <= 1899 ? n : null;
  }
  function each(re, s, f) { var m; while ((m = re.exec(s))) f(m); }
  // The seasons a name claims: ranges ("S01-S03"), and with none of those the single ones.
  function seasonsIn(name) {
    var out = [], put = function (n) { if (out.indexOf(n) < 0) out.push(n); };
    [/\bs(\d{1,2})\s*[-–]\s*s?(\d{1,2})\b/gi, /\bseasons?[ ._-]*(\d{1,2})\s*[-–]\s*s?(\d{1,2})\b/gi].forEach(function (re) {
      each(re, name, function (m) { for (var i = Math.min(m[1], m[2]); i <= Math.max(m[1], m[2]); i++) put(i); });
    });
    if (!out.length) [/\bs(\d{1,2})(?=e\d{1,4}(?:v\d)?\b|\b)/gi, /\bseasons?[ ._-]*(\d{1,2})\b/gi].forEach(function (re) { each(re, name, function (m) { put(Number(m[1])); }); });
    return out;
  }
  // Is it this episode ([absolute], counted through the show)? [folder] is where its season may be said instead. A season
  // decides: "Season 2 - 05" is the fifth of season 2, "S2 [29]" the 29th of the show.
  function namesEpisode(name, season, episode, absolute, folder) {
    var ep = parseEpisode(name), n = parseAbsolute(name);
    if (ep) return (ep.season === season && ep.episode === episode) || (ep.season === 1 && ep.episode === absolute);
    if (n == null) return false;
    var said = seasonsIn(folder + ' ' + name);
    return said.length ? said.indexOf(season) >= 0 && (n === episode || n === absolute) : n === (absolute || episode);
  }
  // The file to play of [{ name, path, length }], by its place: -1 when none is a video, ASK when only the viewer can say.
  // [idx] is the addon's own, which wins unless another file is this very S/E by name and that one isn't.
  function pick(files, idx, season, episode, absolute) {
    var all = files.map(function (f, i) {
      var path = String(f.path || f.name), name = path.split(/[\\/]/).pop();
      return { i: i, name: name, path: path, folder: path.slice(0, -name.length), length: f.length };
    }).filter(function (v) { return VIDEO.test(v.name); });
    var films = all.filter(function (v) { return !JUNK.test(v.name); }), videos = films.length ? films : all;
    var biggest = function (l) { return l.reduce(function (a, b) { return b.length > a.length ? b : a; }); };
    var own = all.filter(function (v) { return v.i === idx; })[0];
    if (!all.length) return -1;
    if (!episode) return (own || biggest(videos)).i;
    var match = videos.filter(function (v) { return namesEpisode(v.name, season, episode, absolute, v.folder); });
    // A pack of one season, numbered from 1 with no season said anywhere: "- 05" is the fifth.
    if (!match.length && videos.every(function (v) { return !seasonsIn(v.path).length; })) match = videos.filter(function (v) { return parseAbsolute(v.name) === episode; });
    var best = match.length ? biggest(match) : null;
    var exact = function (v) { var ep = parseEpisode(v.name); return !!ep && ep.season === season && ep.episode === episode; };
    if (own) return best && exact(best) && !exact(own) ? best.i : own.i;
    return best ? best.i : videos.length > 1 ? ASK : videos[0].i;
  }
  return { VIDEO: VIDEO, ASK: ASK, parseEpisode: parseEpisode, parseAbsolute: parseAbsolute, seasonsIn: seasonsIn, pick: pick };
})();
if (typeof module !== 'undefined') module.exports = PICK;
