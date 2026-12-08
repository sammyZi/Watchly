// A QR code for a link the phone opens: byte mode, error correction M, versions 1–10 (up to 213 bytes),
// drawn on a canvas. After Nayuki's QR Code generator (MIT), cut to what the TV shows.
'use strict';
var QR = (function () {
  // Per version 1–10 at level M: EC codewords per block, then [blocks, data codewords per block] groups.
  var BLOCKS = [null, [10, [1, 16]], [16, [1, 28]], [26, [1, 44]], [18, [2, 32]], [24, [2, 43]], [16, [4, 27]], [18, [4, 31]],
    [22, [2, 38], [2, 39]], [22, [3, 36], [2, 37]], [26, [4, 43], [1, 44]]];
  var ALIGN = [null, [], [6, 18], [6, 22], [6, 26], [6, 30], [6, 34], [6, 22, 38], [6, 24, 42], [6, 26, 46], [6, 28, 50]];

  function mul(x, y) {
    var z = 0;
    for (var i = 7; i >= 0; i--) { z = (z << 1) ^ ((z >>> 7) * 0x11D); z ^= ((y >>> i) & 1) * x; }
    return z;
  }
  function divisor(deg) {
    var r = [], root = 1, i, j;
    for (i = 0; i < deg; i++) r.push(0);
    r[deg - 1] = 1;
    for (i = 0; i < deg; i++) {
      for (j = 0; j < deg; j++) { r[j] = mul(r[j], root); if (j + 1 < deg) r[j] ^= r[j + 1]; }
      root = mul(root, 2);
    }
    return r;
  }
  function remainder(data, div) {
    var r = div.map(function () { return 0; });
    data.forEach(function (b) {
      var f = b ^ r.shift();
      r.push(0);
      div.forEach(function (c, i) { r[i] ^= mul(c, f); });
    });
    return r;
  }
  function formatBits(mask) { // level M is 00
    var data = mask, rem = data, i;
    for (i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >>> 9) * 0x537);
    return ((data << 10) | rem) ^ 0x5412;
  }

  function utf8(s) {
    var out = [], b = unescape(encodeURIComponent(s));
    for (var i = 0; i < b.length; i++) out.push(b.charCodeAt(i));
    return out;
  }

  // The modules, true for dark, or null if the text is too long.
  function encode(text) {
    var bytes = utf8(text), ver, b;
    for (ver = 1; ver <= 10; ver++) {
      b = BLOCKS[ver];
      var cap = b.slice(1).reduce(function (n, g) { return n + g[0] * g[1]; }, 0);
      if (4 + (ver < 10 ? 8 : 16) + bytes.length * 8 <= cap * 8) break;
    }
    if (ver > 10) return null;
    var total = b.slice(1).reduce(function (n, g) { return n + g[0] * g[1]; }, 0);
    // The bit stream: mode, count, bytes, terminator, then the pad bytes.
    var bits = [];
    function put(v, n) { for (var i = n - 1; i >= 0; i--) bits.push((v >>> i) & 1); }
    put(4, 4); put(bytes.length, ver < 10 ? 8 : 16);
    bytes.forEach(function (x) { put(x, 8); });
    put(0, Math.min(4, total * 8 - bits.length));
    while (bits.length % 8) bits.push(0);
    var data = [];
    for (var i = 0; i < bits.length; i += 8) data.push(parseInt(bits.slice(i, i + 8).join(''), 2));
    for (var p = 0; data.length < total; p++) data.push(p % 2 ? 0x11 : 0xEC);
    // Split into blocks, add each one's error correction, interleave.
    var div = divisor(b[0]), blocks = [], at = 0;
    b.slice(1).forEach(function (g) {
      for (var k = 0; k < g[0]; k++) { var d = data.slice(at, at + g[1]); at += g[1]; blocks.push([d, remainder(d, div)]); }
    });
    var words = [], longest = blocks[blocks.length - 1][0].length, j;
    for (j = 0; j < longest; j++) blocks.forEach(function (bl) { if (j < bl[0].length) words.push(bl[0][j]); });
    for (j = 0; j < b[0]; j++) blocks.forEach(function (bl) { words.push(bl[1][j]); });

    var size = ver * 4 + 17, mods = [], fn = [], x, y;
    for (y = 0; y < size; y++) { mods.push([]); fn.push([]); for (x = 0; x < size; x++) { mods[y].push(false); fn[y].push(false); } }
    function set(x, y, dark) { mods[y][x] = dark; fn[y][x] = true; }
    for (i = 0; i < size; i++) { set(6, i, i % 2 === 0); set(i, 6, i % 2 === 0); }
    [[3, 3], [size - 4, 3], [3, size - 4]].forEach(function (c) {
      for (var dy = -4; dy <= 4; dy++) for (var dx = -4; dx <= 4; dx++) {
        var d = Math.max(Math.abs(dx), Math.abs(dy)), xx = c[0] + dx, yy = c[1] + dy;
        if (xx >= 0 && xx < size && yy >= 0 && yy < size) set(xx, yy, d !== 2 && d !== 4);
      }
    });
    var al = ALIGN[ver], n = al.length;
    al.forEach(function (ax, ai) {
      al.forEach(function (ay, aj) {
        if ((ai === 0 && aj === 0) || (ai === 0 && aj === n - 1) || (ai === n - 1 && aj === 0)) return;
        for (var dy = -2; dy <= 2; dy++) for (var dx = -2; dx <= 2; dx++) set(ax + dx, ay + dy, Math.max(Math.abs(dx), Math.abs(dy)) !== 1);
      });
    });
    // ponytail: always mask 0; scanners read any mask, picking the best by penalty only helps poor cameras.
    var f = formatBits(0), bit = function (v, k) { return ((v >>> k) & 1) !== 0; };
    for (i = 0; i <= 5; i++) set(8, i, bit(f, i));
    set(8, 7, bit(f, 6)); set(8, 8, bit(f, 7)); set(7, 8, bit(f, 8));
    for (i = 9; i < 15; i++) set(14 - i, 8, bit(f, i));
    for (i = 0; i < 8; i++) set(size - 1 - i, 8, bit(f, i));
    for (i = 8; i < 15; i++) set(8, size - 15 + i, bit(f, i));
    set(8, size - 8, true);
    if (ver >= 7) {
      var rem = ver;
      for (i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >>> 11) * 0x1F25);
      var vb = (ver << 12) | rem;
      for (i = 0; i < 18; i++) { var a = size - 11 + i % 3, c = Math.floor(i / 3); set(a, c, bit(vb, i)); set(c, a, bit(vb, i)); }
    }
    // The codewords, up and down in two-module columns from the bottom right, mask 0 applied.
    var k = 0;
    for (var right = size - 1; right >= 1; right -= 2) {
      if (right === 6) right = 5;
      for (var v = 0; v < size; v++) for (j = 0; j < 2; j++) {
        x = right - j;
        y = ((right + 1) & 2) === 0 ? size - 1 - v : v;
        if (fn[y][x]) continue;
        var dark = k < words.length * 8 ? bit(words[k >>> 3], 7 - (k & 7)) : false;
        k++;
        mods[y][x] = dark !== ((x + y) % 2 === 0);
      }
    }
    return mods;
  }

  // A canvas of it, black on white with a one-module margin as Android's Qr, [size] rem square.
  function canvas(text, size) {
    var m = encode(text), c = document.createElement('canvas');
    c.className = 'qr';
    c.style.width = c.style.height = size + 'rem';
    if (!m) return c;
    var n = m.length + 2, scale = Math.max(2, Math.ceil(size * window.innerWidth / 960 / n));
    c.width = c.height = n * scale;
    var g = c.getContext('2d');
    g.fillStyle = '#fff';
    g.fillRect(0, 0, c.width, c.height);
    g.fillStyle = '#000';
    m.forEach(function (row, y) { row.forEach(function (d, x) { if (d) g.fillRect((x + 1) * scale, (y + 1) * scale, scale, scale); }); });
    return c;
  }

  return { encode: encode, canvas: canvas, _rs: function (d, n) { return remainder(d, divisor(n)); }, _format: formatBits };
})();
if (typeof module !== 'undefined') module.exports = QR;
