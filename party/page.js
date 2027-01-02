// What the private pages share: their look, their script, and small helpers. count.js has the password.

export const sum = (rows, key) => rows.reduce((n, r) => n + r[key], 0);
export const esc = (s) => String(s).replace(/[&<>"]/g, (c) => `&#${c.charCodeAt(0)};`);
export const num = (n) => n.toLocaleString('en');

/** Only the pages' own script runs: it alone has the word made up for this answer. */
export function html(text) {
  const word = crypto.randomUUID();
  return new Response(text.replace('<script>', `<script nonce="${word}">`), { headers: { 'content-type': 'text/html; charset=utf-8', 'cache-control': 'no-store', 'content-security-policy': `default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; connect-src 'self'; script-src 'nonce-${word}'`, 'referrer-policy': 'no-referrer',
  } });
}

/**
 * A filter, search or page changes what is shown where it is, without the page loading anew and jumping to its top.
 * Without it the links still work. Then the charts' tooltips, and new numbers every five minutes while the page is looked at.
 */
const SCRIPT = `let last = 0, loaded = Date.now();
async function go(to, push, top) {
  // By path: with the password in the address bar, a whole address is refused.
  const { pathname, search } = new URL(to, location.href), url = pathname + search;
  const mine = ++last, main = document.querySelector('main');
  main.classList.add('busy');
  try {
    const res = await fetch(location.origin + url), next = new DOMParser().parseFromString(await res.text(), 'text/html');
    if (mine !== last) return;
    const fresh = next.querySelector('main');
    if (!res.ok || !fresh) throw 0;
    if (push) history.pushState(null, '', url);
    for (const d of main.querySelectorAll('details[open][id]')) fresh.querySelector('#' + d.id)?.setAttribute('open', '');
    tip.hidden = true;
    // Each page has styles of its own: without them the other page's charts have no height, and look empty.
    document.querySelector('style').replaceWith(next.querySelector('style'));
    main.replaceWith(fresh);
    document.title = next.title;
    loaded = Date.now();
    if (top) scrollTo(0, 0);
    else if (push) document.querySelector('main .on:not(nav a)')?.focus({ preventScroll: true });
  } catch { if (mine === last && (push || top)) location.href = url; else main.classList.remove('busy'); }
}
addEventListener('click', (e) => {
  const a = e.target.closest('a');
  if (!a || a.origin !== location.origin || a.hasAttribute('download') || e.button || e.ctrlKey || e.metaKey || e.shiftKey) return;
  e.preventDefault();
  go(a.href, true, a.closest('nav'));
});
addEventListener('submit', (e) => { e.preventDefault(); go(location.pathname + '?' + new URLSearchParams(new FormData(e.target)), true); });
addEventListener('popstate', () => go(location.href, false, true));

const tip = document.createElement('div');
tip.id = 'tip'; tip.hidden = true;
document.addEventListener('DOMContentLoaded', () => document.body.append(tip));
function show(e) {
  const at = e.target.closest?.('[data-tip]');
  tip.hidden = !at;
  if (!at) return;
  tip.replaceChildren(...at.dataset.tip.split('|').map((words, i) => Object.assign(document.createElement(i === 1 ? 'b' : 'span'), { textContent: words })));
  const box = at.getBoundingClientRect(), wide = tip.offsetWidth, tall = tip.offsetHeight;
  tip.style.left = Math.min(innerWidth - wide - 8, Math.max(8, box.left + box.width / 2 - wide / 2)) + 'px';
  tip.style.top = (box.top - tall - 8 > 8 ? box.top - tall - 8 : Math.min(innerHeight - tall - 8, box.bottom + 8)) + 'px';
}
addEventListener('pointerover', show);
addEventListener('focusin', show);
addEventListener('scroll', () => { tip.hidden = true; }, true);
// ponytail: each look reads the days shown from the database, so not more often than this.
setInterval(() => {
  if (document.hidden || Date.now() - loaded < 3e5 || !document.querySelector('main[data-live]') || document.activeElement?.matches('input')) return;
  go(location.href);
}, 3e4);`;

/** Grey, with one blue for the data, as analytics tools are. Light or dark as the device is; both blues were checked against their background. */
const STYLE = `:root{color-scheme:light dark;--page:light-dark(#f7f8f9,#0e0f11);--card:light-dark(#fff,#191919);--ink:light-dark(#191919,#efefef);--soft:light-dark(#626468,#a0a2a6);--line:light-dark(#e6e7ea,#2e3033);--axis:light-dark(#c2c4c8,#4a4c50);--hover:light-dark(#f0f2f4,#25272a);--blue:light-dark(#257de0,#338ced);--past:light-dark(#b4b8be,#62666d);--up:light-dark(#006c10,#53c556);--down:light-dark(#b42a2b,#f28a8b)}
*{box-sizing:border-box}body{margin:0 auto;max-width:1240px;padding:20px 20px 60px;background:var(--page);color:var(--ink);font:14px/1.5 system-ui,-apple-system,"Segoe UI",sans-serif}
h1{font-size:20px;font-weight:600;margin:0}h2{font-size:14px;font-weight:600;margin:0 0 10px;color:var(--ink)}p{color:var(--soft);margin:4px 0 16px}a{color:inherit}a:focus-visible,summary:focus-visible,button:focus-visible,input:focus-visible{outline:2px solid var(--blue);outline-offset:1px}
.cards,.grid{display:grid;gap:12px;grid-template-columns:repeat(auto-fit,minmax(150px,1fr))}.grid{grid-template-columns:repeat(auto-fit,minmax(290px,1fr));margin-top:12px}
.c,section{background:var(--card);border:1px solid var(--line);border-radius:12px;padding:16px;color:var(--soft);min-width:0}.c b{display:block;color:var(--ink);font-size:26px;font-weight:600;line-height:1.3}
.ends{display:flex;justify-content:space-between;font-size:13px;margin-top:8px}
table{width:100%;border-collapse:collapse}th,td{text-align:right;padding:7px 0 7px 12px;border-top:1px solid var(--line);color:var(--ink);font-variant-numeric:tabular-nums}th{color:var(--soft);font-weight:400;font-size:12px;border:0}th:first-child,td:first-child{text-align:left;padding-left:0}
td a{text-decoration:none}td a:hover{text-decoration:underline}
.chip{display:inline-flex;align-items:center;gap:6px;padding:5px 12px;border-radius:8px;border:1px solid var(--line);background:var(--card);text-decoration:none}.chip:hover{background:var(--hover)}.chip.on{background:var(--ink);border-color:var(--ink);color:var(--card)}
nav{display:flex;align-items:center;gap:4px;margin:0 0 20px;padding-bottom:12px;border-bottom:1px solid var(--line)}nav strong{font-size:15px;margin-right:14px}nav a{padding:5px 12px;border-radius:8px;color:var(--soft);text-decoration:none}nav a:hover{background:var(--hover)}nav .on{background:var(--hover);color:var(--ink);font-weight:600}
input{padding:5px 10px;border:1px solid var(--line);border-radius:8px;background:var(--card);color:var(--ink);font:inherit}button{padding:5px 14px;border:1px solid var(--line);border-radius:8px;background:var(--card);color:var(--ink);font:inherit;cursor:pointer}button:hover{background:var(--hover)}
#tip{position:fixed;z-index:9;pointer-events:none;padding:8px 11px;border-radius:8px;border:1px solid var(--line);background:var(--card);color:var(--soft);box-shadow:0 4px 16px #0003;font-size:12px;white-space:nowrap}#tip[hidden]{display:none}#tip>*{display:block}#tip b{color:var(--ink);font-size:15px;font-weight:600}
main.busy{opacity:.55;transition:opacity .2s .15s}`;

/** The top of both pages, with [here] the one of the two that is open, and [style] what only this one needs. [live]: it asks for new numbers by itself. */
export const head = (title, here, style = '', live = false) => `<!doctype html><html lang=en><meta charset=utf-8><meta name=viewport content="width=device-width,initial-scale=1"><title>${title}</title>
<style>${STYLE}${style}</style><script>${SCRIPT}</script>
<main${live ? ' data-live' : ''}><nav><strong>Watchly</strong>${[['users', '/stats', 'Analytics'], ['cache', '/stats/cache', 'Title cache']].map(([id, to, words]) => `<a href="${to}"${id === here ? ' class=on aria-current=page' : ''}>${words}</a>`).join('')}</nav>
`;
