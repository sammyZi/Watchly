// Samsung: a Tizen web service the app launches by id; it runs server.js on Node (4.4 on Tizen 5.5).
'use strict';
// Node 4.4 has no Buffer.alloc, and its Buffer.from is Uint8Array's, which returns the wrong thing.
if (!Buffer.alloc) {
  Buffer.alloc = function (n, fill) { var b = new Buffer(n); b.fill(fill || 0); return b; };
  Buffer.allocUnsafe = function (n) { return new Buffer(n); };
}
if (!Buffer.from || Buffer.from === Uint8Array.from) Buffer.from = function (a, b, c) { return new Buffer(a, b, c); };
// A piece of a Buffer is a Buffer from Node 6; before, a bare Uint8Array the sound converter can't read numbers from.
if (!Buffer.isBuffer(new Buffer(2).subarray(1))) {
  Buffer.prototype.subarray = function (from, to) {
    var b = Uint8Array.prototype.subarray.call(this, from, to === undefined ? this.length : to);
    Object.setPrototypeOf(b, Buffer.prototype);
    return b;
  };
}

// Where a film's pieces go. With no folder given they went to the temporary one, which on a TV may well be its memory,
// and with no limit the whole film did: nothing a TV has room for. Now the app's own folder on the TV's storage (beside
// res/wgt/service, where this runs) and a rolling 400 MB of them; in memory, should that be all there is, 128.
var fs = require('fs');
var path = require('path');
var tmp = require('os').tmpdir();
function writable(dir) {
  try {
    if (!fs.existsSync(dir)) fs.mkdirSync(dir);
    fs.writeFileSync(path.join(dir, 'try'), 'x');
    fs.unlinkSync(path.join(dir, 'try'));
    return true;
  } catch (e) { return false; }
}
/** Whether `dir` is on a file system held in memory: the longest mount it lies under. Not known: it is. */
function inMemory(dir) {
  try {
    var best = ['', 'tmpfs'];
    fs.readFileSync('/proc/mounts', 'utf8').split('\n').forEach(function (l) {
      var m = l.split(' ');
      if (m[1] && (dir + '/').indexOf(m[1].replace(/\/?$/, '/')) === 0 && m[1].length >= best[0].length) best = [m[1], m[2]];
    });
    return /^(tmpfs|ramfs)$/.test(best[1]);
  } catch (e) { return true; }
}
if (!process.env.WATCHLY_CACHE) (function () {
  var own = [path.join(__dirname, '../../../data/watchly'), process.env.HOME && path.join(process.env.HOME, 'watchly')]
    .filter(function (d) { return d && writable(d) && !inMemory(fs.realpathSync(d)); })[0];
  process.env.WATCHLY_CACHE = own || path.join(tmp, 'watchly-torrents');
  process.env.WATCHLY_BUDGET_MB = process.env.WATCHLY_BUDGET_MB || (own ? '400' : '128');
  if (own) require('rimraf')(path.join(tmp, 'watchly-torrents'), function () {}); // an older version's
  else process.env.WATCHLY_FIXED = '1'; // in memory: 128 MB, whatever is picked in Settings
  console.log('[watchly] films in ' + process.env.WATCHLY_CACHE + ', ' + process.env.WATCHLY_BUDGET_MB + ' MB');
})();

var server = require('../service/server'); // the torrent service both TVs share

function start() {
  server.start(function (err) { if (err) console.error('[watchly] torrent service did not start', err); });
}

module.exports.onStart = start;
module.exports.onRequest = start;
module.exports.onExit = function () { server.stop(null, true); }; // its film's pieces stay for next time
