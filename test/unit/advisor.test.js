import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { suggest, unopened, usage, desktopApps, units, Advisor } from '../../src/advisor.js';
import { Tray, menu } from '../../src/tray.js';

const unit = (name, o) => ({ name, title: name, active: true, enabled: 'enabled', pid: 7, ram: 1e7, ...o });
const facts = o => ({ units: [], printers: 1, modem: true, connected: new Set(), findings: [], procs: [], ...o });

test('only known services are suggested, and only harmless ones are ticked', () => {
  const t = suggest(facts({ units: ['whoopsie.service', 'postgresql@16-main.service', 'ssh.service', 'NetworkManager.service', 'snapd.service'].map(n => unit(n)) }));
  assert.deepEqual(t.filter(i => i.safe).map(i => i.unit), ['whoopsie.service']);
  assert.deepEqual(t.filter(i => !i.safe).map(i => i.unit), ['postgresql@16-main.service']);
  assert.ok(t.every(i => i.why && i.loses));
});
test('a service in use, stopped or needed by the hardware is not suggested', () => {
  assert.equal(suggest(facts({ units: [unit('mysql.service')], connected: new Set([3306]) })).length, 0);
  assert.equal(suggest(facts({ units: [unit('whoopsie.service', { active: false })] })).length, 0);
  assert.equal(suggest(facts({ units: [unit('cups-browsed.service'), unit('ModemManager.service')] })).length, 0);
  assert.equal(suggest(facts({ units: [unit('cups-browsed.service'), unit('ModemManager.service')], printers: 0, modem: false })).length, 2);
});
test('systemctl output is read', () => {
  const u = units('Id=a.service\nDescription=An A\nActiveState=active\nUnitFileState=enabled\nMainPID=12\nMemoryCurrent=2048\n\nId=b.service\nDescription=B\nActiveState=inactive\nUnitFileState=disabled\nMainPID=0\nMemoryCurrent=[not set]\n');
  assert.deepEqual(u, [{ name: 'a.service', title: 'An A', active: true, enabled: 'enabled', pid: 12, ram: 2048 }, { name: 'b.service', title: 'B', active: false, enabled: 'disabled', pid: 0, ram: 0 }]);
});
test('apps count as unused only with a record that is old', () => {
  const now = 2e9, day = 86400, seen = usage('<application id="old.desktop" score="3" last-seen="' + (now - 90 * day) + '"/>\n<application id="new.desktop" last-seen="' + (now - day) + '" score="1"/>');
  const l = unopened([{ id: 'old.desktop', name: 'Old' }, { id: 'new.desktop', name: 'New' }, { id: 'never.desktop', name: 'Never' }], seen, now);
  assert.deepEqual(l, [{ name: 'Old', last: (now - 90 * day) * 1000 }]);
});
test('hidden desktop entries are skipped', () => {
  const d = fs.mkdtempSync(path.join(os.tmpdir(), 'whoatemyram-'));
  fs.writeFileSync(path.join(d, 'a.desktop'), '[Desktop Entry]\nName=A\nExec=a %U\n'); fs.writeFileSync(path.join(d, 'b.desktop'), '[Desktop Entry]\nName=B\nExec=b\nNoDisplay=true\n');
  assert.deepEqual(desktopApps([d, path.join(d, 'missing')]), [{ id: 'a.desktop', name: 'A' }]);
  fs.rmSync(d, { recursive: true });
});
test('optimize changes only what it suggested itself, with one permission prompt, and can be undone', async () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'whoatemyram-')), ran = []; let state = 'enabled';
  const show = () => `Id=whoopsie.service\nDescription=Crash reports\nActiveState=${state === 'enabled' ? 'active' : 'inactive'}\nUnitFileState=${state}\nMainPID=7\nMemoryCurrent=100\n`;
  const run = async (cmd, args) => { if (cmd === 'pkexec') { ran.push(args.join(' ')); state = args[1] === 'disable' ? 'disabled' : 'enabled'; } return cmd === 'systemctl' && args[0] === 'show' ? show() : cmd === 'systemctl' ? 'whoopsie.service loaded' : ''; };
  const a = new Advisor({ dir, run }), first = await a.look([], []);
  assert.equal(first.tips.length, 1);
  await assert.rejects(a.apply(['service:ssh.service']), /no longer/);
  assert.deepEqual(ran, []);
  assert.match((await a.apply(['service:whoopsie.service'])).message, /1 thing/);
  assert.deepEqual(ran, ['systemctl disable --now -- whoopsie.service']);
  assert.deepEqual((await a.look([], [])).keptOff.map(u => u.name), ['whoopsie.service']);
  await a.restore(['whoopsie.service']);
  assert.equal(ran[1], 'systemctl enable --now -- whoopsie.service');
  await assert.rejects(a.restore(['ssh.service']), /not turned off/);
  fs.rmSync(dir, { recursive: true });
});
test('the tray menu says what matters and its clicks reach the engine', async () => {
  const m = menu({ total: 16e9, available: 4e9, cpu: 12, eater: { label: 'Chrome', bytes: 5 * 2 ** 30 }, safe: 2, serious: 1 });
  assert.match(m.lines[0], /Chrome ate 5\.0/); assert.match(m.lines.join(' '), /75%/); assert.equal(m.optimize, 'Optimize (2)…');
  const got = [], script = "process.stdin.once('data', d => { console.log('ready'); console.log(JSON.parse(d).optimize ? 'optimize' : 'bad'); console.log('rubbish'); })";
  const t = new Tray(c => got.push(c), [process.execPath, ['-e', script]]); t.start(); t.update(m);
  for (let i = 0; i < 100 && got.length < 1; i++) await new Promise(r => setTimeout(r, 50));
  assert.deepEqual(got, ['optimize']); assert.equal(t.alive, true); t.stop();
});
