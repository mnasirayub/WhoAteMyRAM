import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { Teller, leak, unused, tile } from '../../src/notice.js';
import { Tray } from '../../src/tray.js';

const GB = 2 ** 30, MB = 2 ** 20, brief = { total: 16 * GB, available: GB / 2, eater: { label: 'Chrome', bytes: 5 * GB } };
const quiet = { viewers: 0, stays: true, findings: [], brief, changes: [], tips: [] };
const bad = { id: 'memory-leak:9:1', kind: 'memory-leak', severity: 'warning', title: 'node: api (node, PID 9) is leaking memory', evidence: ['Grew by 2.0 GB in 2 hours', 'x', 'Now holds 3.0 GB'] };
const full = { id: 'pressure:x', kind: 'pressure', severity: 'critical', evidence: [] };
const dirs = [], teller = (dir = fs.mkdtempSync(path.join(os.tmpdir(), 'whoatemyram-'))) => { dirs.push(dir); return new Teller(dir); };
test.after(() => dirs.forEach(d => fs.rmSync(d, { recursive: true, force: true })));

test('a leak is told once, with its numbers and without the process number', () => {
  const t = teller(), n = t.next({ ...quiet, findings: [bad] });
  assert.equal(n.title, 'node: api is leaking memory'); assert.equal(n.body, 'Grew by 2.0 GB in 2 hours. Now holds 3.0 GB.'); assert.equal(n.page, 'Findings');
  assert.equal(t.next({ ...quiet, findings: [bad] }), null);
  assert.equal(leak({ ...bad, kind: 'driver-leak', title: 'T', evidence: ['E'] }).body, 'E.');
});
test('low memory comes first and again after half an hour; reserved memory alone is no alarm on Linux', () => {
  const t = teller(), v = { ...quiet, findings: [bad, full] };
  assert.equal(t.next(v, 0).body, 'Only 512 MB of 16.0 GB is left. Chrome holds 5.0 GB.');
  assert.equal(t.next(v, 1000).page, 'Findings'); assert.equal(t.next(v, 2000), null); assert.equal(t.next(v, 31 * 60000).page, 'Programs');
  assert.equal(teller().next({ ...quiet, findings: [{ ...full, kind: 'commit' }] }), null);
});
test('what the open window shows is not news; closing it says once that the app goes on', () => {
  const t = teller(), v = { ...quiet, findings: [bad] };
  assert.equal(t.next({ ...v, viewers: 1 }), null); assert.match(t.next(v).title, /still watching/); assert.equal(t.next(v), null);
  t.next({ ...v, viewers: 1 }); assert.equal(t.next(v), null);
  const u = teller(); u.next({ ...v, viewers: 1 }); assert.equal(u.next({ ...v, stays: false }), null);
});
test('updates and suggestions are not repeated after a restart', () => {
  const t = teller(), c = { key: 'app:chat', label: 'Chat', to: '2', percent: 38, before: 400 * MB, after: 552 * MB, effect: 'heavier' }, tips = [{ id: 'service:a', title: 'A', safe: true, ram: 10 * MB }, { id: 'service:b', title: 'B', safe: false, ram: 1 }];
  const v = { ...quiet, changes: [{ ...c, key: 'app:x', effect: 'maybe-heavier' }, c], tips };
  assert.equal(t.next(v).title, 'Chat got 38% heavier'); assert.equal(t.next(v).body, 'A. Frees about 10 MB of RAM. Nothing stops until you agree.'); assert.equal(t.next(v), null);
  const again = teller(t.dir); assert.equal(again.next(v), null); assert.equal(again.next(v), null);
  assert.match(unused([1, 2, 3, 4, 5].map(i => ({ title: 't' + i, ram: i }))).body, /^t5, t4, t3 and 2 more\./);
});
test('the picture uses an icon of the app', () => { const t = teller(), f = t.picture({ icon: 'Kernel', tone: 'critical' }); assert.equal(fs.readFileSync(f, 'utf8'), tile({ icon: 'Kernel', tone: 'critical' })); assert.match(tile({ icon: 'Kernel', tone: 'critical' }), /#c93033.* d="M[\d. ]+/); });
test('a notification reaches the helper and its button names the page', async () => {
  const got = [], script = "process.stdin.on('data', d => { for (const l of String(d).trim().split('\\n')) console.log('go ' + JSON.parse(l).notice.page); console.log('go ../x'); })";
  const t = new Tray(c => got.push(c), [process.execPath, ['-e', script]]);
  assert.equal(t.notify({}), false); t.start(); t.notify({ page: 'Findings' });
  for (let i = 0; i < 100 && !got.length; i++) await new Promise(r => setTimeout(r, 50));
  t.stop(); assert.deepEqual(got, ['Findings']);
});
