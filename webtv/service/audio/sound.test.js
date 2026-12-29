// FFMPEG=<path to ffmpeg> node service/audio/sound.test.js — films with DTS, TrueHD and FLAC sound go through the
// service and its FFmpeg worker, and what comes out is decoded and held against the original: is every beep there, and
// on time — from the start, after a jump, and after a jump made Samsung's way?
// Name one film (dts.mkv, truehd.mkv, flac.mkv, two.mkv) to try only it. SERVICE=<a built service/index.js> NODE=<an old node> tries a TV's package on the Node it runs on.
'use strict';
const assert = require('assert');
const { spawn, spawnSync } = require('child_process');
const fs = require('fs');
const http = require('http');
const os = require('os');
const path = require('path');
const { Worker, isMainThread, parentPort, workerData } = require('worker_threads');

if (!isMainThread && workerData.fetcher) {
  // The far side of the worker's blocking requests.
  parentPort.on('message', async ({ method, url, body, flag, port }) => {
    let status = 0, data = new ArrayBuffer(0);
    try { const r = await fetch(url, { method, body }); status = r.status; data = await r.arrayBuffer(); } catch (e) { /* 0 */ }
    port.postMessage({ status, data });
    Atomics.store(flag, 0, 1);
    Atomics.notify(flag, 0);
  });
} else if (!isMainThread) runWorker();
else main().then(() => process.exit(0), e => { console.error(e); process.exit(1); });

/** dts/worker.js as a browser runs it: importScripts, blocking XMLHttpRequest, postMessage. */
function runWorker() {
  const vm = require('vm'), { MessageChannel, receiveMessageOnPort } = require('worker_threads');
  const fetcher = new Worker(__filename, { workerData: { fetcher: true } });
  const ask = (method, url, body) => {
    const flag = new Int32Array(new SharedArrayBuffer(4)), { port1, port2 } = new MessageChannel();
    fetcher.postMessage({ method, url, body, flag, port: port2 }, [port2]);
    Atomics.wait(flag, 0, 0);
    return receiveMessageOnPort(port1).message;
  };
  const g = globalThis;
  g.self = g;
  g.location = { href: 'http://127.0.0.1/' };
  g.WorkerGlobalScope = function () {};
  delete g.process; // else FFmpeg's loader takes this for Node
  g.XMLHttpRequest = function () {
    this.open = (m, u) => { this.m = m; this.u = u; };
    this.send = body => {
      const r = ask(this.m, this.u, body && body.slice());
      this.status = r.status;
      this.response = r.data;
      if (this.responseType !== 'arraybuffer') this.responseText = Buffer.from(r.data).toString();
    };
  };
  g.importScripts = u => vm.runInThisContext(Buffer.from(ask('GET', u).data).toString());
  g.postMessage = m => parentPort.postMessage(m);
  vm.runInThisContext(fs.readFileSync(path.join(__dirname, 'dts/worker.js'), 'utf8'));
  parentPort.on('message', data => g.onmessage({ data }));
}

async function main() {
  const FF = process.env.FFMPEG;
  if (!FF) return console.log('skipped: say where ffmpeg is with FFMPEG=');
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'watchly-sound-')), at = n => path.join(dir, n);
  const ff = (...a) => {
    const r = spawnSync(FF, ['-hide_banner', '-nostdin', ...a], { maxBuffer: 1 << 28 });
    return { ok: r.status === 0, out: r.stdout, err: String(r.stderr) };
  };
  // A burst of noise on each second, in six channels, the picture beside it: between them digital silence for 10 s, which
  // TrueHD and FLAC pack into nearly nothing, then a film's quiet.
  const beep = "aevalsrc='" + [0, 1, 2, 3, 4, 5].map(c => `(random(${c})-0.5)*if(lt(mod(t,1),0.1),0.8,gt(t,10)*0.004)`).join('|') + "':c=5.1:s=48000:d=40";
  const film = (name, sound, more) => {
    const r = ff('-v', 'error', '-y', '-f', 'lavfi', '-i', 'testsrc2=s=320x180:r=24:d=40', '-f', 'lavfi', '-i', beep, '-map', '0', '-map', '1', ...(more || []),
      '-c:v', 'libx264', '-preset', 'ultrafast', '-g', '48', '-b:v', '800k', ...sound, at(name));
    assert(r.ok, r.err);
  };
  film('dts.mkv', ['-c:a', 'dca', '-strict', '-2', '-ac', '6', '-b:a', '1509k']);
  film('truehd.mkv', ['-c:a', 'truehd', '-strict', '-2', '-ac', '6']);
  film('flac.mkv', ['-c:a', 'flac', '-ac', '2']);
  film('two.mkv', ['-c:a:0', 'dca', '-c:a:1', 'aac', '-strict', '-2', '-ac', '2', '-b:a', '768k', '-metadata:s:a:0', 'language=eng', '-metadata:s:a:1', 'language=jpn', '-metadata:s:a:1', 'title=Original'], ['-map', '1']);

  const web = http.createServer((req, res) => {
    const f = at(path.basename(req.url)), size = fs.statSync(f).size, m = /bytes=(\d+)-(\d*)/.exec(req.headers.range), a = Number(m[1]), b = Math.min(size - 1, m[2] ? Number(m[2]) : size - 1);
    res.writeHead(206, { 'Content-Range': `bytes ${a}-${b}/${size}`, 'Content-Length': b - a + 1 });
    fs.createReadStream(f, { start: a, end: b }).pipe(res);
  });
  await new Promise(r => web.listen(0, '127.0.0.1', r));
  const src = n => encodeURIComponent('http://127.0.0.1:' + web.address().port + '/' + n);

  const PORT = Number(process.env.WATCHLY_PORT) || 6993, base = 'http://127.0.0.1:' + PORT;
  const entry = path.resolve(process.env.SERVICE || path.join(__dirname, '../server.js'));
  // An LG's own module, for its package; Samsung's is started by its onStart.
  fs.mkdirSync(at('node_modules/webos-service'), { recursive: true });
  fs.writeFileSync(at('node_modules/webos-service/index.js'), 'module.exports = function () { this.register = function (n, f) { if (n === "start") f({ respond: function () {} }); }; };');
  fs.writeFileSync(at('start.js'), 'var s = require(' + JSON.stringify(entry) + '); if (s.onStart) s.onStart(); else if (s.start) s.start(); console.log("node " + process.version);');
  const tv = spawn(process.env.NODE || process.execPath, [at('start.js')],
    { env: Object.assign({}, process.env, { WATCHLY_PORT: String(PORT), WATCHLY_CACHE: at('cache'), NODE_PATH: at('node_modules') }) });
  [tv.stdout, tv.stderr].forEach(s => s.on('data', d => process.stdout.write(d))); // not inherited: on Windows an old Node locks a shared pipe
  process.on('exit', () => { tv.kill(); fs.rmSync(dir, { recursive: true, force: true }); });
  for (let i = 0; ; i++) {
    try { await fetch(base + '/status', { signal: AbortSignal.timeout(1000) }); break; } catch (e) { assert(i < 50, 'the service did not start'); await new Promise(r => setTimeout(r, 100)); }
  }
  // A connection each: fetch keeps them, and finds them closed after ffmpeg's turn.
  const ask = (p, headers, bytes) => new Promise((done, no) => http.get(base + p, { agent: false, headers }, r => {
    const parts = [];
    let n = 0;
    r.on('data', d => { parts.push(d); n += d.length; if (bytes && n >= bytes) { done(Buffer.concat(parts)); r.destroy(); } });
    r.on('end', () => (r.statusCode < 300 ? done : no)(Buffer.concat(parts)));
    r.on('error', no);
  }).on('error', no));
  const get = p => ask(p).then(JSON.parse, e => { throw new Error(p + ': ' + e); });
  const read = (p, from, bytes) => ask(p + '/media.mkv', { Range: 'bytes=' + from + '-' }, bytes);
  /** When each beep starts, in the film's own time; -copyts keeps that after a jump. */
  const beeps = file => {
    const list = ff('-v', 'info', '-copyts', '-i', file, '-map', '0:a:0', '-af', 'aresample=async=1000,silencedetect=n=-30dB:d=0.5', '-f', 'null', '-').err;
    return (list.match(/silence_end: [\d.]+/g) || []).map(x => Number(x.slice(13)));
  };
  const onTime = (list, from, to, what) => {
    for (let s = Math.ceil(from); s <= to; s++) assert(list.some(x => Math.abs(x - s) < 0.05), `${what}: no beep at ${s} s, only ${list}`);
  };

  assert.deepStrictEqual((await get('/audio/tracks?url=' + src('two.mkv'))).tracks.map(t => [t.number, t.codec, t.language, t.name, t.channels, t.rate]),
    [[2, 'A_DTS', 'eng', '', 2, 48000], [3, 'A_AAC', 'jpn', 'Original', 2, 48000]]);
  // One of two tracks, as it is: the other out of the list and its blocks empty (0xEC, their first byte), every other
  // byte the film's own, and the same wherever a read starts.
  const one = await get('/audio/open?track=3&url=' + src('two.mkv')), whole = await read(one.path, 0), orig = fs.readFileSync(at('two.mkv'));
  assert.strictEqual(whole.length, orig.length);
  let emptied = 0;
  for (let i = 65536; i < orig.length; i++) if (whole[i] !== orig[i]) { emptied++; assert.strictEqual(whole[i], 0xec, 'byte ' + i); }
  assert(emptied > 1000, emptied + ' blocks emptied');
  fs.writeFileSync(at('one.mkv'), whole);
  const listed = ff('-i', at('one.mkv')).err, plays = ff('-v', 'error', '-xerror', '-stats', '-i', at('one.mkv'), '-fps_mode', 'passthrough', '-f', 'null', '-');
  assert(/Audio: aac/.test(listed) && !/Audio: dts/.test(listed), listed);
  assert(plays.ok && /frame= *960 /.test(plays.err) && !/matroska/.test(plays.err), plays.err.slice(-600));
  onTime(beeps(at('one.mkv')), 1, 38, 'one of two');
  for (const from of [300, 700, 70001, 1234567, orig.length - 5000]) assert((await read(one.path, from, 1000)).slice(0, 1000).equals(whole.slice(from, from + 1000)), 'a read from ' + from);
  console.log('ok: one track of two, as it is');

  for (const name of process.argv[2] ? [process.argv[2]] : ['dts.mkv', 'truehd.mkv', 'flac.mkv', 'two.mkv']) {
    for (const ahead of ['', '&ahead=60']) {
      const s = await get('/audio/open?convert=1&track=2' + ahead + '&url=' + src(name)), size = fs.statSync(at(name)).size;
      const what = name + (ahead ? ' (Samsung)' : ' (LG)');
      // The app's part (sound.js): a worker once the player has asked for sound, and where the player is.
      let g = 0, busy = false, time = 0;
      const w = new Worker(__filename, { workerData: {} });
      w.on('message', m => { if (m.type === 'generation') g = m.g; if ('ret' in m || m.error) busy = false; });
      const poll = setInterval(async () => {
        const c = await get(s.path + '/control?time=' + time).catch(() => ({ g: 0 }));
        if (c.error) console.log(what, 'error', c.error);
        if (c.g > g && !busy) { busy = true; g = c.g; w.postMessage({ base, path: s.path, g, downmix: s.downmix, format: s.format, bitrate: s.bitrate, follow: true, cpuBudget: 0.95 }); }
        time = Math.min(40, time + 2);
      }, 100);
      const t0 = Date.now(), all = await read(s.path, 0);
      assert.strictEqual(all.length, size, what + ': length');
      fs.writeFileSync(at('out.mkv'), all);
      const info = ff('-v', 'error', '-xerror', '-i', at('out.mkv'), '-f', 'null', '-');
      assert(info.ok && !info.err, what + ': ' + info.err.slice(0, 400));
      assert(/Audio: ac3/.test(ff('-i', at('out.mkv')).err));
      onTime(beeps(at('out.mkv')), 1, 38, what);
      const took = Date.now() - t0;
      // A jump: the player asks from the middle of the film.
      const from = Math.floor(size * 0.6);
      if (ahead) {
        time = 25;
        await get(s.path + '/release?g=' + (await get(s.path + '/prepare?time=25')).g);
      }
      const cut = await read(s.path, from), cluster = Buffer.from([0x1f, 0x43, 0xb6, 0x75]);
      assert.strictEqual(cut.length, size - from, what + ': length after a jump');
      fs.writeFileSync(at('cut.mkv'), Buffer.concat([all.slice(0, all.indexOf(cluster)), cut.slice(cut.indexOf(cluster))]));
      onTime(beeps(at('cut.mkv')), 32, 38, what + ' after a jump');
      clearInterval(poll);
      await get('/audio/stop?id=' + s.id);
      await w.terminate();
      console.log(`ok: ${what}, ${s.format} at ${s.bitrate} kb/s: 40 s of film in ${(took / 1000).toFixed(1)} s, and after a jump`);
    }
  }
}
