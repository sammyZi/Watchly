// Stages the TV packages in dist/: dist/tizen (a Samsung web app with its torrent service) and
// dist/webos/app + dist/webos/service (an LG app and its JS service). Then:
//   Samsung: tizen package -t wgt -s <your certificate profile> -- dist/tizen
//   LG:      node build.mjs ipk <release tag> (below)
import { build } from 'esbuild';
import { cpSync, existsSync, mkdirSync, renameSync, rmSync, writeFileSync, readFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { createRequire } from 'node:module';
import { createHash } from 'node:crypto';
import { execSync } from 'node:child_process';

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
writeFileSync('app/keys.js', '// Written by build.mjs from the .env files; never committed.\nvar KEYS = ' + JSON.stringify(keys) + ';\n');
console.log('keys: ' + (Object.keys(keys).join(', ') || 'none found'));
if (process.argv[2] === 'keys') process.exit(0);

const version = JSON.parse(readFileSync('package.json', 'utf8')).version;
rmSync('dist', { recursive: true, force: true });

// The service, one file with its dependencies. Tizen 5.5 runs Node 4, so it is lowered as far as esbuild goes;
// webOS 4+ runs Node 8. The MKV subtitle reader needs more than Node 4: Samsung's AVPlay reads those tracks itself.
// torrent-stream goes in with Watchly's edits (service/patch.js).
const { patch, FILES } = createRequire(import.meta.url)('./service/patch.js');
const requests = { name: 'torrent-stream-patch', setup(b) {
  b.onLoad({ filter: FILES }, a => ({ contents: patch(readFileSync(a.path, 'utf8'), a.path), loader: 'js' }));
} };
async function service(entry, out, external, target) {
  await build({ entryPoints: [entry], outfile: out, bundle: true, platform: 'node', target, format: 'cjs', external, logLevel: 'warning', plugins: [requests],
    // Node 4 has these (the bundle runs strict); esbuild only refuses to rewrite them.
    banner: { js: "'use strict';" }, supported: target === 'node4' ? { 'const-and-let': true, class: true, 'for-of': true } : {} });
}

// ---- Samsung ----
const TIZEN_ID = 'WatchlyTV0';
// serve.json is the desktop test server's (no caching), not the TVs'.
const appOnly = { recursive: true, filter: s => !s.endsWith('serve.json') };
cpSync('app', 'dist/tizen', appOnly);
await service('service/tizen.js', 'dist/tizen/service/index.js', ['matroska-subtitles'], 'node4');
writeFileSync('dist/tizen/config.xml', `<?xml version="1.0" encoding="UTF-8"?>
<widget xmlns="http://www.w3.org/ns/widgets" xmlns:tizen="http://tizen.org/ns/widgets" id="http://watchly.tv/tizen" version="${version}" viewmodes="maximized">
  <tizen:application id="${TIZEN_ID}.Watchly" package="${TIZEN_ID}" required_version="5.5"/>
  <tizen:service id="${TIZEN_ID}.Torrent" auto-restart="false" on-boot="false">
    <tizen:content src="service/index.js"/>
    <tizen:name>Watchly torrent service</tizen:name>
    <tizen:description>Streams torrents to the player over loopback</tizen:description>
  </tizen:service>
  <content src="index.html"/>
  <icon src="img/icon-130.png"/>
  <name>Watchly</name>
  <feature name="http://tizen.org/feature/screen.size.normal.1080.1920"/>
  <access origin="*" subdomains="true"/>
  <tizen:privilege name="http://tizen.org/privilege/internet"/>
  <tizen:privilege name="http://tizen.org/privilege/tv.inputdevice"/>
  <tizen:privilege name="http://tizen.org/privilege/application.launch"/>
  <tizen:privilege name="http://developer.samsung.com/privilege/avplay"/>
  <tizen:setting screen-orientation="landscape" context-menu="disable" background-support="enable" encryption="disable" install-location="auto" hwkey-event="enable"/>
  <tizen:profile name="tv-samsung"/>
</widget>
`);

// ---- LG ----
const WEBOS_ID = 'com.watchly.tv';
cpSync('app', 'dist/webos/app', appOnly);
writeFileSync('dist/webos/app/appinfo.json', JSON.stringify({
  id: WEBOS_ID, version, vendor: 'Watchly', type: 'web', main: 'index.html', title: 'Watchly',
  icon: 'img/icon-80.png', largeIcon: 'img/icon-130.png', resolution: '1920x1080', disableBackHistoryAPI: true
}, null, 2));
await service('service/webos.js', 'dist/webos/service/index.js', ['webos-service'], 'node8');
writeFileSync('dist/webos/service/package.json', JSON.stringify({ name: WEBOS_ID + '.service', version, main: 'index.js' }, null, 2));
writeFileSync('dist/webos/service/services.json', JSON.stringify({
  id: WEBOS_ID + '.service', description: 'Watchly torrent service',
  services: [{ name: WEBOS_ID + '.service' }]
}, null, 2));
mkdirSync('dist', { recursive: true });
console.log('dist/tizen and dist/webos are ready.');

// ---- LG .ipk for a GitHub release, and its entry in the webOS Homebrew Channel repository ----
//   node build.mjs ipk v2.6.0  →  dist/Watchly-lg-v<version>.ipk to upload to that release, and webosbrew/apps.json.
// Homebrew Channel → Settings → Repositories: https://raw.githubusercontent.com/sammyZi/Watchly/main/webtv/webosbrew/apps.json
// Bump package.json's version for each release, or TVs that have it aren't offered the update.
if (process.argv[2] === 'ipk') {
  const tag = process.argv[3];
  if (!tag) throw new Error('Give the release tag: node build.mjs ipk v2.6.0');
  // LG's packager, from npm's cache: --no-minify, as its minifier doesn't take the app's ES2017.
  execSync('npx --yes -p @webos-tools/cli@3.2.6 ares-package --no-minify -o dist dist/webos/app dist/webos/service', { stdio: 'inherit' });
  const ipk = `Watchly-lg-v${version}.ipk`; // as the release's other files: Watchly-<platform>-v<version>…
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
  mkdirSync('webosbrew', { recursive: true });
  writeFileSync('webosbrew/apps.json', JSON.stringify({
    paging: { page: 1, count: 1, maxPage: 1, itemsTotal: 1 },
    packages: [{ id: WEBOS_ID, title: 'Watchly', iconUri: manifest.iconUri, manifest, pool: 'main', shortDescription: about }]
  }, null, 2) + '\n');
  console.log(`dist/${ipk} (${bytes.length} bytes) and webosbrew/apps.json are ready: upload the .ipk to ${tag}, then commit apps.json.`);
}
