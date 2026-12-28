// The spacing for sets whose Chrome has no `gap` in a flex box (before 84: webOS 4 to 6, Tizen 5.5 and 6), as margins made
// from style.css's own rules. build.mjs puts it in app.js, and core.js puts it BEFORE style.css on such a set and nowhere
// else: a margin style.css gives an element itself still wins, and a later or more specific `gap: 0` undoes the same.
//   One line:  each child after the first keeps off the one before it.
//   Wrapped:   each child has room to its right and below, and the box takes the last of it back.
// A gap written in the scripts (style: 'gap:14rem') gets a class of its own, named by core.js's gapClass.
'use strict';

// Every rule of the sheet but those in @media, @keyframes and @font-face: [selector, { property: value }].
function rulesOf(css) {
  const out = [];
  css = css.replace(/\/\*[\s\S]*?\*\//g, '').replace(/@[^{};]+\{(?:[^{}]|\{[^{}]*\})*\}/g, '');
  css.replace(/([^{}]+)\{([^{}]*)\}/g, (all, sel, body) => {
    const d = {};
    body.split(';').forEach(x => { const at = x.indexOf(':'); if (at > 0) d[x.slice(0, at).trim()] = x.slice(at + 1).trim(); });
    sel.split(',').forEach(s => out.push([s.trim(), d]));
  });
  return out;
}
// [row gap, column gap] a rule sets, null for one it doesn't.
function gapsOf(d) {
  const both = (d.gap || '').split(/\s+(?![^(]*\))/).filter(Boolean);
  return [d['row-gap'] || both[0] || null, d['column-gap'] || both[1] || both[0] || null];
}
function margins(sel, d, box) {
  const g = gapsOf(d), row = g[0], col = g[1], back = x => /^0/.test(x) ? '0' : 'calc(-1 * ' + x + ')';
  if (/^wrap/.test(box['flex-wrap'] || '')) {
    const sides = f => (col ? 'margin-right: ' + f(col) + '; ' : '') + (row ? 'margin-bottom: ' + f(row) + '; ' : '');
    return sel + ' > * { ' + sides(x => x) + '}\n' + sel + ' { ' + sides(back) + '}\n';
  }
  const down = /^column/.test(box['flex-direction'] || ''), room = down ? row : col;
  return room ? sel + ' > * + * { margin-' + (down ? 'top' : 'left') + ': ' + room + '; }\n' : '';
}
// css: style.css's text. scripts: the app's, for the gaps in their styles.
function gapCss(css, scripts) {
  const rules = rulesOf(css), seen = {};
  const gapClass = new Function(/function gapClass[\s\S]*?\n\}/.exec(scripts)[0] + '\nreturn gapClass;')();
  let out = '';
  rules.forEach(r => {
    if (!gapsOf(r[1]).some(Boolean)) return;
    // Which way the box runs may be said by a plainer rule for it: .sbody .grid is a .grid.
    const box = r[1].display ? r[1] : (rules.filter(x => x[1].display === 'flex' && (' ' + r[0]).slice(-x[0].length - 1) === ' ' + x[0])[0] || r)[1];
    if (!/grid/.test(box.display || '')) out += margins(r[0], r[1], box);
  });
  (scripts.match(/(['"`])[^'"`\n]*\bgap:[^'"`\n]*\1/g) || []).forEach(s => {
    const name = gapClass(s.slice(1, -1));
    if (!name || seen[name]) return;
    seen[name] = 1;
    const d = rulesOf('x{' + s.slice(1, -1) + '}')[0][1];
    out += margins('.' + name, d, d);
  });
  return out;
}
module.exports = { gapCss, rulesOf, gapsOf };
