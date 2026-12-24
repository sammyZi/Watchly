// node service/upnp.test.js — the peer port is opened on the router, for good where it knows no other way, and closed again.
'use strict';
var assert = require('assert'), http = require('http'), upnp = require('./upnp');
var asked = [];
var router = http.createServer(function (q, r) {
  var b = ''; q.on('data', function (d) { b += d; }); q.on('end', function () {
    if (q.url === '/d.xml') return r.end('<root><service><serviceType>urn:schemas-upnp-org:service:WANIPConnection:1</serviceType><controlURL>/ctl</controlURL></service></root>');
    var a = /#(\w+)/.exec(q.headers.soapaction)[1], f = function (n) { return (new RegExp('<' + n + '>([^<]*)').exec(b) || [])[1]; };
    asked.push([a, f('NewExternalPort'), f('NewInternalClient'), f('NewLeaseDuration')].join(' '));
    if (f('NewLeaseDuration') === '3600') { r.statusCode = 500; return r.end('<errorCode>725</errorCode>'); }
    r.end('ok');
  });
}).listen(0, '127.0.0.1', function () {
  var close = upnp(6881, function (cb) { cb('http://127.0.0.1:' + router.address().port + '/d.xml'); });
  setTimeout(close, 400);
  setTimeout(function () {
    assert.deepEqual(asked, ['AddPortMapping 6881 127.0.0.1 3600', 'AddPortMapping 6881 127.0.0.1 0', 'DeletePortMapping 6881  ']);
    console.log('upnp ok'); process.exit(0);
  }, 800);
});
