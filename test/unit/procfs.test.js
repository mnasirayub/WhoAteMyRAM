import test, { after } from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { readSnapshot, zombies, desktopEntry } from '../../src/linux.js';

const root = fs.mkdtempSync(path.join(os.tmpdir(), 'whoatemyram-proc-'));
after(() => fs.rmSync(root, { recursive: true }));
const tail = ' 0'.repeat(30);
const files = {
  stat: 'cpu  300 0 100 600 0 0 0 0 0 0\ncpu0 200 0 50 250 50 5 5 0 0 0\ncpu1 100 0 50 350 0 0 0 0 0 0\nbtime 1700000000\n',
  meminfo: 'MemTotal: 16000000 kB\nMemFree: 2000000 kB\nMemAvailable: 9000000 kB\nBuffers: 100000 kB\nCached: 6000000 kB\nAnonPages: 5000000 kB\nMapped: 900000 kB\nShmem: 400000 kB\nSReclaimable: 500000 kB\nSUnreclaim: 300000 kB\nKernelStack: 20000 kB\nPageTables: 80000 kB\nDirty: 1000 kB\nCommitLimit: 20000000 kB\nCommitted_AS: 9000000 kB\nPercpu: 10000 kB\n',
  // a name with spaces and brackets must not shift the fields
  '42/stat': '42 (my (odd) app) S 1 42 42 0 -1 0 0 0 0 0 150 50 0 0 20 0 7 0 1000' + tail,
  '42/status': 'Name:\tmy (odd) app\nVmRSS:\t  300000 kB\nRssAnon:\t  200000 kB\nVmSwap:\t  50000 kB\n',
  '42/cmdline': '/opt/app\0--port\x0080\0',
  '42/io': 'rchar: 1\nread_bytes: 4096\nwrite_bytes: 8192\n',
  '43/stat': '43 (gone) Z 42 42 42 0 -1 0 0 0 0 0 0 0 0 0 20 0 1 0 2000' + tail,
  '44/stat': '44 (kworker/0:1) I 2 0 0 0 -1 0 0 0 0 0 0 0 0 0 20 0 1 0 10' + tail,
};
for (const [name, body] of Object.entries(files)) {
  const p = path.join(root, name);
  fs.mkdirSync(path.dirname(p), { recursive: true });
  fs.writeFileSync(p, body);
}

test('process fields', async () => {
  const p = (await readSnapshot(root)).procs.find(x => x.pid === 42);
  assert.equal(p.name, 'my (odd) app');
  assert.equal(p.ppid, 1);
  assert.equal(p.threads, 7);
  assert.equal(p.cpuTime, 200 * 100000);
  assert.equal(p.private, 250000 * 1024);
  assert.equal(p.privWs, 200000 * 1024);
  assert.equal(p.cmd, '/opt/app --port 80');
  assert.equal(p.read, 4096);
  assert.equal(p.start, 1700000010000);
});
test('segments add up to all RAM', async () => {
  const { sys } = await readSnapshot(root);
  assert.equal(sys.segments.reduce((a, s) => a + s.bytes, 0), 16000000 * 1024);
  assert.equal(sys.total, 16000000 * 1024);
});
test('zombies name their parent; kernel threads belong to the system', async () => {
  const s = await readSnapshot(root);
  assert.deepEqual(zombies(s).map(z => [z.pid, z.parentName]), [[43, 'my (odd) app']]);
  assert.equal(s.procs.find(p => p.pid === 44).system, true);
});
test('one CPU entry per core, interrupts included in kernel time', async () => {
  const { cpus } = (await readSnapshot(root)).sys;
  assert.equal(cpus.length, 2);
  assert.deepEqual(cpus[0], { idle: 300e5, user: 200e5, kernel: 60e5, interrupt: 10e5 });
});
test('autostart entry', () => {
  assert.deepEqual(desktopEntry('[Desktop Entry]\nName=Slack\nExec=/usr/bin/slack -u %U\n[Other]\nName=No\n'), { name: 'Slack', command: '/usr/bin/slack -u', enabled: true });
});
