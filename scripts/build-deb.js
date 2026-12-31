// Builds the Ubuntu/Debian package without dpkg, so it also works on Windows.
import fs from 'node:fs';
import path from 'node:path';
import zlib from 'node:zlib';
import { fileURLToPath } from 'node:url';

const ROOT = path.join(path.dirname(fileURLToPath(import.meta.url)), '..');
const pkg = JSON.parse(fs.readFileSync(path.join(ROOT, 'package.json'), 'utf8'));

function entry(name, body, mode, dir) {
  const h = Buffer.alloc(512), oct = (n, w) => n.toString(8).padStart(w - 1, '0') + '\0';
  h.write(name, 0); h.write(oct(mode, 8), 100); h.write(oct(0, 8), 108); h.write(oct(0, 8), 116);
  h.write(oct(body.length, 12), 124); h.write(oct(Math.floor(Date.now() / 1000), 12), 136);
  h.write('        ', 148); h.write(dir ? '5' : '0', 156); h.write('ustar\x0000', 257); h.write('root', 265); h.write('root', 297);
  h.write(h.reduce((a, b) => a + b, 0).toString(8).padStart(6, '0') + '\0 ', 148);
  return Buffer.concat([h, body, Buffer.alloc((512 - body.length % 512) % 512)]);
}
function tarball(files) {
  const dirs = new Set(['./']), out = [];
  for (const f of files) for (let d = path.posix.dirname(f.name); d !== '.'; d = path.posix.dirname(d)) dirs.add('./' + d + '/');
  for (const d of [...dirs].sort()) out.push(entry(d, Buffer.alloc(0), 0o755, true));
  for (const f of files) out.push(entry('./' + f.name, f.body, f.mode ?? 0o644, false));
  return zlib.gzipSync(Buffer.concat([...out, Buffer.alloc(1024)]), { level: 9 });
}

export function buildDeb() {
  const text = s => Buffer.from(s.replaceAll('\r\n', '\n')), files = [];
  for (const d of ['src', 'web']) for (const f of fs.readdirSync(path.join(ROOT, d)))
    { const b = fs.readFileSync(path.join(ROOT, d, f)); files.push({ name: `usr/lib/whoatemyram/${d}/${f}`, body: /\.(png|woff2)$/.test(f) ? b : text(b.toString()) }); }
  files.push({ name: 'usr/lib/whoatemyram/package.json', body: text(JSON.stringify({ name: 'whoatemyram', version: pkg.version, type: 'module', private: true })) },
    { name: 'usr/bin/whoatemyram', mode: 0o755, body: text('#!/bin/sh\nexec /usr/bin/env node /usr/lib/whoatemyram/src/main.js "$@"\n') },
    { name: 'usr/share/icons/hicolor/256x256/apps/whoatemyram.png', body: fs.readFileSync(path.join(ROOT, 'web/icon.png')) },
    { name: 'usr/share/applications/whoatemyram.desktop', body: text('[Desktop Entry]\nType=Application\nName=WhoAteMyRAM\nComment=See where your memory and CPU go\nExec=whoatemyram\nIcon=whoatemyram\nCategories=System;Monitor;\n') });
  const kb = Math.ceil(files.reduce((a, f) => a + f.body.length, 0) / 1024);
  const control = text(`Package: whoatemyram\nVersion: ${pkg.version}\nArchitecture: all\nMaintainer: WhoAteMyRAM <whoatemyram@localhost>\nInstalled-Size: ${kb}\nDepends: nodejs (>= 18.17)\nRecommends: python3-gi, gir1.2-ayatanaappindicator3-0.1, chromium-browser | google-chrome-stable | microsoft-edge-stable\nSection: utils\nPriority: optional\nDescription: ${pkg.description}\n`);
  const member = (name, b) => Buffer.concat([Buffer.from(name.padEnd(16) + String(Math.floor(Date.now() / 1000)).padEnd(12) + '0     0     100644  ' + String(b.length).padEnd(10) + '`\n'), b, Buffer.alloc(b.length % 2, '\n')]);
  return Buffer.concat([Buffer.from('!<arch>\n'), member('debian-binary', text('2.0\n')), member('control.tar.gz', tarball([{ name: 'control', body: control }])), member('data.tar.gz', tarball(files))]);
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const out = path.join(ROOT, 'dist', `whoatemyram_${pkg.version}_all.deb`);
  fs.mkdirSync(path.dirname(out), { recursive: true });
  fs.writeFileSync(out, buildDeb());
  console.log(out);
}
