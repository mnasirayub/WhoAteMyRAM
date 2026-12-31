import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { Updates, compare } from '../../src/updates.js';
import { Engine } from '../../src/engine.js';
import { packageVersion } from '../../src/linux.js';

const MB = 2 ** 20;
const date = n => new Date(2026, 0, 1 + n, 12);
const iso = n => `2026-01-${String(1 + n).padStart(2, '0')}`;
/** One entry for each day: [version, MB, processes]. */
const days = (...l) => l.map(([version, mb, procs = 5, count = 50], i) => ({ day: iso(i), key: 'app:chat', version, label: 'Chat', count, mb: [mb], procs: [procs] }));
const run = (v, ...mb) => mb.map(m => [v, m]);
const verdict = (...l) => compare(days(...l), date(l.length - 1))?.effect;

test('a program that never changed its version has nothing to compare', () => assert.equal(compare(days(...run('1', 400, 900, 400, 900)), date(3)), null));
test('a week on both sides with a clear step is certain', () => {
  const c = compare(days(...run('4.40', 400, 410, 390, 420, 400, 405, 395), ...run('4.41', 550, 560, 555, 545, 570, 550, 552)), date(13));
  assert.equal(c.effect, 'heavier'); assert.equal(c.from, '4.40'); assert.equal(c.to, '4.41'); assert.equal(c.day, iso(7));
  assert.equal(c.before, 400 * MB); assert.equal(c.after, 552 * MB); assert.deepEqual([c.daysBefore, c.daysAfter, c.split, c.bars.length], [7, 7, 7, 14]);
});
test('four days on both sides is only a maybe, three is still learning', () => {
  assert.equal(verdict(...run('1', 400, 410, 390, 420), ...run('2', 550, 560, 555, 545)), 'maybe-heavier');
  assert.equal(verdict(...run('1', 400, 410, 390, 420), ...run('2', 550, 560, 555)), 'learning');
  assert.equal(verdict(...run('1', 400, 410, 390), ...run('2', 550, 560, 555, 560)), 'learning');
});
test('an update that saves memory is lighter', () => assert.equal(verdict(...run('1', 800, 810, 790, 820, 800, 805, 795), ...run('2', 500, 520, 510, 505, 500, 515, 500)), 'lighter'));
test('days that differ as much without an update prove nothing', () => assert.equal(verdict(...run('1', 300, 900, 350, 700, 400, 800, 300), ...run('2', 900, 400, 850, 700, 500, 800, 750)), 'same'));
test('a small step is not worth a word', () => {
  assert.equal(verdict(...run('1', 100, 101, 100, 102), ...run('2', 140, 141, 140, 142)), 'same'); // under 50 MB
  assert.equal(verdict(...run('1', 2000, 2001, 2000, 2002), ...run('2', 2100, 2101, 2100, 2102)), 'same'); // under 15%
});
test('a slow climb that was under way before the update is not blamed on it', () =>
  assert.equal(verdict(...run('1', 400, 440, 480, 520, 560, 600, 640), ...run('2', 660, 700, 740, 780, 820, 860, 900)), 'same'));
test('many more processes than before may just be different work', () =>
  assert.equal(verdict(...Array(7).fill(['1', 400, 6]), ...Array(7).fill(['2', 600, 14])), 'maybe-heavier'));
test('the update that made the step is named, not the one after it', () => {
  const c = compare(days(...run('1', 400, 405, 400, 402, 398, 400, 401), ...run('2', 600, 605, 602), ...run('3', 600, 604, 601, 603, 600)), date(14));
  assert.deepEqual([c.effect, c.from, c.to, c.now], ['heavier', '1', '2', '3']);
});
test('two versions used side by side cannot be compared', () =>
  assert.equal(compare(days(...run('1', 400, 400, 400, 400), ...run('2', 600, 600, 600, 600), ...run('1', 400)), date(8)), null));
test('days of short use do not count', () =>
  assert.equal(verdict(...run('1', 400, 410, 390, 420), ['2', 550], ['2', 560], ['2', 555], ['2', 545, 5, 3]), 'learning'));
test('an update older than 30 days is no news', () => {
  const l = days(...run('1', 400, 410, 390, 420), ...run('2', 550, 560, 555, 545));
  assert.equal(compare(l, date(33)).effect, 'maybe-heavier'); assert.equal(compare(l, date(36)), null);
});

const proc = o => ({ pid: 9, start: 0, name: 'chat', path: '/opt/chat/chat', private: 400 * MB, ...o });
const temp = f => { const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'wamr-')); return Promise.resolve(f(dir)).finally(() => fs.rmSync(dir, { recursive: true })); };
test('it notes programs and versions, and adds up the processes of one program', () => temp(async dir => {
  const u = new Updates({ dir, version: async () => '1.2' });
  await u.note([proc({}), proc({ pid: 10, private: 100 * MB }), proc({ pid: 11, name: 'tiny', private: 5 * MB }), proc({ pid: 12, name: 'node', cwd: '/home/a/x' }), proc({ pid: 13, name: 'gdm', system: true })], date(0));
  assert.deepEqual(u.list.map(d => [d.key, d.version, d.mb, d.procs, d.count]), [['app:chat', '1.2', [500], [2], 1]]);
}));
test('a program that has just started, or whose version is unknown, is not noted', () => temp(async dir => {
  const u = new Updates({ dir, version: async p => p.name === 'odd' ? '' : '1' });
  await u.note([proc({ start: +date(0) - 60000 }), proc({ pid: 10, name: 'odd' })], date(0));
  assert.equal(u.list.length, 0);
}));
test('two versions at the same moment are not noted', () => temp(async dir => {
  const u = new Updates({ dir, version: async p => p.path === '/a/chat' ? '1' : '2' });
  await u.note([proc({ path: '/a/chat' }), proc({ pid: 10, path: '/b/chat' })], date(0));
  assert.equal(u.list.length, 0);
}));
test('the record survives a restart, keeps one number for a past day and forgets after 60 days', () => temp(async dir => {
  let u = new Updates({ dir, version: async () => '1' });
  for (const mb of [400, 500, 900]) await u.note([proc({ private: mb * MB })], date(0));
  u = new Updates({ dir, version: async () => '1' }); assert.deepEqual(u.list[0].mb, [400, 500, 900]);
  await u.note([proc({})], date(1)); assert.deepEqual([u.list.length, u.list[0].mb, u.list[0].count], [2, [500], 3]);
  u = new Updates({ dir, version: async () => '1' }); await u.note([proc({})], date(61)); assert.deepEqual(u.list.map(d => d.day), ['2026-01-02', '2026-03-03']);
}));
test('a damaged record and odd names do no harm', () => temp(async dir => {
  fs.writeFileSync(path.join(dir, 'updates.txt'), 'x\n2026-01-01|app:a|1|A|x|1|1\n2026-01-01|app:a|1|A|3||\n||||||\n');
  const u = new Updates({ dir, version: async () => '1|2\n3' }); assert.equal(u.list.length, 0);
  await u.note([proc({})], date(0)); assert.equal(new Updates({ dir, version: async () => '' }).list.length, 1);
}));
test('a heavier program becomes a finding, a lighter one does not', () => {
  const e = new Engine(), c = compare(days(...run('4.40', 400, 410, 390, 420, 400, 405, 395), ...run('4.41', 550, 560, 555, 545, 570, 550, 552)), date(13));
  e.ingest({ time: 1e9, procs: [], sys: { total: 16 * 2 ** 30, available: 8 * 2 ** 30, commitUsed: 1, commitLimit: 100, nonpaged: 0, paged: 0, cpus: [], segments: [] } });
  e.changes = [c]; const f = e.findings().find(f => f.kind === 'update');
  assert.equal(f.title, 'Chat is 38% heavier since version 4.41'); assert.equal(f.severity, 'warning');
  e.changes = [{ ...c, effect: 'maybe-heavier' }]; assert.match(e.findings()[0].title, /^Chat may be 38% heavier/); assert.equal(e.findings()[0].severity, 'info');
  e.changes = [{ ...c, effect: 'lighter' }]; assert.equal(e.findings().length, 0);
});

test('versions of snaps, flatpaks and packages', () => temp(async dir => {
  fs.mkdirSync(path.join(dir, 'snap/chat/42/meta'), { recursive: true }); fs.writeFileSync(path.join(dir, 'snap/chat/42/meta/snap.yaml'), "name: chat\nversion: '4.41.1'\n");
  fs.mkdirSync(path.join(dir, 'proc/7/root'), { recursive: true }); fs.writeFileSync(path.join(dir, 'proc/7/root/.flatpak-info'), '[Instance]\napp-commit=0123456789abcdef\n');
  const asked = [], dpkg = async a => { asked.push(a.join(' ')); if (a[0] === '-S') { if (a[1] !== '/bin/tool') throw new Error('no path found'); return 'tool:amd64, other: /bin/tool\n'; } return '2:1.4-1ubuntu2'; };
  const v = p => packageVersion({ pid: 7, ...p }, { root: dir, dpkg });
  assert.equal(await v({ path: '/snap/chat/42/usr/bin/chat' }), '4.41.1');
  assert.equal(await v({ path: '/app/bin/chat' }), 'build 01234567');
  assert.equal(await v({ path: '/usr/bin/tool' }), '1.4-1ubuntu2');
  assert.equal(await v({ path: '/usr/bin/tool (deleted)' }), ''); // replaced while it runs: this is still the old one
  assert.equal(await v({ path: '/home/a/own' }), ''); assert.equal(await v({ path: '' }), '');
}));
