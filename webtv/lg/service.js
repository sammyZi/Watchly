// LG: a webOS JS service. The app calls `start`, then holds a `keepAlive` subscription while it is open;
// webOS stops idle services, so an activity keeps this one up until the last subscriber goes.
'use strict';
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
