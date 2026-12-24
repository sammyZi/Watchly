// The peer port opened on the router (UPnP), as Android's libtorrent and Windows do. Behind a router no peer could
// call the TV: it had only the few that answer a call. Measured with Sintel: 15 called in within 70 s, none before.
// Asked for an hour at a time, so a TV switched off at the wall leaves nothing open for long (some routers, seen on
// one: keep it all the same). Closed when the film is.
'use strict';
var dgram = require('dgram');
var http = require('http');
var url = require('url');

var LEASE = 3600, IGD = 'urn:schemas-upnp-org:device:InternetGatewayDevice:1';

function ask(at, options, body, cb) {
  var u = url.parse(at), ended = false, mine = null;
  var end = function (err, text) { if (!ended) { ended = true; cb(err, text, mine); } };
  var req = http.request({ hostname: u.hostname, port: u.port || 80, path: u.path, method: options.method, headers: options.headers }, function (res) {
    var text = '';
    mine = req.socket && req.socket.localAddress; // this TV as the router sees it
    res.setEncoding('utf8');
    res.on('data', function (d) { text += d; if (text.length > 262144) req.abort(); });
    res.on('end', function () { end(res.statusCode === 200 ? null : new Error((/<errorCode>(\d+)/.exec(text) || [])[1] || 'HTTP ' + res.statusCode), text); });
  });
  req.on('socket', function (s) { s.on('connect', function () { mine = s.localAddress; }); });
  req.setTimeout(5000, function () { req.abort(); });
  req.on('error', end);
  req.on('close', function () { end(new Error('no answer')); });
  req.end(body);
}

function call(router, action, fields, cb) {
  var body = '<?xml version="1.0"?><s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" s:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/"><s:Body><u:' +
    action + ' xmlns:u="' + router.type + '">' + fields.map(function (f) { return '<' + f[0] + '>' + f[1] + '</' + f[0] + '>'; }).join('') + '</u:' + action + '></s:Body></s:Envelope>';
  ask(router.control, { method: 'POST', headers: { 'Content-Type': 'text/xml; charset="utf-8"', 'Content-Length': Buffer.byteLength(body), SOAPAction: '"' + router.type + '#' + action + '"' } }, body, cb);
}

/** The router's port service, from its description at [at]: { type, control, mine }. */
function describe(at, cb) {
  ask(at, { method: 'GET' }, null, function (err, xml, mine) {
    if (err) return cb(err);
    var s = (xml.match(/<service>[\s\S]*?<\/service>/g) || []).filter(function (x) { return /:service:WAN(IP|PPP)Connection:\d/.test(x); })[0] || '';
    var type = /<serviceType>\s*([\w:.-]+)/.exec(s), control = /<controlURL>\s*([^<\s]+)/.exec(s);
    if (!type || !control) return cb(new Error('no port service'));
    control = url.resolve(at, control[1]);
    if (url.parse(control).hostname !== url.parse(at).hostname) return cb(new Error('sent elsewhere'));
    cb(null, { type: type[1], control: control, mine: mine });
  });
}

/** The router's description address, from who answers on the local network. */
function find(cb) {
  var s = dgram.createSocket('udp4'), ended = false;
  var end = function (at) { if (ended) return; ended = true; clearTimeout(t); try { s.close(); } catch (e) { /* closed */ } cb(at); };
  var t = setTimeout(end, 4000);
  s.on('error', function () { end(); });
  s.on('message', function (m, from) {
    var at = /^location:\s*(http:\/\/\S+)/im.exec(m.toString());
    if (at && url.parse(at[1]).hostname === from.address) end(at[1]); // only a device speaking for itself
  });
  var q = new Buffer('M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: "ssdp:discover"\r\nMX: 2\r\nST: ' + IGD + '\r\n\r\n');
  s.send(q, 0, q.length, 1900, '239.255.255.250');
  s.send(q, 0, q.length, 1900, '239.255.255.250'); // UDP: one may be lost
}

/** Opens [port] for as long as it is wanted; returns what closes it. A router that won't: outgoing peers only, as before. */
module.exports = function (port, finder) {
  var stopped = false, router = null, again = null;
  function map(lease) {
    call(router, 'AddPortMapping', [['NewRemoteHost', ''], ['NewExternalPort', port], ['NewProtocol', 'TCP'], ['NewInternalPort', port],
      ['NewInternalClient', router.mine], ['NewEnabled', 1], ['NewPortMappingDescription', 'Watchly'], ['NewLeaseDuration', lease]], function (err) {
      if (err && err.message === '725' && lease) return map(0); // a router that only opens for good; closed when the film is
      console.log(err ? 'router: port ' + port + ' not opened (' + err.message + ')' : 'router: port ' + port + ' open');
      if (stopped) return close();
      if (lease && !err) again = setTimeout(function () { map(lease); }, lease * 500);
      if (again && again.unref) again.unref();
    });
  }
  function close() { if (router) call(router, 'DeletePortMapping', [['NewRemoteHost', ''], ['NewExternalPort', port], ['NewProtocol', 'TCP']], function () {}); }
  (finder || find)(function (at) {
    if (stopped || !at) return;
    describe(at, function (err, r) { if (!err && !stopped) { router = r; map(LEASE); } });
  });
  return function () { if (stopped) return; stopped = true; clearTimeout(again); close(); };
};
