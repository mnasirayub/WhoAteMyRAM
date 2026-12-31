// Finds services and apps that nobody uses. It only suggests: nothing is stopped before the user agrees.
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { execFile } from 'node:child_process';
import { size } from './engine.js';

// Only services named here are ever suggested. Updates, security, network and drivers are left out on purpose.
const RULES = [
  { name: /^(whoopsie|apport-autoreport|kerneloops)\.service$/, safe: true, why: 'Sends crash reports to the developers of Ubuntu.', loses: 'Nothing you use depends on it.' },
  { name: /^cups-browsed\.service$/, when: f => !f.printers, why: 'Looks for network printers, but no printer is set up.', loses: 'New network printers are no longer found by themselves.' },
  { name: /^ModemManager\.service$/, when: f => !f.modem, why: 'Controls mobile broadband modems, but there is none.', loses: 'A mobile broadband stick would not work.' },
  { name: /^(teamviewerd|anydesk|rustdesk)\.service$/, why: 'Lets other people connect to this computer.', loses: 'Nobody can reach this computer from outside, and a session that is open now ends.' },
  ...[[/^postgresql(@.+)?\.service$/, 5432], [/^(mysql|mariadb)\.service$/, 3306], [/^mongod\.service$/, 27017], [/^redis(-server)?\.service$/, 6379]].map(([name, port]) => (
    { name, when: f => !f.connected.has(port), why: 'A database server. No program is connected to its usual port now.', loses: 'Projects that use this database cannot connect until you turn it on again.' })),
];
const DAYS = 45, NAME = /^[\w@.:-]{1,200}\.service$/;

export function suggest(f) {
  const out = [];
  for (const u of f.units) {
    const r = u.active && u.enabled === 'enabled' && NAME.test(u.name) && RULES.find(r => r.name.test(u.name));
    if (r && (!r.when || r.when(f))) out.push({ id: 'service:' + u.name, unit: u.name, title: u.title, why: r.why, loses: r.loses, safe: !!r.safe, ram: u.ram });
  }
  for (const i of f.findings) if (i.kind === 'orphan') {
    const p = f.procs.find(p => p.pid === i.pid && p.start === i.start);
    if (p) out.push({ id: `program:${p.pid}:${p.start}`, pid: p.pid, start: p.start, title: i.title.replace(/ was left behind$/, ''), why: 'Was left behind by a program that has closed.', loses: 'It ends at once. Unsaved work in it is lost.', safe: false, ram: p.privWs });
  }
  return out.sort((a, b) => b.safe - a.safe || b.ram - a.ram);
}

/** Reads `systemctl show`, one block of Key=Value lines for each unit. */
export function units(text) {
  return text.trim().split(/\n\s*\n/).filter(Boolean).map(b => {
    const v = Object.fromEntries(b.split('\n').map(l => [l.slice(0, l.indexOf('=')), l.slice(l.indexOf('=') + 1)]));
    return { name: v.Id, title: v.Description, active: v.ActiveState === 'active', enabled: v.UnitFileState, pid: +v.MainPID || 0, ram: +v.MemoryCurrent || 0 };
  });
}
/** GNOME notes when each app was last used, in seconds since 1970. */
export function usage(xml) {
  return new Map([...xml.matchAll(/<application\s[^>]*>/g)].map(([t]) => [/\bid="([^"]+)"/.exec(t)?.[1], +/\blast-seen="(\d+)"/.exec(t)?.[1]]).filter(([a, b]) => a && b));
}
export function unopened(apps, seen, now) {
  return apps.filter(a => seen.has(a.id) && now - seen.get(a.id) > DAYS * 86400).map(a => ({ name: a.name, last: seen.get(a.id) * 1000 })).sort((a, b) => a.last - b.last);
}
export function desktopApps(dirs) {
  const out = new Map();
  for (const d of dirs) {
    let files = []; try { files = fs.readdirSync(d); } catch { continue; }
    for (const id of files) if (id.endsWith('.desktop') && !out.has(id)) {
      let t = ''; try { t = fs.readFileSync(path.join(d, id), 'utf8'); } catch { continue; }
      const name = /^Name=(.+)$/m.exec(t)?.[1].trim();
      if (name && !/^(NoDisplay|Hidden)=true/m.test(t)) out.set(id, { id, name });
    }
  }
  return [...out.values()];
}
const read = f => { try { return fs.readFileSync(f, 'utf8'); } catch { return ''; } };
const list = d => { try { return fs.readdirSync(d); } catch { return []; } };
/** Local ports that have a connection right now. */
function busyPorts() {
  return new Set(['/proc/net/tcp', '/proc/net/tcp6'].flatMap(f => read(f).split('\n').slice(1).map(l => l.trim().split(/\s+/)).filter(c => c[3] === '01').map(c => parseInt(c[1].split(':')[1], 16))));
}
const exec = (cmd, args) => new Promise((ok, bad) => execFile(cmd, args, { maxBuffer: 1 << 24, timeout: 180000 }, (e, out) => e ? bad(e) : ok(out)));

export class Advisor {
  constructor({ dir, run = exec, kill }) { this.dir = dir; this.run = run; this.kill = kill; this.tips = []; }
  get file() { return path.join(this.dir, 'services.txt'); }
  mine() { return new Set(read(this.file).split('\n').filter(Boolean)); }

  async show(names) {
    return names.length ? units(await this.run('systemctl', ['show', '--property=Id,Description,ActiveState,UnitFileState,MainPID,MemoryCurrent', '--', ...names])) : [];
  }
  async look(procs, findings) {
    const mine = this.mine();
    let all = [];
    try {
      const names = (await this.run('systemctl', ['list-units', '--type=service', '--state=running', '--plain', '--no-legend'])).split('\n').map(l => l.trim().split(/\s+/)[0]).filter(n => NAME.test(n));
      all = await this.show([...new Set([...names, ...mine])]);
    } catch { /* no systemd: only programs and apps are looked at */ }
    const printers = await this.run('lpstat', ['-e']).then(t => t.trim().split('\n').filter(Boolean).length, () => 1); // unknown counts as "has one"
    const share = process.env.XDG_DATA_HOME || path.join(os.homedir(), '.local/share');
    const apps = desktopApps([path.join(share, 'applications'), '/usr/share/applications', '/var/lib/snapd/desktop/applications', '/var/lib/flatpak/exports/share/applications']);
    this.tips = suggest({ units: all, printers, modem: list('/sys/class/net').some(n => n.startsWith('ww')) || list('/dev').some(n => n.startsWith('cdc-wdm')), connected: busyPorts(), findings, procs });
    return this.last = { tips: this.tips, unused: unopened(apps, usage(read(path.join(share, 'gnome-shell/application_state'))), Date.now() / 1000), keptOff: all.filter(u => mine.has(u.name) && u.enabled !== 'enabled').map(u => ({ name: u.name, title: u.title })) };
  }

  /** Asks for the password once, whatever the number of services. */
  async systemctl(verb, names) {
    try { await this.run('pkexec', ['systemctl', verb, '--now', '--', ...names]); }
    catch (e) { if (e.code === 126 || e.code === 127) throw new Error('You did not give permission, so no service was changed.'); } // anything else shows in the check that follows
    return this.show(names);
  }
  async apply(ids) {
    const picked = ids.map(id => this.tips.find(t => t.id === id));
    if (!picked.length || picked.some(t => !t)) throw new Error('One of these suggestions is no longer valid. Look at the list again.');
    const bad = []; let done = 0, ram = 0, refused = '';
    for (const t of picked.filter(t => t.pid)) try { await this.kill(t.pid, t.start); done++; ram += t.ram; } catch { bad.push(t.title); }
    const svc = picked.filter(t => t.unit);
    if (svc.length) try {
      const now = await this.systemctl('disable', svc.map(t => t.unit));
      for (const t of svc) {
        const u = now.find(u => u.name === t.unit);
        if (u && u.enabled !== 'enabled') { fs.mkdirSync(this.dir, { recursive: true }); if (!this.mine().has(t.unit)) fs.appendFileSync(this.file, t.unit + '\n'); }
        if (u && !u.active && u.enabled !== 'enabled') { done++; ram += t.ram; } else bad.push(t.title);
      }
    } catch (e) { refused = ' ' + e.message; }
    return { message: ((done ? `Done: ${done} thing${done > 1 ? 's' : ''} turned off${ram ? `, ${size(ram)} of RAM given back` : ''}.` : '') + refused + (bad.length ? ` Still running: ${bad.join(', ')}.` : '')).trim() };
  }
  async restore(names) {
    const mine = this.mine();
    if (!names.length || names.some(n => !mine.has(n) || !NAME.test(n))) throw new Error('This service was not turned off here.');
    const ok = (await this.systemctl('enable', names)).filter(u => names.includes(u.name) && u.enabled === 'enabled').map(u => u.name);
    fs.writeFileSync(this.file, [...mine].filter(n => !ok.includes(n)).map(n => n + '\n').join(''));
    return { message: ok.length === names.length ? 'Turned on again.' : `${ok.length} of ${names.length} could be turned on again.` };
  }
}
