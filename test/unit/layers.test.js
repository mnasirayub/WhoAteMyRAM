import test from 'node:test';
import assert from 'node:assert/strict';
import { layers, spread } from '../../web/layers.js';
import { Engine } from '../../src/engine.js';

const pt = (t, kinds, apps) => [t, { kinds, apps }];
const sums = ls => ls[0].values.map((_, i) => ls.reduce((a, l) => a + l.values[i], 0));

test('layers rest on the kernel, end with empty RAM, and always fill all of it', () => {
  const ls = layers([pt(0, { apps: 50, kernel: 10, shared: 20, cached: 15, free: 5 }, { a: 30, b: 10 }), pt(2, { apps: 60, kernel: 10, shared: 20, free: 10 }, { a: 30, b: 20 })], { total: 100, max: 7 });
  assert.deepEqual(ls.map(l => l.key), ['kernel', 'shared', 'a', 'b', 'rest', 'cached', 'free']);
  assert.deepEqual(sums(ls), [100, 100]);
});
test('programs beyond the limit join the rest layer', () => {
  const ls = layers([pt(0, { apps: 60, free: 40 }, { a: 30, b: 20, c: 10 })], { total: 100, max: 2 });
  assert.deepEqual(ls.map(l => [l.key, l.values[0]]), [['a', 30], ['b', 20], ['rest', 10], ['free', 40]]);
});
test('programs never spill over the space programs have', () => {
  const ls = layers([pt(0, { apps: 40, free: 60 }, { a: 40, b: 40 })], { total: 100, max: 7 });
  assert.deepEqual(sums(ls), [100]);
});
test('a program that has ended keeps its layer in the past', () => {
  const ls = layers([pt(0, { apps: 50, free: 50 }, { gone: 50 }), pt(2, { free: 100 }, {})], { total: 100, max: 7 });
  assert.deepEqual(ls.find(l => l.key === 'gone').values, [50, 0]);
});
test('labels keep their distance, their order and stay inside', () => {
  const y = spread([5, 6, 7, 95, 99], 10, 0, 100);
  assert.equal(y.length, 5);
  y.forEach((v, i) => { assert.ok(v >= 5 && v <= 95, String(v)); if (i) assert.ok(v - y[i - 1] >= 9.999); });
});
test('the engine remembers what filled RAM over time, by program', () => {
  const e = new Engine(), p = o => ({ ppid: 1, start: 1, private: 0, ws: 0, handles: 0, threads: 1, gdi: 0, user: 0, cpuTime: 0, read: 0, write: 0, ...o });
  for (const t of [100, 102]) e.ingest({ time: t * 1000, procs: [p({ pid: 5, name: 'a.exe', privWs: 30 }), p({ pid: 6, name: 'a.exe', privWs: 12 })],
    sys: { total: 100, available: 50, commitUsed: 1, commitLimit: 2, nonpaged: 0, paged: 0, cpus: [], segments: [{ key: 'apps', bytes: 42 }, { key: 'free', bytes: 58 }] } });
  const s = e.layers();
  assert.deepEqual(s.points.map(x => x[0]), [100, 102]);
  assert.deepEqual(s.points[1][1], { kinds: { apps: 42, free: 58 }, apps: { 'app:a': 42 } });
  assert.equal(s.names['app:a'], 'a');
});
test('compressed memory is one layer, not also a program', () => {
  const e = new Engine(), p = o => ({ ppid: 1, start: 1, private: 0, ws: 0, handles: 0, threads: 1, gdi: 0, user: 0, cpuTime: 0, read: 0, write: 0, ...o });
  e.ingest({ time: 1e5, procs: [p({ pid: 5, name: 'a.exe', privWs: 30 }), p({ pid: 6, name: 'Memory Compression', privWs: 12 })],
    sys: { total: 100, available: 50, commitUsed: 1, commitLimit: 2, nonpaged: 0, paged: 0, cpus: [], segments: [{ key: 'apps', bytes: 30 }, { key: 'compressed', bytes: 12 }, { key: 'free', bytes: 58 }] } });
  assert.deepEqual(e.layers().points[0][1].apps, { 'app:a': 30 });
});
