import test from 'node:test';
import assert from 'node:assert/strict';
import { Series, analyse } from '../../src/trend.js';

const MB = 2 ** 20;
const rule = { minGrowth: 20 * MB, minRel: 0.05 };
const gen = (n, every, f) => Array.from({ length: n }, (_, i) => [i * every, f(i)]);
let seed = 1;
const rnd = () => (seed = (seed * 16807) % 2147483647) / 2147483647;

const cases = [
  ['too little evidence', gen(10, 5, i => i * 50 * MB), 'learning'],
  ['flat with noise', gen(360, 10, () => 300 * MB + rnd() * 8 * MB), 'stable'],
  ['steady leak for an hour', gen(360, 10, i => (200 + i) * MB), 'likely'],
  ['steady leak for six minutes', gen(72, 5, i => (200 + i * 2) * MB), 'suspected'],
  ['steady leak for three minutes', gen(36, 5, i => (200 + i * 4) * MB), 'watching'],
  ['leak hidden under garbage collection', gen(360, 10, i => (200 + i * 0.6 + (i % 20) * 6) * MB), 'likely'],
  ['garbage collection without a leak', gen(360, 10, i => (200 + (i % 20) * 10) * MB), 'stable'],
  ['warm-up that levels off', gen(360, 10, i => (200 + 300 * (1 - 1 / (1 + i / 15))) * MB), 'stable'],
  ['one big allocation', gen(360, 10, i => (i > 150 ? 900 : 200) * MB), 'stable'],
  ['shrinking', gen(360, 10, i => (900 - i) * MB), 'stable'],
];
for (const [name, pts, want] of cases)
  test(`verdict: ${name}`, () => {
    const r = analyse(pts, rule);
    assert.equal(r.verdict, want, r.reason);
  });

test('rate is per hour', () => {
  const r = analyse(gen(360, 10, i => (100 + i) * MB), rule);
  assert.ok(Math.abs(r.perHour / MB - 360) < 5, `${r.perHour / MB} MB/h`);
});
test('series stays bounded and keeps the whole span', () => {
  const s = new Series(100, 5);
  for (let i = 0; i <= 10000; i++) s.add(i * 5, i);
  assert.ok(s.p.length <= 100 && s.p.length >= 45, `${s.p.length}`);
  assert.equal(s.p[0][0], 0);
  assert.ok(s.p.at(-1)[0] >= 45000);
});
test('series ignores samples closer than its step', () => {
  const s = new Series(100, 5);
  s.add(0, 1); s.add(2, 2); s.add(5, 3);
  assert.equal(s.p.length, 2);
});
