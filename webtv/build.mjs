// Stages the TV packages in dist/: dist/tizen (a Samsung web app with its torrent service, from app/, service/
// and samsung/) and dist/webos/app + dist/webos/service (an LG app and its JS service, from app/, service/, lg/). Then:
//   Samsung: tizen package -t wgt -s <your certificate profile> -- dist/tizen
//   LG:      node build.mjs ipk <release tag> (below)
import { build, transformSync } from 'esbuild';
import { cpSync, existsSync, mkdirSync, readdirSync, renameSync, rmSync, writeFileSync, readFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { createRequire } from 'node:module';
import { createHash } from 'node:crypto';
import { execSync } from 'node:child_process';
import { rootCertificates } from 'node:tls';
import ts from 'typescript';

// The keys, as the Android builds read them: tv/.env, then mobile/.env, at build time — into app/keys.js,
// which Git ignores, never into the source. From a worktree, the main checkout's .env files are found going up.
const NAMES = ['TMDB_KEY', 'SIMKL_CLIENT_ID', 'MDBLIST_CLIENT_ID', 'ANILIST_CLIENT_ID', 'PARTY_URL', 'SUBDL_KEY'];
function envFiles() {
  for (let d = resolve('..'); ; d = dirname(d)) {
    const files = ['tv/.env', 'mobile/.env'].map(f => join(d, f)).filter(existsSync);
    if (files.length || dirname(d) === d) return files;
  }
}
const lines = envFiles().flatMap(f => readFileSync(f, 'utf8').split(/\r?\n/)).map(l => l.trim());
const keys = {};
NAMES.forEach(n => { const l = lines.find(x => x.startsWith(n + '=')); if (l) keys[n] = l.slice(n.length + 1).trim(); });
const version = JSON.parse(readFileSync('package.json', 'utf8')).version;
writeFileSync('app/keys.js', '// Written by build.mjs from the .env files; never committed.\nvar KEYS = ' + JSON.stringify(Object.assign({ VERSION: version }, keys)) + ';\n');
console.log('keys: ' + (Object.keys(keys).join(', ') || 'none found'));

// app/plugins.html, which Git ignores too: the page plugins run behind (sandbox/), whole in one file as its own origin can
// load no other. Its script is frame.js; what a plugin's worker is made of goes in as text: worker.js with its HTML parser,
// and the Android apps' own world.js and crypto-js.js. The CSP: scripts of its own, and no connection to anywhere.
const ANDROID_PLUGINS = '../tv/core/src/main/resources/plugins/', text = f => readFileSync(f, 'utf8');
const bundled = await build({ entryPoints: ['sandbox/worker.js'], bundle: true, write: false, format: 'iife', target: 'chrome56', minify: true, legalComments: 'none', logLevel: 'warning' });
const parts = { worker: bundled.outputFiles[0].text, world: transformSync(text(ANDROID_PLUGINS + 'world.js'), { target: 'chrome56', minifyWhitespace: true }).code, crypto: transformSync(text(ANDROID_PLUGINS + 'crypto-js.js'), { target: 'chrome56', minifyWhitespace: true }).code };
writeFileSync('app/plugins.html', `<!DOCTYPE html>
<!-- Written by build.mjs; never committed. world.js is from NuvioMobile (GPL-3.0). htmlparser2 and dom-serializer: MIT;
css-select, domutils, domhandler, css-what, nth-check, entities, domelementtype: BSD-2-Clause; boolbase: ISC. crypto-js:
${text(ANDROID_PLUGINS + 'crypto-js.LICENSE').replace(/--+/g, '')}-->
<html><head><meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline' 'unsafe-eval' blob:; worker-src blob:; child-src blob:">
<script>${transformSync('const PARTS = ' + JSON.stringify(parts) + ';\n' + text('sandbox/frame.js'), { target: 'chrome56', charset: 'utf8' }).code.replace(/<\/(script)/gi, '<\\/$1').replace(/<!--/g, '<\\!--')}</script>
</head><body></body></html>
`);
if (process.argv[2] === 'keys') process.exit(0);

rmSync('dist', { recursive: true, force: true });

// The service, one file with its dependencies. Tizen 5.5 runs Node 4, so it is lowered as far as esbuild goes;
// webOS 4+ runs Node 8. The MKV subtitle reader needs more than Node 4: Samsung's AVPlay reads those tracks itself.
// torrent-stream goes in with Watchly's edits (service/patch.js).
const { patch, FILES } = createRequire(import.meta.url)('./service/patch.js');
const requests = { name: 'torrent-stream-patch', setup(b) {
  b.onLoad({ filter: FILES }, a => ({ contents: patch(readFileSync(a.path, 'utf8'), a.path), loader: 'js' }));
} };
// The sound converter (service/audio/) is written in async functions, which esbuild can't lower to Node 4: TypeScript does.
const lowered = { name: 'sound-converter-es5', setup(b) {
  b.onLoad({ filter: /[\\/]service[\\/]audio[\\/][^\\/]+\.js$/ }, a => ({ loader: 'js', contents: ts.transpileModule(readFileSync(a.path, 'utf8'), {
    fileName: a.path, compilerOptions: { allowJs: true, target: ts.ScriptTarget.ES5, module: ts.ModuleKind.CommonJS, downlevelIteration: true } }).outputText }));
} };
async function service(entry, out, external, target) {
  // What the converter gives the app to run: its worker and FFmpeg, with their licences.
  cpSync('service/audio/dts', join(dirname(out), 'dts'), { recursive: true });
  await build({ entryPoints: [entry], outfile: out, bundle: true, platform: 'node', target, format: 'cjs', external, logLevel: 'warning', plugins: target === 'node4' ? [requests, lowered] : [requests],
    // Node 4 has these (the bundle runs strict); esbuild only refuses to rewrite them.
    banner: { js: "'use strict';" }, supported: target === 'node4' ? { 'const-and-let': true, class: true, 'for-of': true } : {} });
}

// The app (app/) and the torrent service (service/) are both TVs'; samsung/ and lg/ hold what is each one's own:
// its service entry and its manifest, whose version is package.json's.
// serve.json is the desktop test server's (no caching), not the TVs'.
const appOnly = { recursive: true, filter: s => !/serve\.json$|\.js$|\.css$|index\.html$/.test(s) };
// The scripts go in as one, in index.html's order and with their comments and spaces gone: a TV reads and parses all of
// them before it draws anything. They share their top-level names, so those stay; target: what the oldest set runs.
const small = (code, loader) => transformSync(code, { loader, minify: true, target: 'chrome56', charset: 'utf8' }).code;
const html = readFileSync('app/index.html', 'utf8');
const TAG = /[ \t]*<script src="([^"]+)"><\/script>\r?\n/g;
const source = [...html.matchAll(TAG)].map(m => readFileSync('app/' + m[1], 'utf8')).join('\n;');
const css = small(readFileSync('app/style.css', 'utf8'), 'css');
// The room flex gaps give, for a Chrome before 84 (core.js's NO_GAP).
const gaps = small(createRequire(import.meta.url)('./gap.js').gapCss(readFileSync('app/style.css', 'utf8'), source), 'css');
const js = small("'use strict';\nconst GAP_CSS = " + JSON.stringify(gaps) + ';\n' + source, 'js');
// The words: app/i18n's, and after them the phrases only the Android apps' lists have, so one added there is not translated
// twice. A line of any list is the same line of en.txt's; served from app/ (a PC) the added ones show in English.
const words = (dir, tag) => readFileSync(`${dir}/${tag}.txt`, 'utf8').replace(/\r/g, '').replace(/\n$/, '').split('\n');
const ANDROID_WORDS = '../tv/core/src/main/assets/i18n', straight = s => s.replace(/’/g, '\'');
const known = new Set(words('app/i18n', 'en').map(straight)), added = words(ANDROID_WORDS, 'en').map((s, i) => known.has(straight(s)) ? -1 : i).filter(i => i >= 0);
function i18n(to) {
  readdirSync('app/i18n').map(f => f.replace(/\.txt$/, '')).forEach(tag => {
    const theirs = words(ANDROID_WORDS, tag);
    if (theirs.length !== words(ANDROID_WORDS, 'en').length) throw new Error(`${ANDROID_WORDS}/${tag}.txt is not line for line en.txt`);
    writeFileSync(`${to}/i18n/${tag}.txt`, words('app/i18n', tag).concat(added.map(i => theirs[i])).join('\n') + '\n');
  });
}
function app(to) {
  cpSync('app', to, appOnly);
  // The GPL asks that a copy of it goes with the program.
  cpSync('../LICENSE', to + '/LICENSE.txt');
  cpSync('../THIRD_PARTY_NOTICES.md', to + '/THIRD_PARTY_NOTICES.md');
  i18n(to);
  writeFileSync(to + '/index.html', html.replace(TAG, '').replace('</body>', '  <script src="app.js"></script>\n</body>'));
  writeFileSync(to + '/app.js', js);
  writeFileSync(to + '/style.css', css);
}
console.log(`the app: ${js.length >> 10} KB of script, ${css.length >> 10} KB of style`);

// ---- Samsung ----
app('dist/tizen');
await service('samsung/service.js', 'dist/tizen/service/index.js', ['matroska-subtitles'], 'node4');
writeFileSync('dist/tizen/service/ca.pem', rootCertificates.join('\n')); // Mozilla's list, for its old Node (service/audio/mkv.js)
writeFileSync('dist/tizen/config.xml', readFileSync('samsung/config.xml', 'utf8').replace('version="0.0.0"', `version="${version}"`));

// ---- LG ----
const appinfo = Object.assign(JSON.parse(readFileSync('lg/appinfo.json', 'utf8')), { version });
const WEBOS_ID = appinfo.id;
app('dist/webos/app');
writeFileSync('dist/webos/app/appinfo.json', JSON.stringify(appinfo, null, 2));
await service('lg/service.js', 'dist/webos/service/index.js', ['webos-service'], 'node8');
writeFileSync('dist/webos/service/package.json', JSON.stringify({ name: WEBOS_ID + '.service', version, main: 'index.js' }, null, 2));
writeFileSync('dist/webos/service/services.json', JSON.stringify({
  id: WEBOS_ID + '.service', description: 'Watchly torrent service',
  services: [{ name: WEBOS_ID + '.service' }]
}, null, 2));
mkdirSync('dist', { recursive: true });
console.log('dist/tizen and dist/webos are ready.');

// ---- LG .ipk for a GitHub release, and its entry in the webOS Homebrew Channel repository ----
//   node build.mjs ipk v2.6.0  →  dist/Beta-Watchly-lg-v<version>.ipk to upload to that release, and lg/webosbrew/apps.json.
// Homebrew Channel → Settings → Repositories: https://raw.githubusercontent.com/sammyZi/Watchly/main/webtv/lg/webosbrew/apps.json
// Bump package.json's version for each release, or TVs that have it aren't offered the update.
if (process.argv[2] === 'ipk') {
  const tag = process.argv[3];
  if (!tag) throw new Error('Give the release tag: node build.mjs ipk v2.6.0');
  // LG's packager, from npm's cache: --no-minify, as its minifier doesn't take the app's ES2017.
  execSync('npx --yes -p @webos-tools/cli@3.2.6 ares-package --no-minify -o dist dist/webos/app dist/webos/service', { stdio: 'inherit' });
  const ipk = `Beta-Watchly-lg-v${version}.ipk`; // as the release's other files: Watchly-<platform>-v<version>…, "Beta-" first until it is out of beta
  renameSync(`dist/${WEBOS_ID}_${version}_all.ipk`, `dist/${ipk}`);
  const bytes = readFileSync(`dist/${ipk}`);
  const raw = 'https://raw.githubusercontent.com/sammyZi/Watchly/main/webtv/';
  const about = 'Watchly for LG TVs: films, series and anime, streamed by its own torrent service.';
  const manifest = {
    id: WEBOS_ID, version, type: 'web', title: 'Watchly', appDescription: about, iconUri: raw + 'app/img/icon-130.png',
    sourceUrl: 'https://github.com/sammyZi/Watchly', rootRequired: false,
    ipkUrl: `https://github.com/sammyZi/Watchly/releases/download/${tag}/${ipk}`,
    ipkHash: { sha256: createHash('sha256').update(bytes).digest('hex') }, ipkSize: bytes.length
  };
  writeFileSync('lg/webosbrew/apps.json', JSON.stringify({
    paging: { page: 1, count: 1, maxPage: 1, itemsTotal: 1 },
    packages: [{ id: WEBOS_ID, title: 'Watchly', iconUri: manifest.iconUri, manifest, pool: 'main', shortDescription: about }]
  }, null, 2) + '\n');
  // Samsung's file, unsigned: each TV takes only a certificate made for it, which the installer on the viewer's PC adds.
  const wgt = `Beta-Watchly-samsung-v${version}.wgt`;
  execSync(`python -m zipfile -c ../${wgt} ${readdirSync('dist/tizen').join(' ')}`, { cwd: 'dist/tizen', stdio: 'inherit' });
  console.log(`dist/${ipk} (${bytes.length} bytes), dist/${wgt} and lg/webosbrew/apps.json are ready: upload both to ${tag}, then commit apps.json.`);
}
