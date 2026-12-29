// LG: a webOS JS service. The app calls `start`, then holds a `keepAlive` subscription while it is open;
// webOS stops idle services, so an activity keeps this one up until the last subscriber goes.
'use strict';
var fs = require('fs');
// An LG's /tmp is RAM: a film's pieces there ran a 1.3 GB set out of memory, again and again. They go to the
// built-in storage (1.2 GB free on that set), a rolling 600 MB of them; what an older version left in /tmp goes.
if (!['/media/internal/watchly', '/media/developer/temp/watchly'].some(function (dir) {
  try { if (!fs.existsSync(dir)) fs.mkdirSync(dir); fs.accessSync(dir, fs.W_OK); } catch (e) { return false; }
  process.env.WATCHLY_CACHE = process.env.WATCHLY_CACHE || dir;
  return true;
})) process.env.WATCHLY_FIXED = '1'; // in memory after all: no more of a film there than that, whatever is picked in Settings
process.env.WATCHLY_BUDGET_MB = process.env.WATCHLY_BUDGET_MB || '600';
require('rimraf')('/tmp/watchly-torrents', function () {});
var Service = require('webos-service'); // the TV's own module
var server = require('../service/server'); // the torrent service both TVs share

var service = new Service('com.watchly.tv.service');
var holders = {};
var activity = null;

service.register('start', function (message) {
  server.start(function (err, port) {
    message.respond(err ? { returnValue: false, errorText: String(err.message || err) } : { returnValue: true, port: port });
  });
});

service.register(
  'keepAlive',
  function (message) {
    holders[message.uniqueToken] = true;
    if (!activity) {
      service.activityManager.create('watchly-stream', function (a) { activity = a; });
    }
    message.respond({ returnValue: true, subscribed: !!message.isSubscription });
  },
  function (message) {
    delete holders[message.uniqueToken];
    if (Object.keys(holders).length) return;
    server.stop(null, true); // the app closed: its film's pieces stay for next time
    if (activity) service.activityManager.complete(activity);
    activity = null;
  }
);
