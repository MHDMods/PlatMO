// Makes platmo-iphone.zip for GitHub: only the source the iPhone app is built from. What you upload to a public project can be read by
// everyone, so settings are emptied and every file is searched for private things first. Your own files are only read.
const fs = require('fs'), path = require('path'), zlib = require('zlib'), os = require('os');
const V = '0.0.30.3', root = path.join(__dirname, '..', '..', '..'), out = path.resolve(process.argv[2] || path.join(__dirname, 'platmo-iphone.zip'));
const stop = (m) => { console.error('\n' + m); process.exit(1); }, me = 'phone app/iphone/' + V, android = 'phone app/android/' + V;
const changed = new Map(); // files of the Windows and Android apps that an iPhone needs in another way: the ones in "changed" go into the zip in their place
const read = (f) => fs.readFileSync(changed.get(f) || path.join(root, f)), json = (t) => JSON.parse(String(t).replace(/^\uFEFF/, '').replace(/^\s*\/\/.*$/gm, ''));
if (!fs.existsSync(path.join(root, V, 'client'))) stop('The folder ' + V + ' has to be next to "phone app".');

const SKIP = new Set(['node_modules', 'bin', 'obj', '.git', '.vs', 'data', 'public', 'downloads', 'models', 'dist', 'tests', 'changed']), NEVER = /(\.(db|db-wal|db-shm|pem|key|pfx|p12|crt|cer|log|user|zip|ipa|apk|exe)|^\.env.*|^server\.config\.json|google-services.*\.json|.*firebase-adminsdk.*\.json)$/i;
const files = []; const add = (dir, ok = () => true) => { for (const e of fs.readdirSync(path.join(root, dir), { withFileTypes: true })) { const f = dir + '/' + e.name; if (e.isDirectory()) { if (!SKIP.has(e.name)) add(f, ok); } else if (e.isFile() && !NEVER.test(e.name) && ok(f)) files.push(f); } };
for (const d of ['desktop/src', 'shared', 'icons']) add(V + '/client/' + d);
files.push(V + '/client/emoji.txt', V + '/client/client.config.json');
add(V + '/server', (f) => !/\/test[^/]*\.js$/.test(f)); // for trying the app out beside a real server
add(android, (f) => f.endsWith('.cs')); add(me, (f) => !/github-zip\.(bat|js)$/.test(f));

for (const [from, to] of [['client', V + '/client'], ['android', android]]) (function walk(d, t) { for (const e of fs.readdirSync(d, { withFileTypes: true })) { const f = path.join(d, e.name), n = t + '/' + e.name; if (e.isDirectory()) walk(f, n); else { changed.set(n, f); if (!files.includes(n)) files.push(n); } } })(path.join(__dirname, 'changed', from), to);

// ---------- settings: nothing about your own server ----------
const text = new Map(), hide = new Map(), keep = (what, v) => { v = String(v || '').trim().replace(/^https?:\/\//, '').replace(/\/+$/, ''); if (v.length >= 4) hide.set(v, what); };
const phone = json(read(me + '/phone.config.json')); keep('the server address', phone.server); const had = !!phone.server; phone.server = ''; phone.lockServer = false; text.set(me + '/phone.config.json', JSON.stringify(phone, null, 2) + '\n');
const client = json(read(V + '/client/client.config.json')); (function walk(o) { for (const k of Object.keys(o)) { if (o[k] && typeof o[k] === 'object') walk(o[k]); else if (typeof o[k] === 'string' && o[k] && /server$|thumbprint|certificate|pass|secret|token/i.test(k)) { keep(k, o[k]); o[k] = ''; } } })(client);
text.set(V + '/client/client.config.json', JSON.stringify(client, null, 2) + '\n');
try { // your server's settings aren't copied; they are only read here to know what must not be anywhere
  (function walk(o, at) { for (const [k, v] of Object.entries(o)) { if (v && typeof v === 'object') walk(v, at + k + '.'); else if (typeof v === 'string' && /^(smtp\.user|smtp\.from|letsEncrypt\.domain|letsEncrypt\.email)$|pass|secret|token|domain|email|(^|\.)key$|Key$/i.test(at + k)) keep(at + k, (/[^\s<>]+@[^\s<>]+/.exec(v) || [v])[0]); } })(json(read(V + '/server/server.config.json')), '');
} catch (e) { if (e.code !== 'ENOENT') stop('server.config.json is not valid (' + e.message + '). Fix it first.'); }

const who = os.userInfo().username, word = who.length >= 4 ? new RegExp('(^|[^a-z0-9])' + who.replace(/[^\w]/g, '\\$&') + '([^a-z0-9]|$)', 'i') : null, found = new Set(), all = [];
for (const f of files) {
  const b = text.has(f) ? Buffer.from(text.get(f)) : read(f); all.push([f, b]);
  for (const [v, what] of hide) if (b.includes(v)) found.add(f + ': ' + what);
  if (b.length < 5e6 && !b.includes(0)) { const t = b.toString('utf8'); if (word && word.test(t)) found.add(f + ': your Windows user name'); for (const m of t.matchAll(/[\w.+-]+@(gmail|outlook|hotmail|yahoo|icloud|proton|live)\.\w+/gi)) if (!/^(you|name|someone|test|user|me)@/i.test(m[0])) found.add(f + ': an email address'); }
}
if (found.size) stop('No zip was made. Take these out first:\n  ' + [...found].join('\n  '));
all.push(['run.sh', Buffer.from(`#!/bin/bash\nexec bash "$(dirname "$0")/${me}/on-github.sh" "$@"\n`)]);

// ---------- the zip ----------
const parts = [], list = []; let at = 0;
for (let [name, b] of all) {
  if (/\.(sh|js|cs|json|csproj|plist|yml)$/.test(name)) b = Buffer.from(b.toString('utf8').replace(/\r\n/g, '\n')); // a Mac's shell doesn't take Windows line ends
  const n = Buffer.from(name), z = zlib.deflateRawSync(b, { level: 9 }), h = Buffer.alloc(30), c = Buffer.alloc(46), crc = zlib.crc32(b);
  h.writeUInt32LE(0x04034b50, 0); h.writeUInt16LE(20, 4); h.writeUInt16LE(0x800, 6); h.writeUInt16LE(8, 8); h.writeUInt16LE(0x21, 12); h.writeUInt32LE(crc, 14); h.writeUInt32LE(z.length, 18); h.writeUInt32LE(b.length, 22); h.writeUInt16LE(n.length, 26);
  c.writeUInt32LE(0x02014b50, 0); c.writeUInt16LE(20, 4); h.copy(c, 6, 4, 30); c.writeUInt32LE(at, 42); parts.push(h, n, z); list.push(c, n); at += 30 + n.length + z.length;
}
const dir = Buffer.concat(list), end = Buffer.alloc(22); end.writeUInt32LE(0x06054b50, 0); end.writeUInt16LE(all.length, 8); end.writeUInt16LE(all.length, 10); end.writeUInt32LE(dir.length, 12); end.writeUInt32LE(at, 16);
fs.writeFileSync(out, Buffer.concat([...parts, dir, end])); const mb = fs.statSync(out).size / 1048576;
console.log(`\nDone: ${all.length} files, ${mb.toFixed(1)} MB, in\n  ${out}\n\nUpload this one file to your GitHub project (Add file > Upload files). It replaces the old one.`);
if (had) console.log('The server address from phone.config.json was left out: the app asks for it when you log in.');
if (mb > 25) console.log("It is too big for GitHub's upload page (25 MB).");
