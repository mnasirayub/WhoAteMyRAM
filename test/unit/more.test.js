import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import zlib from 'node:zlib';
import { owner } from '../../src/owner.js';
import { buildDeb } from '../../scripts/build-deb.js';

test('a framework name is not an app name', () => assert.equal(owner({ name: 'Noteboard.exe', desc: 'Electron' }).label, 'Noteboard'));
test('all of WhoAteMyRAM\'s own processes are shown as WhoAteMyRAM', () => {
  for (const cmd of ['"C:\\n\\node.exe" "C:\\u\\Programs\\WhoAteMyRAM\\src\\main.js" --engine', 'powershell.exe -File D:\\x\\src\\probe.ps1', 'msedge.exe --type=gpu --user-data-dir=C:\\u\\WhoAteMyRAM\\window --x', 'node src/main.js --engine'])
    assert.equal(owner({ name: 'x.exe', cmd }).label, 'WhoAteMyRAM', cmd);
  assert.notEqual(owner({ name: 'node.exe', cmd: 'node src/main.js', cwd: 'D:\\w\\shop' }).label, 'WhoAteMyRAM');
});
test('deb holds the three members dpkg expects, in order, with sane contents', () => {
  const deb = buildDeb();
  assert.equal(deb.subarray(0, 8).toString(), '!<arch>\n');
  const parts = {}, order = [];
  for (let o = 8; o < deb.length;) {
    const name = deb.subarray(o, o + 16).toString().trim(), len = +deb.subarray(o + 48, o + 58).toString();
    assert.equal(deb.subarray(o + 58, o + 60).toString(), '`\n');
    order.push(name); parts[name] = deb.subarray(o + 60, o + 60 + len); o += 60 + len + (len % 2);
  }
  assert.deepEqual(order, ['debian-binary', 'control.tar.gz', 'data.tar.gz']);
  const files = tar(zlib.gunzipSync(parts['data.tar.gz'])), control = tar(zlib.gunzipSync(parts['control.tar.gz']));
  assert.match(control['./control'].body, /^Package: whoatemyram\nVersion: \d/);
  assert.match(control['./control'].body, /Depends: nodejs/);
  assert.equal(files['./usr/bin/whoatemyram'].mode, 0o755);
  assert.ok(files['./usr/lib/whoatemyram/src/main.js'] && files['./usr/lib/whoatemyram/web/app.js'] && files['./usr/share/applications/whoatemyram.desktop']);
  assert.equal(files['./usr/lib/whoatemyram/web/archivo.woff2'].size, fs.statSync(new URL('../../web/archivo.woff2', import.meta.url)).size, 'the font must not be treated as text');
  assert.doesNotMatch(files['./usr/bin/whoatemyram'].body, /\r/);
});
function tar(b) {
  const out = {};
  for (let o = 0; b[o];) {
    const s = (a, n) => b.subarray(o + a, o + a + n).toString().replace(/\0.*$/s, ''), size = parseInt(s(124, 12), 8);
    let sum = 0; for (let i = 0; i < 512; i++) sum += i >= 148 && i < 156 ? 32 : b[o + i];
    assert.equal(parseInt(s(148, 8), 8), sum, 'checksum');
    out[s(0, 100)] = { mode: parseInt(s(100, 8), 8), body: b.subarray(o + 512, o + 512 + size).toString(), size };
    o += 512 + Math.ceil(size / 512) * 512;
  }
  return out;
}
