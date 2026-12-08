// Blu-ray (PGS) subtitles: pictures, not text. Neither the browser's <video> nor the TVs' players draw an MKV's own
// tracks, so a display set (one MKV block: segments of type, size, data) becomes pixels here, as ExoPlayer's
// PgsDecoder does on Android. ES2017 (Chrome 56).
'use strict';
var PGS = (function () {
  // ponytail: a set that only changes the palette, or reuses an object from an earlier set, shows nothing.
  // Blu-ray subtitle tracks send every line whole; keep the last objects per id if a track turns up that doesn't.
  function decode(b) {
    var at = 0, size = { w: 1920, h: 1080 }, places = [], palette = [], objects = {};
    var u16 = function (i) { return (b[i] << 8) | b[i + 1]; };
    while (at + 3 <= b.length) {
      var type = b[at], len = u16(at + 1), d = at + 3;
      at = d + len;
      if (type === 0x16) { // presentation: the frame's size and where each object goes
        size = { w: u16(d), h: u16(d + 2) };
        var n = b[d + 10], o = d + 11;
        for (var i = 0; i < n; i++) {
          places.push({ id: u16(o), x: u16(o + 4), y: u16(o + 6) });
          o += b[o + 3] & 0x80 ? 16 : 8; // a cropped object carries its crop rectangle
        }
      } else if (type === 0x14) { // palette: id, Y, Cr, Cb, alpha
        for (var p = d + 2; p + 5 <= at; p += 5) palette[b[p]] = rgba(b[p + 1], b[p + 2], b[p + 3], b[p + 4]);
      } else if (type === 0x15) { // object: run-length pixels, maybe over several segments
        var id = u16(d), first = b[d + 3] & 0x80;
        if (first) objects[id] = { w: u16(d + 7), h: u16(d + 9), parts: [b.subarray(d + 11, at)] };
        else if (objects[id]) objects[id].parts.push(b.subarray(d + 4, at));
      }
    }
    var shown = places.filter(function (pl) { return objects[pl.id]; }).map(function (pl) {
      var ob = objects[pl.id];
      return { x: pl.x, y: pl.y, w: ob.w, h: ob.h, pixels: pixels(join(ob.parts), ob.w, ob.h, palette) };
    });
    return { w: size.w, h: size.h, objects: shown };
  }
  function join(parts) {
    if (parts.length === 1) return parts[0];
    var all = new Uint8Array(parts.reduce(function (s, x) { return s + x.length; }, 0)), at = 0;
    parts.forEach(function (x) { all.set(x, at); at += x.length; });
    return all;
  }
  // BT.601, as the discs' encoders and ExoPlayer take it.
  function rgba(y, cr, cb, a) {
    var c = function (v) { return v < 0 ? 0 : v > 255 ? 255 : Math.round(v); };
    return [c(y + 1.402 * (cr - 128)), c(y - 0.34414 * (cb - 128) - 0.71414 * (cr - 128)), c(y + 1.772 * (cb - 128)), a];
  }
  function pixels(rle, w, h, palette) {
    var out = new Uint8ClampedArray(w * h * 4), x = 0, y = 0, i = 0;
    while (i < rle.length && y < h) {
      var c = rle[i++], count = 1;
      if (c === 0) {
        var f = rle[i++];
        if (f === 0) { x = 0; y++; continue; } // end of line
        count = f & 0x40 ? ((f & 0x3f) << 8) | rle[i++] : f & 0x3f;
        c = f & 0x80 ? rle[i++] : 0;
      }
      var col = palette[c];
      if (col && col[3]) for (var k = 0, at = (y * w + x) * 4; k < count && x + k < w; k++, at += 4) { out[at] = col[0]; out[at + 1] = col[1]; out[at + 2] = col[2]; out[at + 3] = col[3]; }
      x += count;
    }
    return out;
  }
  /** Paints a decoded set on a canvas the size of its frame; an empty set clears it. */
  function draw(canvas, set) {
    if (canvas.width !== set.w) canvas.width = set.w;
    if (canvas.height !== set.h) canvas.height = set.h;
    var g = canvas.getContext('2d');
    g.clearRect(0, 0, set.w, set.h);
    set.objects.forEach(function (o) { if (o.w && o.h) g.putImageData(new ImageData(o.pixels, o.w, o.h), o.x, o.y); });
  }
  return { decode: decode, draw: draw };
})();
if (typeof module !== 'undefined') module.exports = PGS;
