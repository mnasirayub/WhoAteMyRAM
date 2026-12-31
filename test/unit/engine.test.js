import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { owner } from '../../src/owner.js';
import { Engine } from '../../src/engine.js';
import { fillSegments } from '../../src/segments.js';

const MB = 2 ** 20, GB = 2 ** 30;
const owners = [
  ['node is named after its project', { name: 'node.exe', path: 'C:\\Program Files\\nodejs\\node.exe', cwd: 'D:\\Work\\shop-api\\', cmd: 'node server.js' }, 'node: shop-api'],
  ['node falls back to the script folder', { name: 'node.exe', cwd: 'C:\\Windows\\System32\\', cmd: '"C:\\Program Files\\nodejs\\node.exe" "D:\\Work\\web\\node_modules\\vite\\bin\\vite.js"' }, 'node: web'],
  ['webview belongs to its host app', { name: 'msedgewebview2.exe', desc: 'Microsoft Edge WebView2', cmd: 'x.exe --type=renderer --webview-exe-name=SearchHost.exe --y' }, 'SearchHost'],
  ['svchost is named after its service', { name: 'svchost.exe', services: ['Windows Search'] }, 'Service: Windows Search'],
  ['ordinary app uses its description', { name: 'chrome.exe', path: 'C:\\c\\chrome.exe', desc: 'Google Chrome' }, 'Google Chrome'],
  ['linux runtime', { name: 'python3', path: '/usr/bin/python3.12', cwd: '/home/a/ml-job' }, 'python: ml-job'],
  ['no details at all', { name: 'thing.exe' }, 'thing'],
];
for (const [name, p, want] of owners) test(`owner: ${name}`, () => assert.equal(owner(p).label, want));

const proc = o => ({ ppid: 1, start: 1, private: 0, privWs: 0, ws: 0, handles: 0, threads: 1, gdi: 0, user: 0, cpuTime: 0, read: 0, write: 0, ...o });
const snap = (sec, ...procs) => ({
  time: sec * 1000, procs: procs.map(proc),
  sys: { total: 16 * GB, available: 8 * GB, commitUsed: 8 * GB, commitLimit: 32 * GB, nonpaged: 0, paged: 0, handles: 0, segments: [],
    cpus: [{ idle: sec * 5e6, user: sec * 5e6, kernel: 0, interrupt: 0 }, { idle: sec * 1e7, user: 0, kernel: 0, interrupt: 0 }] },
});
const engine = dir => new Engine({ dir });
const find = (e, kind) => e.findings().find(f => f.kind === kind);

test('CPU is measured between samples, as a share of the whole machine', () => {
  const e = engine();
  e.ingest(snap(100, { pid: 9, name: 'a.exe', cpuTime: 0 }));
  e.ingest(snap(110, { pid: 9, name: 'a.exe', cpuTime: 10e7 }));
  const l = e.live();
  assert.ok(Math.abs(l.groups[0].procs[0].cpu - 50) < 1);
  assert.ok(Math.abs(l.cpu - 25) < 1);
});
test('a reused PID does not inherit CPU', () => {
  const e = engine();
  e.ingest(snap(100, { pid: 9, start: 1, name: 'a.exe', cpuTime: 50e7 }));
  e.ingest(snap(110, { pid: 9, start: 2, name: 'b.exe', cpuTime: 60e7 }));
  assert.equal(e.live().groups[0].procs[0].cpu, 0);
});
test('leaks are pinned on the right process', () => {
  const e = engine();
  for (let i = 0; i < 100; i++) e.ingest(snap(1000 + i * 5,
    { pid: 9, name: 'leaky.exe', private: (100 + i * 3) * MB, handles: 100 },
    { pid: 10, name: 'calm.exe', private: 400 * MB, handles: 200 + i * 20 }));
  assert.equal(find(e, 'memory-leak')?.pid, 9);
  assert.match(find(e, 'memory-leak').title, /leaky/);
  assert.equal(find(e, 'handle-leak')?.pid, 10);
});
test('a dev process that lost its parent is reported, one that did not is not', () => {
  const e = engine(), old = 6_400_000;
  e.ingest(snap(10_000,
    { pid: 5, ppid: 777, start: old, name: 'node.exe', cwd: 'D:\\w\\api\\', private: 300 * MB },
    { pid: 6, ppid: 7, start: old, name: 'node.exe', cwd: 'D:\\w\\web\\', private: 300 * MB },
    { pid: 7, start: old - 1000, name: 'pwsh.exe' }));
  assert.deepEqual(e.findings().filter(f => f.kind === 'orphan').map(f => f.pid), [5]);
});
test('a parent younger than its child is a reused PID', () => {
  const e = engine();
  e.ingest(snap(10_000, { pid: 5, ppid: 7, start: 1e6, name: 'node.exe', private: 300 * MB }, { pid: 7, start: 2e6, name: 'other.exe' }));
  assert.ok(find(e, 'orphan'));
});
const dev = (pid, ppid) => ({ pid, ppid, name: 'node.exe', cwd: 'D:\\w\\api\\', cmd: 'node dev.js', private: 200 * MB });
test('same server started from two terminals is a duplicate', () => {
  const e = engine();
  e.ingest(snap(10, dev(5, 50), dev(6, 60)));
  assert.ok(find(e, 'duplicate'));
});
test('workers of one parent are not duplicates', () => {
  const e = engine();
  e.ingest(snap(10, dev(5, 50), dev(6, 50), dev(7, 5)));
  assert.equal(find(e, 'duplicate'), undefined);
});
test('idle needs ten minutes of observation', () => {
  const e = engine(), p = { pid: 9, name: 'big.exe', private: 900 * MB, privWs: 800 * MB };
  e.ingest(snap(0, p)); e.ingest(snap(5, p));
  assert.equal(find(e, 'idle'), undefined);
  for (let i = 2; i < 140; i++) e.ingest(snap(i * 5, p));
  assert.ok(find(e, 'idle'));
});
test('a core held for minutes is reported', () => {
  const e = engine();
  for (let i = 0; i < 60; i++) e.ingest(snap(i * 5, { pid: 9, name: 'spin.exe', cpuTime: i * 5e7 }));
  assert.equal(find(e, 'cpu')?.pid, 9);
});
test('kernel pool finding names the driver', () => {
  const e = engine(), s = snap(10);
  s.sys.nonpaged = 2 * GB;
  e.ingest(s);
  e.setTags(10, [{ tag: 'Abcd', nonpaged: 1500 * MB, paged: 0, live: 5, drivers: ['badnic.sys'] }]);
  assert.match(find(e, 'kernel-pool').evidence.join(' '), /badnic\.sys/);
});
test('exited processes still held in memory are counted by name', () => {
  const e = engine();
  e.ingest(snap(10));
  e.setZombies(Array.from({ length: 40 }, (_, i) => ({ pid: i, name: 'git.exe', parentName: 'ide.exe' })));
  assert.match(find(e, 'zombie').title, /40/);
});
test('evidence survives a restart', () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'whoatemyram-'));
  const feed = (e, a, b) => { for (let i = a; i < b; i++) e.ingest(snap(1000 + i * 5, { pid: 9, name: 'leaky.exe', private: (100 + i * 3) * MB })); };
  let e = engine(dir); feed(e, 0, 50); e.save();
  e = engine(dir); feed(e, 50, 100);
  assert.ok(e.trend(9, 1).private.span > 450);
  assert.ok(find(e, 'memory-leak'));
  fs.rmSync(dir, { recursive: true });
});
test('a damaged history file does not stop the app', () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'whoatemyram-'));
  fs.writeFileSync(path.join(dir, 'history.json'), '{"procs":[[');
  assert.doesNotThrow(() => engine(dir).ingest(snap(10)));
  fs.rmSync(dir, { recursive: true });
});
test('segments always add up to total RAM, even when parts overshoot', () => {
  const sum = s => s.reduce((a, x) => a + x.bytes, 0);
  const a = fillSegments(100, { apps: 40, kernel: 10, free: 20 });
  assert.equal(sum(a), 100);
  assert.equal(a.find(x => x.key === 'shared').bytes, 30);
  assert.equal(sum(fillSegments(100, { apps: 90, kernel: 20, free: 20 })), 100);
});
test('WhoAteMyRAM does not report its own engine as left behind, twice running or idle', () => {
  const e = engine(), me = pid => ({ pid, ppid: 777, name: 'node.exe', cwd: 'C:\\u\\WhoAteMyRAM\\', cmd: '"C:\\n\\node.exe" "C:\\u\\WhoAteMyRAM\\src\\main.js" --engine', private: 300 * MB });
  for (let i = 0; i < 140; i++) e.ingest(snap(10_000 + i * 5, me(5), { ...me(6), ppid: 778 }));
  assert.deepEqual(e.findings().map(f => f.kind), []);
});
