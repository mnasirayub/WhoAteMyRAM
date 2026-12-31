import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { task } from '../../src/owner.js';
import { App } from '../../src/app.js';
import { measure } from '../../src/space.js';
import { exeOf } from '../../src/app.js';

for (const [cmd, want] of [
  ['"C:\\Program Files\\nodejs\\\\node.exe"  "C:\\Users\\n\\AppData\\Roaming\\npm\\node_modules\\npm\\bin\\npx-cli.js" "@playwright/mcp@latest"', 'npx @playwright/mcp@latest'],
  ['"node"   "D:\\w\\node_modules\\.bin\\\\..\\@angular\\cli\\bin\\ng.js" serve --port 4200', '@angular/cli serve'],
  ['node /home/a/x/node_modules/vite/bin/vite.js', 'vite'],
  ['"C:\\Program Files\\nodejs\\node.exe" --env-file-if-exists=.env src/server.ts', 'server.ts'],
  ['chrome.exe --type=renderer --lang=en', 'renderer'],
  ['python3 -m http.server', 'http.server'],
  ['notepad.exe', ''],
]) test(`task: ${want || 'none'}`, () => assert.equal(task({ cmd }), want));

test('exe of a startup command', () => {
  assert.equal(exeOf('"C:\\A B\\x y.exe" /bg'), 'C:\\A B\\x y.exe');
  assert.equal(exeOf('C:\\Program Files\\HP\\Host.exe /q'), 'C:\\Program Files\\HP\\Host.exe');
  assert.equal(exeOf('/usr/bin/slack -u'), '/usr/bin/slack');
});

const proc = o => ({ ppid: 1, start: 1, private: 0, privWs: 0, ws: 0, handles: 0, threads: 1, gdi: 0, user: 0, cpuTime: 0, read: 0, write: 0, ...o });
const fake = () => ({
  killed: [], stop() {},
  sample: async () => ({ time: Date.now(), sys: { total: 1e9, available: 5e8, commitUsed: 1, commitLimit: 10, nonpaged: 0, paged: 0, cpus: [], segments: [], bootMs: 1 },
    procs: [proc({ pid: 4, name: 'System', system: true }), proc({ pid: 50, name: 'a.exe' }), proc({ pid: process.pid, name: 'node.exe' })] }),
  tags: async () => [], zombies: async () => [], startup: async () => [], drivers: async () => ({}),
  async kill(pid) { this.killed.push(pid); },
});
test('refuses to end system processes, itself and unknown processes', async () => {
  const c = fake(), a = new App({ collector: c, dir: fs.mkdtempSync(path.join(os.tmpdir(), 'whoatemyram-')) });
  await a.tick();
  await assert.rejects(a.kill(4, 1), /part of the operating system/);
  await assert.rejects(a.kill(process.pid, 1), /WhoAteMyRAM itself/);
  await assert.rejects(a.kill(50, 999), /already ended/);
  assert.deepEqual(c.killed, []);
  await a.kill(50, 1);
  assert.deepEqual(c.killed, [50]);
  fs.rmSync(a.dir, { recursive: true });
});
test('folder size counts nested files and does not follow links', async () => {
  const d = fs.mkdtempSync(path.join(os.tmpdir(), 'whoatemyram-'));
  fs.mkdirSync(path.join(d, 'a/b'), { recursive: true });
  fs.writeFileSync(path.join(d, 'a/b/x'), Buffer.alloc(1000));
  fs.writeFileSync(path.join(d, 'y'), Buffer.alloc(500));
  fs.symlinkSync(d, path.join(d, 'loop'), 'junction');
  assert.deepEqual(await measure(d), { bytes: 1500, files: 2, partial: false });
  fs.rmSync(d, { recursive: true });
});
