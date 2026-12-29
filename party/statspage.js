// /stats: how many devices use Watchly, by day, hour, month, country, app and version.
//
// What it can say follows from what is kept (count.js): totals, each device once a day. So the users of one day and
// of one month are exact, and those of any other stretch are given as an average a day: nobody can be recognised
// from one day to the next. Days are UTC, as the apps count them; hours are shown in the time of whoever is looking.

import { APPS, locked } from './count.js';
import { esc, head, html, num, sum } from './page.js';

const RANGES = [['today', 'Today'], ['yesterday', 'Yesterday'], ['7d', '7 days'], ['30d', '30 days'], ['90d', '90 days'], ['month', 'This month'], ['12m', '12 months'], ['all', 'All']];
const METRICS = { users: 'Users', new: 'New installs', returning: 'Returning users' };
const VIEWS = { hour: 'Hourly', day: 'Daily', month: 'Monthly' };
const DAYS = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday'];

const DAY = 864e5;
const iso = (ms) => new Date(ms).toISOString().slice(0, 10);
const plus = (day, n) => iso(Date.parse(day) + n * DAY);
/** How many days from [a] to [b], both counted; 0 when b is before a. */
const span = (a, b) => Math.max(0, Math.round((Date.parse(b) - Date.parse(a)) / DAY) + 1);
const isDay = (s) => /^\d{4}-\d\d-\d\d$/.test(s ?? '') && !isNaN(Date.parse(s)) && iso(Date.parse(s)) === s;
const least = (a, b) => (a < b ? a : b), most = (a, b) => (a > b ? a : b);

const LONG = new Intl.DateTimeFormat('en-GB', { weekday: 'short', day: 'numeric', month: 'short', year: 'numeric', timeZone: 'UTC' });
const SHORT = new Intl.DateTimeFormat('en-GB', { day: 'numeric', month: 'short', timeZone: 'UTC' });
const MONTH = new Intl.DateTimeFormat('en-GB', { month: 'long', year: 'numeric', timeZone: 'UTC' });
const say = (format, day) => format.format(Date.parse(day));
/** Whole numbers, and one decimal where a small average needs it. */
const avg = (n) => (n >= 10 || Number.isInteger(n) ? num(Math.round(n)) : n.toFixed(1));

function countryName(code) {
  if (code === 'XX' || code === 'T1') return code === 'T1' ? 'Tor network' : 'Unknown';
  try { return new Intl.DisplayNames('en', { type: 'region' }).of(code); } catch { return code; }
}
const NAMES = { app: (k) => APPS[k] ?? k, version: (k) => k, country: countryName };

/** Minutes ahead of UTC where the page is looked at, by Cloudflare's guess. ponytail: today's, so hours from before a clock change are an hour off. */
function zone(req, now) {
  try {
    const name = req.cf?.timezone ?? 'UTC';
    const [, sign, h, m] = new Intl.DateTimeFormat('en', { timeZone: name, timeZoneName: 'longOffset' }).format(now).match(/GMT(?:([+-])(\d\d):(\d\d))?$/);
    return { name, ahead: h ? (sign === '-' ? -1 : 1) * (h * 60 + Number(m)) : 0 };
  } catch { return { name: 'UTC', ahead: 0 }; }
}
/** [minutes] after midnight as a clock says it: 8 PM, 8:30 PM. */
function clock(minutes) {
  const m = ((minutes % 1440) + 1440) % 1440, h = Math.floor(m / 60);
  return `${h % 12 || 12}${m % 60 ? ':' + String(m % 60).padStart(2, '0') : ''} ${h < 12 ? 'AM' : 'PM'}`;
}

/** What the address asks for, with anything odd in it ignored. */
function choose(params, today, first) {
  const pick = (key, all, other) => (Object.hasOwn(all, params.get(key) ?? '') ? params.get(key) : other);
  let from = params.get('from'), to = params.get('to'), range = '';
  if (isDay(from) && isDay(to)) [from, to] = [least(from, to), most(from, to)];
  else {
    range = RANGES.some(([id]) => id === params.get('range')) ? params.get('range') : '30d';
    to = range === 'yesterday' ? plus(today, -1) : today;
    from = { today, yesterday: to, '7d': plus(today, -6), '30d': plus(today, -29), '90d': plus(today, -89), month: today.slice(0, 8) + '01', '12m': plus(today, -364), all: first }[range];
  }
  to = least(to, today); from = least(from, to);
  // Of the same length, just before. All of it comes before counting began when everything is shown.
  const before = { from: plus(from, -span(from, to)), to: plus(from, -1) };
  // Nothing was counted before the first day: those are not days with no users.
  if (first <= to) from = most(from, first);
  before.from = most(before.from, first);
  const one = from === to;
  const view = pick('view', VIEWS, one ? 'hour' : 'day');
  return { range, from, to, one, before, metric: pick('metric', METRICS, 'users'), view: one && view === 'day' ? 'hour' : view };
}

export async function stats(req, env) {
  const no = await locked(req, env);
  if (no) return no;

  const now = Date.now(), today = iso(now), hour = new Date(now).getUTCHours(), yesterday = plus(today, -1);
  const params = new URL(req.url).searchParams;
  const only = Object.fromEntries(['app', 'version', 'country'].map((k) => [k, params.get(k) ?? '']));
  const picked = "(?1 = '' OR app = ?1) AND (?2 = '' OR version = ?2) AND (?3 = '' OR country = ?3)";
  const ask = (sql, ...a) => env.DB.prepare(sql).bind(only.app, only.version, only.country, ...a);
  const rows = async (all) => (await env.DB.batch(all)).map((r) => r.results);

  const [[start], [hourly]] = await rows([
    env.DB.prepare('SELECT day FROM counts ORDER BY day LIMIT 1').bind(),
    env.DB.prepare('SELECT day, hour FROM hours ORDER BY day, hour LIMIT 1').bind(),
  ]);
  const first = start?.day ?? today, c = choose(params, today, first), { from, to, before } = c;

  if (params.has('csv')) {
    const [all] = await rows([ask(`SELECT day, app, version, country, devices, new, month FROM counts WHERE day BETWEEN ?4 AND ?5 AND ${picked} ORDER BY day, app, version, country`, from, to)]);
    // Every word in it was checked when it was counted: no commas, quotes or formulas.
    return new Response(['day,app,version,country,users,new_installs,first_day_this_month', ...all.map((r) => Object.values(r).join())].join('\r\n') + '\r\n',
      { headers: { 'content-type': 'text/csv; charset=utf-8', 'content-disposition': `attachment; filename="watchly-${from}-to-${to}.csv"`, 'cache-control': 'no-store' } });
  }

  // Today isn't over, so averages leave it out, unless it is all there is to show.
  const full = to === today && from !== today ? yesterday : to, month = to.slice(0, 7);
  const [days, groups, week, near, months] = await rows([
    ask(`SELECT day, SUM(devices) users, SUM(new) new FROM counts WHERE day BETWEEN ?4 AND ?5 AND ${picked} GROUP BY day`, least(before.from, from), to),
    ask(`SELECT app, version, country, SUM(CASE WHEN day BETWEEN ?4 AND ?6 THEN devices ELSE 0 END) users, SUM(CASE WHEN day BETWEEN ?4 AND ?5 THEN new ELSE 0 END) new,
           SUM(CASE WHEN day BETWEEN ?7 AND ?8 THEN devices ELSE 0 END) before, SUM(CASE WHEN substr(day, 1, 7) = ?9 THEN month ELSE 0 END) month
         FROM counts WHERE day BETWEEN MIN(?4, ?7, ?9 || '-01') AND ?9 || '-31' AND ${picked} GROUP BY app, version, country`, from, to, full, before.from, before.to, month),
    ask(`SELECT CAST(strftime('%w', day) AS INTEGER) dow, hour, SUM(devices) users, SUM(new) new FROM hours WHERE day BETWEEN ?4 AND ?5 AND ${picked} GROUP BY dow, hour`, from, to),
    ask(`SELECT day, hour, SUM(devices) users, SUM(new) new FROM hours WHERE day IN (?4, ?5, ?6, ?7) AND ${picked} GROUP BY day, hour`, today, yesterday, to, plus(to, -1)),
    // ponytail: reads every row there is, so only when the months are looked at. A table of months if that gets slow.
    ...(c.view === 'month' ? [ask(`SELECT substr(day, 1, 7) name, SUM(month) users, SUM(new) new FROM counts WHERE ${picked} GROUP BY name ORDER BY name`)] : []),
  ]);
  return html(draw({ ...c, only, today, yesterday, hour, first, full, month, days, groups, week, near, months, hourly, zone: zone(req, now), now }));
}

const value = (row, metric) => (!row ? 0 : metric === 'returning' ? row.users - row.new : row[metric]);

/** "▲ 12%" with an arrow and a sign, so the colour is not all there is to it. */
function change(now, was) {
  if (!was) return '';
  const p = Math.round((now / was - 1) * 100);
  return p ? `<span class=${p > 0 ? 'up' : 'down'}>${p > 0 ? '▲' : '▼'} ${num(Math.abs(p))}%</span>` : '<span>no change</span>';
}

/** Round steps for the axis, never parts of a person when [whole]. */
function ticks(top, whole) {
  const rough = Math.max(top, whole ? 1 : 0.1) / 4, ten = 10 ** Math.floor(Math.log10(rough));
  let step = [1, 2, 5, 10].map((n) => n * ten).find((n) => n >= rough);
  if (whole) step = Math.max(1, step);
  return Array.from({ length: Math.ceil(Math.max(top, step) / step - 1e-9) + 1 }, (_, i) => +(i * step).toFixed(3));
}

/**
 * Columns of { name, short, v, was, href, part }: a line for days, bars for hours and months. v is null where nothing was
 * counted, was is the same moment of the stretch before, and part marks the one still going on.
 */
function chart(cols, { bars, whole, words, wasWords }) {
  const steps = ticks(Math.max(0, ...cols.map((c) => Math.max(c.v ?? 0, c.was ?? 0))), whole), top = steps.at(-1);
  const y = (v) => +(100 - v / top * 100).toFixed(2), x = (i) => +((i + 0.5) / cols.length * 100).toFixed(3);
  const path = (key, from = 0, to = cols.length) => cols.slice(from, to).map((c, i) => (c[key] == null ? '' : `${i && cols[from + i - 1][key] != null ? 'L' : 'M'}${x(from + i)} ${y(c[key])}`)).join('');
  const going = cols.at(-1).part && cols.length > 1 ? cols.length - 1 : cols.length, end = cols.at(-1);
  const lines = bars ? '' : `<svg viewBox="0 0 100 100" preserveAspectRatio=none aria-hidden=true>
<path class=wash d="${path('v')}L${x(cols.length - 1)} 100L${x(0)} 100Z"/><path class=was d="${path('was')}"/><path class=now d="${path('v', 0, going)}"/>${going < cols.length ? `<path class="now going" d="${path('v', going - 1)}"/>` : ''}</svg>
<i class=dot style="left:${x(cols.length - 1)}%;top:${y(end.v ?? 0)}%"></i>`;
  const every = Math.ceil(cols.length / 8);
  return `<div class=plot><div class=axis>${steps.map((s) => `<span style="top:${y(s)}%">${num(s)}</span>`).join('')}</div>
<div class=area>${steps.map((s) => `<hr style="top:${y(s)}%">`).join('')}${lines}<div class=cols>${cols.map((c) => {
    const tip = [c.name + (c.part ? ', so far' : ''), c.v == null ? 'Not counted' : `${avg(c.v)} ${words}`, ...(c.was == null ? [] : [`${avg(c.was)} ${words} ${wasWords}`])].join('|');
    const inside = bars ? `${c.was == null ? '' : `<i class=was style="height:${100 - y(c.was)}%"></i>`}<i class="now${c.part ? ' going' : ''}" style="height:${100 - y(c.v ?? 0)}%"></i>` : `<i class=dot style="top:${y(c.v ?? 0)}%"></i>`;
    return `<a${c.href ? ` href="${esc(c.href)}"` : ''} tabindex=-1 data-tip="${esc(tip)}">${inside}</a>`;
  }).join('')}</div></div>
<div class=names>${cols.map((c, i) => (i % every ? '' : `<span style="left:${x(i)}%">${c.short}</span>`)).join('')}</div></div>`;
}

const PAGE = `.top{display:flex;flex-wrap:wrap;align-items:center;gap:8px 12px;margin-bottom:14px}.top h1{margin-right:auto}.top small{color:var(--soft);font-size:12px}
.pick{display:flex;flex-wrap:wrap;align-items:center;gap:8px;margin-bottom:14px}.pick form{display:flex;flex-wrap:wrap;align-items:center;gap:6px}
.seg{display:inline-flex;flex-wrap:wrap;border:1px solid var(--line);border-radius:8px;background:var(--card);padding:2px}.seg a{padding:3px 11px;border-radius:6px;color:var(--soft);text-decoration:none;white-space:nowrap}.seg a:hover{background:var(--hover)}.seg .on{background:var(--hover);color:var(--ink);font-weight:600}
.kpi{display:grid;grid-template-columns:repeat(6,1fr);gap:1px;background:var(--line);border:1px solid var(--line);border-radius:12px;overflow:hidden;margin-bottom:12px}.kpi>*{background:var(--card);padding:14px 16px;text-decoration:none;color:var(--soft);font-size:12px;box-shadow:inset 0 2px transparent}.kpi a:hover{background:var(--hover)}.kpi .on{box-shadow:inset 0 2px var(--blue)}.kpi b{display:block;color:var(--ink);font-size:24px;font-weight:600;line-height:1.35}.kpi .t{color:var(--ink);font-size:13px}
.up{color:var(--up)}.down{color:var(--down)}
.bar1{display:flex;flex-wrap:wrap;align-items:center;gap:8px 16px;margin-bottom:18px}.bar1 h2{margin:0}.key{display:flex;flex-wrap:wrap;gap:4px 14px;font-size:12px;margin-right:auto}.key span::before{content:"";display:inline-block;width:12px;height:3px;border-radius:2px;margin-right:6px;vertical-align:middle;background:var(--blue)}.key .p::before{background:var(--past)}
.plot{position:relative;padding:0 0 24px 40px}.area{position:relative;height:260px}.area hr{position:absolute;left:0;right:0;margin:0;border:0;border-top:1px solid var(--line)}.area hr:first-child{border-color:var(--axis)}
.axis{position:absolute;left:0;top:0;width:32px;height:260px}.axis span,.names span{position:absolute;font-size:11px;color:var(--soft);white-space:nowrap}.axis span{right:0;transform:translateY(-50%);font-variant-numeric:tabular-nums}.names{position:absolute;left:40px;right:0;bottom:0;height:18px}.names span{transform:translateX(-50%)}
.area svg{position:absolute;inset:0;width:100%;height:100%;overflow:visible}.area path{fill:none;stroke-width:2;stroke-linejoin:round;stroke-linecap:round;vector-effect:non-scaling-stroke}.area path.now{stroke:var(--blue)}.area path.was{stroke:var(--past);stroke-width:1.5}.area path.going{stroke-dasharray:3 5}.area path.wash{fill:var(--blue);opacity:.1}
.cols{position:absolute;inset:0;display:flex}.cols a{position:relative;flex:1;display:flex;align-items:flex-end;justify-content:center;gap:2px;min-width:0}.cols a:hover{background:linear-gradient(var(--axis),var(--axis)) center/1px 100% no-repeat}.cols a:has(.now):hover{background:var(--hover)}
.cols .now,.cols .was{width:38%;max-width:22px;border-radius:4px 4px 0 0;background:var(--blue);position:relative}.cols .was{background:var(--past)}.cols .now:only-child{width:62%}.cols .going{opacity:.55}
.dot{position:absolute;width:10px;height:10px;margin:-5px 0 0 -5px;border-radius:50%;background:var(--blue);box-shadow:0 0 0 2px var(--card);pointer-events:none}.cols .dot{left:50%;visibility:hidden}.cols a:hover .dot{visibility:visible}
.note{font-size:12px;margin:12px 0 0}details{margin-top:10px}summary{cursor:pointer;width:max-content}.scroll{max-height:380px;overflow:auto;margin-top:8px;padding-right:12px;scrollbar-width:thin}.scroll th{position:sticky;top:0;background:var(--card)}
.wide{margin-top:12px}.heat{overflow-x:auto}.heat>div{display:grid;grid-template-columns:44px repeat(24,minmax(22px,1fr));gap:2px;min-width:640px}.heat span{font-size:11px;white-space:nowrap;align-self:center}.heat i{height:26px;border-radius:4px;background:color-mix(in oklab,var(--blue) var(--p,0%),var(--hover))}.heat i:hover{outline:2px solid var(--ink)}.heat .none{background:none;border:1px solid var(--line)}
.scale{display:flex;align-items:center;gap:6px;font-size:12px;margin-top:10px}.scale i{width:110px;height:8px;border-radius:4px;background:linear-gradient(90deg in oklab,var(--hover),var(--blue))}
.two{display:grid;grid-template-columns:1fr 1fr;gap:12px;margin-top:12px;align-items:start}.two>div{display:grid;gap:12px;min-width:0}.list td{white-space:nowrap}.list td:first-child{width:99%;max-width:0;overflow:hidden;text-overflow:ellipsis;padding:7px 8px;background:linear-gradient(color-mix(in oklab,var(--blue) 14%,transparent) 0 0) 0 50%/var(--w) calc(100% - 6px) no-repeat;border-radius:4px}.list th:first-child{padding-left:8px}
@media(max-width:900px){.kpi{grid-template-columns:repeat(3,1fr)}.two{grid-template-columns:1fr}}@media(max-width:560px){body{padding:14px 12px 40px}.kpi{grid-template-columns:1fr 1fr}.names span:nth-child(even){display:none}.area,.axis{height:200px}}`;

function draw(d) {
  const { range, from, to, one, before, metric, view, only, today, yesterday, hour, full, month, days, groups, week, near, months, hourly, zone: { name: zoneName, ahead }, now } = d;
  const state = { range, ...(range ? {} : { from, to }), view: one && view === 'hour' ? '' : view, metric, ...only };
  const link = (more) => '/stats?' + new URLSearchParams(Object.entries({ ...state, ...more }).filter(([, v]) => v));
  const stretch = (range, more) => link({ range, from: '', to: '', ...more });
  const single = (day) => link({ range: '', from: day, to: day, view: '' });
  const at = (h) => clock(h * 60 + ahead), hourName = (h) => `${at(h)} – ${at(h + 1)}`;

  const byDay = Object.fromEntries(days.map((r) => [r.day, r]));
  const over = (a, b, m) => days.reduce((n, r) => (r.day >= a && r.day <= b ? n + value(r, m) : n), 0);
  const nFull = span(from, full), nBefore = span(before.from, before.to), live = to === today;
  const byHour = Object.fromEntries(near.map((r) => [r.day + r.hour, r]));
  /** The hours of [day] that were counted: from the first hour ever kept until now. */
  const kept = (day, h) => hourly && (day > hourly.day || (day === hourly.day && h >= hourly.hour)) && (day < today || (day === today && h <= hour));

  // Today against yesterday until the same hour, or any other stretch against the one before it, by the day.
  const past = from === today
    ? kept(yesterday, 0) && hour ? { words: `vs yesterday by ${at(hour)}`, of: (m) => [today, yesterday].map((day) => Array.from({ length: hour }, (_, h) => value(byHour[day + h], m)).reduce((a, b) => a + b, 0)) } : null
    : nBefore ? { words: `vs the ${nBefore === 1 ? 'day' : `${nBefore} days`} before`, of: (m) => [over(from, full, m) / nFull, over(before.from, before.to, m) / nBefore] } : null;
  const compared = (m) => { const words = past && change(...past.of(m)); return words ? `${words} ${words.includes('no change') ? '' : past.words}` : 'nothing earlier to compare'; };

  // Averages by weekday and hour, each over the times that hour of that weekday was counted.
  const times = {}, cell = {};
  for (let day = from; day <= to; day = plus(day, 1)) for (let h = 0, w = new Date(day).getUTCDay(); h < 24; h++) if (kept(day, h)) times[w * 24 + h] = (times[w * 24 + h] ?? 0) + 1;
  for (const r of week) cell[r.dow * 24 + r.hour] = value(r, metric);
  const ofDay = Array.from({ length: 24 }, (_, h) => {
    let n = 0, t = 0;
    for (let w = 0; w < 7; w++) { n += cell[w * 24 + h] ?? 0; t += times[w * 24 + h] ?? 0; }
    return { h, v: t ? n / t : null };
  });
  const peak = ofDay.reduce((a, b) => ((b.v ?? 0) > (a?.v ?? 0) ? b : a), null);

  const unit = { users: 'users', new: 'new installs', returning: 'returning users' }[metric];
  let cols, how, title;
  if (view === 'hour' && one) {
    const day = to, prior = plus(day, -1), compare = kept(prior, 0);
    title = `${METRICS[metric]} by the hour, ${say(LONG, day)}`;
    cols = Array.from({ length: 24 }, (_, h) => ({ name: hourName(h), short: at(h), v: kept(day, h) ? value(byHour[day + h], metric) : null, was: compare ? value(byHour[prior + h], metric) : null, part: day === today && h === hour }));
    how = { bars: true, whole: true, words: unit, wasWords: 'the day before' };
  } else if (view === 'hour') {
    title = `${METRICS[metric]} by the hour, on an average day`;
    cols = ofDay.map(({ h, v }) => ({ name: hourName(h), short: at(h), v, local: (((h * 60 + ahead) % 1440) + 1440) % 1440 })).sort((a, b) => a.local - b.local);
    how = { bars: true, words: `${unit} a day` };
  } else if (view === 'month') {
    title = `${METRICS[metric]} by month`;
    cols = months.slice(-24).map((r) => ({ name: say(MONTH, r.name + '-01'), short: say(MONTH, r.name + '-01').replace(/^(\w{3})\w*/, '$1'), v: value(r, metric), part: r.name === today.slice(0, 7), row: r, href: link({ range: '', from: r.name + '-01', to: plus(plus(r.name + '-28', 4).slice(0, 8) + '01', -1), view: 'day' }) }));
    how = { bars: true, whole: true, words: { users: 'unique users', new: 'new installs', returning: 'who had it before' }[metric] };
  } else {
    title = `${METRICS[metric]} by day`;
    // The day as many days before the first as this one is after it: only once there was counting.
    const shift = span(before.from, before.to) && plus(from, -span(from, to)) === before.from ? span(from, to) : 0;
    cols = Array.from({ length: span(from, to) }, (_, i) => plus(from, i)).map((day) => ({ day, name: say(LONG, day), short: say(SHORT, day), v: value(byDay[day], metric), was: shift ? value(byDay[plus(day, -shift)], metric) : null, part: day === today, row: byDay[day] ?? { users: 0, new: 0 }, href: single(day) }));
    how = { whole: true, words: unit, wasWords: `${shift} days earlier` };
  }
  const noHours = view === 'hour' && cols.every((c) => c.v == null);
  const showsWas = cols.some((c) => c.was != null);
  const byHours = view === 'hour';
  const numbers = byHours
    ? `<tr><th>Hour<th>${METRICS[metric]}${showsWas ? '<th>The day before' : ''}</tr>${cols.map((c) => `<tr><td>${c.name}<td>${c.v == null ? '–' : avg(c.v)}${showsWas ? `<td>${avg(c.was)}` : ''}</tr>`).join('')}`
    : `<tr><th>${view === 'month' ? 'Month<th>Unique users' : 'Day<th>Users'}<th>New installs<th>${view === 'month' ? 'Had it before' : 'Returning'}</tr>${[...cols].reverse().map((c) => `<tr><td><a href="${esc(c.href)}">${c.name}</a><td>${num(c.row.users)}<td>${num(c.row.new)}<td>${num(c.row.users - c.row.new)}</tr>`).join('')}`;

  // Weekdays and hours as the clock here has them: an evening here can be the next day there.
  const heat = [], minutes = ((ahead % 60) + 60) % 60;
  for (const k of Object.keys(times).map(Number)) {
    const local = ((k * 60 + ahead) % 10080 + 10080) % 10080;
    heat[((Math.floor(local / 1440) + 6) % 7) * 24 + Math.floor((local % 1440) / 60)] = (cell[k] ?? 0) / times[k];
  }
  const hottest = Math.max(0, ...heat.filter((v) => v != null));

  const list = (title, key) => {
    const all = Object.values(groups.reduce((all, r) => {
      const g = all['=' + r[key]] ??= { name: r[key], users: 0, new: 0, before: 0, month: 0 };
      for (const k of ['users', 'new', 'before', 'month']) g[k] += r[k];
      return all;
    }, {})).filter((g) => g.users || g.new || g.month).sort((a, b) => b.users - a.users || b.month - a.month);
    const top = Math.max(1, ...all.map((g) => g.users)), total = sum(all, 'users') || 1;
    // Today against all of yesterday would only say that today isn't over.
    const compare = nBefore && from !== today;
    return `<section><h2>${title} <span style="color:var(--soft);font-weight:400">${num(all.length)}</span></h2><div class=scroll><table class=list><tr><th>Name<th>${nFull === 1 ? 'Users' : 'Users a day'}<th>Share${compare ? '<th>Change' : ''}<th>New<th>${say(MONTH, month + '-01').slice(0, 3)} unique</tr>${all.map((g) =>
      `<tr><td style="--w:${(g.users / top * 100).toFixed(1)}%"><a href="${esc(link({ [key]: g.name }))}" title="Show only ${esc(NAMES[key](g.name))}">${esc(NAMES[key](g.name))}</a><td>${avg(g.users / nFull)}<td>${Math.round(g.users / total * 100)}%${compare ? `<td>${change(g.users / nFull, g.before / nBefore) || 'new'}` : ''}<td>${num(g.new)}<td>${num(g.month)}</tr>`).join('') || `<tr><td colspan=${compare ? 6 : 5}>Nothing yet</tr>`}</table></div></section>`;
  };

  const tile = (m, n, words) => `<a href="${esc(link({ metric: m }))}"${m === metric ? ' class=on aria-current=true' : ''}><span class=t>${words}</span><b>${n}</b>${compared(m)}</a>`;
  const daily = (m) => avg(over(from, full, m) / nFull);
  const chips = Object.entries(only).filter(([, v]) => v).map(([k, v]) => `<a class=chip href="${esc(link({ [k]: '' }))}" aria-label="Remove the filter ${esc(NAMES[k](v))}">${esc(NAMES[k](v))} <span aria-hidden=true>×</span></a>`).join('');
  const keep = Object.entries({ metric, view: view === 'hour' && one ? '' : view, ...only }).filter(([, v]) => v).map(([k, v]) => `<input type=hidden name=${k} value="${esc(v)}">`).join('');
  const since = hourly && say(LONG, hourly.day), nowHour = byHour[today + hour];
  const about = `Hours are in ${esc(zoneName)} time. A device counts once a day, the first time it is opened.${since ? ` Hours are counted since ${since}.` : ''}${ahead ? ` Days are counted in UTC, so each one starts at ${at(0)} here.` : ' Days are UTC.'}`;

  return `${head('Watchly analytics', 'users', PAGE, live)}<div class=top><h1>Analytics</h1><small>Updated ${clock(Math.floor(now / 6e4) + ahead)}${live ? ', and every 5 minutes' : ''}</small><a class=chip href="${esc(link({}))}">Refresh</a><a class=chip href="${esc(link({ csv: '1' }))}" download>Export CSV</a></div>
<div class=pick><div class=seg role=group aria-label="Days shown">${RANGES.map(([id, words]) => `<a href="${esc(stretch(id, { view: ['today', 'yesterday'].includes(id) || one ? '' : view }))}"${id === range ? ' class=on aria-current=true' : ''}>${words}</a>`).join('')}</div>
<form>${keep}<input type=date name=from value="${from}" min="${d.first}" max="${today}" aria-label="First day" required>–<input type=date name=to value="${to}" min="${d.first}" max="${today}" aria-label="Last day" required><button>Show</button></form>
${one ? `<div class=seg>${from > d.first ? `<a href="${esc(single(plus(from, -1)))}">‹ Day before</a>` : ''}${from < today ? `<a href="${esc(single(plus(from, 1)))}">Day after ›</a>` : ''}</div>` : ''}${chips}</div>
<div class=kpi>${tile('users', daily('users'), nFull > 1 ? 'Users a day' : 'Users')}${tile('new', num(over(from, to, 'new')), 'New installs')}${tile('returning', daily('returning'), nFull > 1 ? 'Returning a day' : 'Returning users')}
<div><span class=t>Unique users</span><b>${num(sum(groups, 'month'))}</b>in ${say(MONTH, month + '-01')}${month === today.slice(0, 7) ? ', so far' : ''}</div>
<div><span class=t>Busiest hour</span><b>${peak ? at(peak.h) : '–'}</b>${peak ? `${avg(peak.v)} ${unit}${one ? '' : ' a day'}` : 'no hours counted here'}</div>
<div><span class=t>This hour</span><b>${num(nowHour?.users ?? 0)}</b>first opened today since ${at(hour)}</div></div>
<section><div class=bar1><h2>${title}</h2><div class=key>${showsWas ? `<span>${one ? 'This day' : 'These days'}</span><span class=p>${one ? 'The day before' : `The ${span(from, to)} days before`}</span>` : ''}</div>
<div class=seg role=group aria-label="Graph by">${Object.entries(VIEWS).map(([id, words]) => `<a href="${esc(id === 'day' && one ? stretch('30d', { view: 'day' }) : link({ view: id }))}"${id === view ? ' class=on aria-current=true' : ''}>${words}</a>`).join('')}</div></div>
${noHours ? `<p>No hours for ${one ? 'this day' : 'these days'}. They are counted ${since ? `since ${since}, ${at(hourly.hour)}` : 'from the next user on'}; before that only the day was kept.</p>` : cols.length ? chart(cols, how) : '<p>Nothing yet</p>'}
${byHours ? (one ? `<p class=note>${about}</p>` : '') : `<p class=note>Choose a ${view} in the graph to see its ${view === 'day' ? 'hours' : 'days'}.</p>`}
<details id=numbers><summary>Show the numbers</summary><div class=scroll><table>${numbers}</table></div></details></section>
${one ? '' : `<section class=wide><h2>When people open Watchly</h2><p>${METRICS[metric]} in an average hour. ${about}</p>
<div class=heat><div><span></span>${Array.from({ length: 24 }, (_, h) => `<span>${h % 3 ? '' : clock(h * 60 + minutes)}</span>`).join('')}${DAYS.map((day, w) => `<span>${day.slice(0, 3)}</span>${Array.from({ length: 24 }, (_, h) => {
    const v = heat[w * 24 + h];
    return v == null ? `<i class=none data-tip="${day}, ${clock(h * 60 + minutes)}|Not counted yet"></i>` : `<i style="--p:${hottest ? Math.round(v / hottest * 100) : 0}%" data-tip="${day}, ${clock(h * 60 + minutes)}|${avg(v)} ${unit}"></i>`;
  }).join('')}`).join('')}</div></div><div class=scale>Fewer<i></i>More</div></section>`}
<div class=two>${list('Countries', 'country')}<div>${list('Apps', 'app')}${list('Versions', 'version')}</div></div>
<p style="margin-top:16px">A user is one device. Averages leave out today, which isn’t over. No device can be told from another, so unique users are known for a day or a month, not for other stretches.</p></main></html>`;
}
