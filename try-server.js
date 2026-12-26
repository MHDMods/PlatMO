// A small server with two people and a few messages in it, for trying the app out on GitHub (see on-github.sh). It keeps running.
const { spawn } = require('child_process'), fs = require('fs'), path = require('path'), os = require('os');
const server = path.join(__dirname, '..', '..', '..', '0.0.30.3', 'server'), W = require(path.join(server, 'node_modules', 'ws'));
const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'platmo-try-')), P = +process.env.PORT || 3000, B = 'http://127.0.0.1:' + P, wait = (ms) => new Promise((r) => setTimeout(r, ms));
const cfg = path.join(dir, 'config.json'); fs.writeFileSync(cfg, JSON.stringify({ name: 'Try', port: P, https: 'off', dataDir: path.join(dir, 'data'), privateMode: false, requireEmail: false, signup: { puzzle: false }, panel: { enabled: false }, publicDir: path.join(dir, 'public') })); fs.mkdirSync(path.join(dir, 'public')); fs.writeFileSync(path.join(dir, 'public', 'index.html'), 'try'); // the website isn't needed here
const run = spawn(process.execPath, [path.join(server, 'server.js')], { env: { ...process.env, CONFIG: cfg, AUTH_RATE: '1000' }, stdio: 'inherit' }); run.on('exit', (c) => process.exit(c || 1));
for (const s of ['SIGINT', 'SIGTERM']) process.on(s, () => { run.kill(); process.exit(); });

async function person(name) {
  const r = await (await fetch(B + '/api/register', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ u: name, p: 'long-password' }) })).json(); if (!r.k) throw Error('register: ' + JSON.stringify(r));
  const w = new W(B.replace('http', 'ws') + '/ws'), box = []; w.cmd = (o) => w.send(JSON.stringify(o)); w.on('message', (d, bin) => { if (!bin) box.push(JSON.parse(d)); });
  w.next = async (t) => { for (let i = 0; i < 200; i++) { const j = box.findIndex((m) => m.t === t); if (j >= 0) return box.splice(j, 1)[0]; await wait(50); } throw Error('no ' + t + ' ' + JSON.stringify(box.filter((m) => m.t === 'err'))); };
  await new Promise((ok) => w.on('open', ok)); w.cmd({ t: 'auth', k: r.k }); w.me = (await w.next('ready')).me; return w;
}
(async () => {
  for (let i = 0; ; i++) { try { await fetch(B + '/api/info'); break; } catch (e) { if (i > 60) throw e; await wait(500); } }
  const ben = await person('ben'), ana = await person('ana');
  ben.cmd({ t: 'mksrv', n: 'Try Server' }); const s = (await ben.next('srv')).s; ana.cmd({ t: 'join', k: s.k }); await ana.next('srv');
  const text = s.ch.find((c) => !c.k); if (!s.ch.some((c) => c.k === 'v')) { ben.cmd({ t: 'mkch', s: s.i, n: 'Voice', k: 'v' }); await ben.next('chmade'); }
  ben.cmd({ t: 'send', c: text.i, x: 'Welcome! This is **bold**, this is `code`, and these are emojis: 😀 🎉 **🔥 ❤️** 👍🏽' }); await wait(300);
  ana.cmd({ t: 'send', c: text.i, x: 'A longer message, to see how the lines break on a narrow screen and whether the pictures and names stay where they belong.' }); await wait(300);
  ben.cmd({ t: 'send', c: text.i, x: 'مرحبا، هذه رسالة بالعربية' }); await wait(500); ana.close();
  setInterval(() => ben.cmd({ t: 'ping', n: Date.now() }), 20000); console.log('TRY-SERVER ready');
})().catch((e) => { console.error('TRY-SERVER ' + e.message); run.kill(); process.exit(1); });
