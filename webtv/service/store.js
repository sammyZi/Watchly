// A film's pieces as files of their own, so the ones played can go again: torrent-stream's one big file can't
// shrink, and a TV has a gigabyte or so to spare (an LG: 1.2 GB, its /tmp is RAM) where a 4K film is fifteen.
// An abstract-chunk-store, as torrent-stream's `storage` option takes, with forget(), have() and used() besides.
'use strict';
var fs = require('fs');
var path = require('path');
var mkdirp = require('mkdirp');
var rimraf = require('rimraf');

function noop() {}

/** The pieces already in `dir`, from last time: torrent-stream's `have`. */
function pieces(dir) {
  try { return fs.readdirSync(dir).filter(function (n) { return /^\d+$/.test(n); }).map(Number); } catch (e) { return []; }
}

module.exports = function (dir) {
  return function (chunkLength) {
    mkdirp.sync(dir);
    var sizes = {}, used = 0;
    pieces(dir).forEach(function (i) {
      try { sizes[i] = fs.statSync(path.join(dir, String(i))).size; used += sizes[i]; } catch (e) { /* gone meanwhile */ }
    });
    var file = function (i) { return path.join(dir, String(i)); };
    return {
      chunkLength: chunkLength,
      put: function (i, buf, cb) {
        fs.writeFile(file(i), buf, function (err) {
          if (!err) { used += buf.length - (sizes[i] || 0); sizes[i] = buf.length; }
          (cb || noop)(err);
        });
      },
      get: function (i, opts, cb) {
        if (typeof opts === 'function') { cb = opts; opts = null; }
        fs.readFile(file(i), function (err, buf) {
          if (err) return cb(err);
          var from = (opts && opts.offset) || 0;
          cb(null, opts ? buf.slice(from, opts.length ? from + opts.length : buf.length) : buf);
        });
      },
      close: function (cb) { process.nextTick(cb || noop); },
      destroy: function (cb) { sizes = {}; used = 0; rimraf(dir, cb || noop); },
      forget: function (i) {
        if (!(i in sizes)) return;
        used -= sizes[i];
        delete sizes[i];
        fs.unlink(file(i), noop);
      },
      have: function () { return Object.keys(sizes).map(Number); },
      used: function () { return used; }
    };
  };
};
module.exports.pieces = pieces;
