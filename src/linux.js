// Reads everything from /proc. `root` can point at a copy, which is how it is tested.
import fs from 'node:fs';
import fsp from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { execFile } from 'node:child_process';
import { fillSegments } from './segments.js';

const TICK = 1e5; // 100 Hz clock ticks in 100 ns units
const text = f => fsp.readFile(f, 'utf8').catch(() => '');
const fields = body => Object.fromEntries([...body.matchAll(/^([\w()]+):\s+(\d+)/gm)].map(m => [m[1], +m[2]]));

export async function readSnapshot(root = '/proc') {
  const [stat, mem, dir] = await Promise.all([text(path.join(root, 'stat')), text(path.join(root, 'meminfo')), fsp.readdir(root)]);
  const boot = +/btime (\d+)/.exec(stat)?.[1] || 0;
  const cpus = [...stat.matchAll(/^cpu\d+ (.+)$/gm)].map(m => {
    const [user, nice, system, idle, iowait, irq, soft] = m[1].split(' ').map(n => n * TICK);
    return { idle: idle + iowait, user: user + nice, kernel: system + irq + soft, interrupt: irq + soft };
  });
  const procs = (await Promise.all(dir.filter(d => /^\d+$/.test(d)).map(d => readProc(root, d, boot)))).filter(Boolean);
  const k = Object.fromEntries(Object.entries(fields(mem)).map(([a, b]) => [a, b * 1024]));
  const g = n => k[n] || 0;
  const kernel = g('SUnreclaim') + g('KernelStack') + g('PageTables') + g('Percpu');
  const segments = fillSegments(g('MemTotal'), {
    apps: g('AnonPages'), kernel, compressed: g('Zswap'), modified: g('Dirty'),
    cached: Math.max(0, g('Buffers') + g('Cached') + g('SReclaimable') - g('Shmem') - g('Dirty')), free: g('MemFree'),
  });
  return { time: Date.now(), procs, sys: {
    total: g('MemTotal'), installed: g('MemTotal'), available: g('MemAvailable'), commitUsed: g('Committed_AS'),
    commitLimit: Math.max(g('CommitLimit'), g('MemTotal') + g('SwapTotal')), nonpaged: kernel, paged: 0,
    handles: procs.reduce((a, p) => a + p.handles, 0), gpuShared: 0, bootMs: boot * 1000, segments, cpus } };
}

async function readProc(root, pid, boot) {
  const d = path.join(root, pid);
  const [stat, status, cmdline, io, exe, cwd, fds] = await Promise.all([
    text(d + '/stat'), text(d + '/status'), text(d + '/cmdline'), text(d + '/io'),
    fsp.readlink(d + '/exe').catch(() => ''), fsp.readlink(d + '/cwd').catch(() => ''), fsp.readdir(d + '/fd').catch(() => [])]);
  const m = /^\d+ \(([\s\S]*)\) (.+)/.exec(stat);
  if (!m) return null; // it ended while we were reading
  const f = m[2].split(' '), n = i => +f[i - 3]; // numbered as in proc(5); f[0] is field 3
  const s = fields(status), i = fields(io), kb = x => (s[x] || 0) * 1024;
  return {
    pid: +pid, ppid: n(4), start: boot * 1000 + n(22) * 10, name: m[1], path: exe, cwd, state: f[0],
    cmd: cmdline.replace(/\0+$/, '').replaceAll('\0', ' '),
    private: kb('RssAnon') + kb('VmSwap'), privWs: kb('RssAnon'), ws: kb('VmRSS'),
    handles: fds.length, threads: n(20), gdi: 0, user: 0, cpuTime: (n(14) + n(15)) * TICK,
    read: i.read_bytes || 0, write: i.write_bytes || 0, gpu: 0,
    system: +pid <= 2 || n(4) === 2 || /^(systemd|dbus-daemon|gdm|Xorg|gnome-shell|init)/.test(m[1]),
  };
}

export function zombies(s) {
  const names = new Map(s.procs.map(p => [p.pid, p.name]));
  return s.procs.filter(p => p.state === 'Z').map(p => ({ pid: p.pid, name: p.name, ppid: p.ppid, parentName: names.get(p.ppid) }));
}

export function desktopEntry(body) {
  const sec = body.split(/^\[/m).find(s => s.startsWith('Desktop Entry]')) || '';
  const get = k => new RegExp(`^${k}=(.*)$`, 'm').exec(sec)?.[1].trim() ?? '';
  return { name: get('Name'), command: get('Exec').replace(/\s*%[a-zA-Z]/g, '').trim(), enabled: get('Hidden') !== 'true' && get('X-GNOME-Autostart-enabled') !== 'false' };
}

const dpkgQuery = args => new Promise((ok, bad) => execFile('dpkg-query', args, { timeout: 10000 }, (e, out) => e ? bad(e) : ok(out)));
/** The version of a running program, or '' if nothing says it or the file was replaced after the program started. */
export async function packageVersion(p, { root = '/', dpkg = dpkgQuery } = {}) {
  if (!p.path || p.path.endsWith(' (deleted)')) return '';
  const snap = /^\/snap\/([^/]+)\/([^/]+)\//.exec(p.path);
  if (snap) return /^version:\s*['"]?([^'"\s]+)/m.exec(await text(path.join(root, 'snap', snap[1], snap[2], 'meta/snap.yaml')))?.[1] ?? '';
  if (p.path.startsWith('/app/')) { const c = /^app-commit=(\w{8})/m.exec(await text(path.join(root, 'proc', String(p.pid), 'root/.flatpak-info'))); return c ? 'build ' + c[1] : ''; }
  if (!/^\/(usr\/(?!local\/)|bin\/|sbin\/|lib\/|opt\/)/.test(p.path)) return '';
  for (const f of new Set([p.path, p.path.replace(/^\/usr(?=\/(bin|sbin|lib)\/)/, '')])) // older packages still list /bin
    try { return (await dpkg(['-W', '-f=${Version}', (await dpkg(['-S', f])).split(/[:,]/)[0]])).trim().replace(/^\d+:/, ''); } catch { /* no package owns it under this name */ }
  return '';
}

export class LinuxCollector {
  versions = new Map();
  /** Asks the package manager once for each file, and again when the file has changed. */
  async version(p) {
    const at = await fsp.stat(p.path).then(s => s.ctimeMs, () => 0), k = p.path + '|' + at + (p.path?.startsWith('/app/') ? '|' + p.pid : '');
    if (!this.versions.has(k)) { if (this.versions.size > 500) this.versions.clear(); this.versions.set(k, await packageVersion(p)); }
    return this.versions.get(k);
  }
  platform = 'linux';
  async start() {}
  stop() {}
  sample() { return readSnapshot(); }
  async zombies(last) { return zombies(last); }

  /** Kernel slab caches: the Linux counterpart of pool tags. Readable by root only. */
  async tags() {
    return (await text('/proc/slabinfo')).split('\n').slice(2).map(l => l.trim().split(/\s+/)).filter(f => f.length > 5)
      .map(f => ({ tag: f[0], nonpaged: f[2] * f[3], paged: 0, live: +f[1], drivers: [] }));
  }
  async drivers() { return {}; }

  async inspect(pid) {
    const maps = await text(`/proc/${pid}/smaps`);
    if (!maps) return { kinds: [], files: [], largest: [], threads: [], handles: [], note: 'This process belongs to another user. Run WhoAteMyRAM as root to look inside.' };
    const kinds = new Map(), files = new Map(), largest = [];
    const add = (m, k, b) => { const r = m.get(k) ?? { label: k, bytes: 0, count: 0 }; r.bytes += b; r.count++; m.set(k, r); };
    for (const block of maps.split(/\n(?=[0-9a-f]+-[0-9a-f]+ )/)) {
      const name = block.split('\n')[0].split(/\s+/).slice(5).join(' ');
      const f = fields(block), rss = (f.Rss || 0) * 1024;
      if (!rss) continue;
      add(kinds, name === '[heap]' ? 'Heap' : name.startsWith('[stack') ? 'Stacks' : !name || name.startsWith('[anon') ? 'Private data' : name.startsWith('/') ? 'Files and libraries' : 'Other', rss);
      if (name.startsWith('/')) add(files, name, rss); else largest.push({ label: name || 'Private data', bytes: rss, count: 1 });
    }
    const top = l => [...l].sort((a, b) => b.bytes - a.bytes).slice(0, 12);
    const threads = async () => Object.fromEntries(await Promise.all((await fsp.readdir(`/proc/${pid}/task`)).map(async t => {
      const m = /\(([\s\S]*)\) (.+)/.exec(await text(`/proc/${pid}/task/${t}/stat`));
      const f = m?.[2].split(' ') ?? [];
      return [t, { name: m?.[1] ?? '', ticks: +f[11] + +f[12] || 0 }];
    })));
    const a = await threads(); await new Promise(r => setTimeout(r, 600)); const b = await threads();
    const use = Object.entries(b).map(([tid, x]) => ({ tid: +tid, module: x.name, cpu: (x.ticks - (a[tid]?.ticks ?? x.ticks)) / 0.6 }));
    const fd = new Map();
    for (const n of await fsp.readdir(`/proc/${pid}/fd`).catch(() => [])) {
      const l = await fsp.readlink(`/proc/${pid}/fd/${n}`).catch(() => '');
      if (l) add(fd, l.startsWith('/') ? 'File' : l.replace(/:?\[.*/, ''), 0);
    }
    return { kinds: top(kinds.values()), files: top(files.values()), largest: top(largest), threads: use.sort((x, y) => y.cpu - x.cpu).slice(0, 8), handles: [...fd.values()].sort((x, y) => y.count - x.count) };
  }

  async startup() {
    const out = [];
    for (const dir of ['/etc/xdg/autostart', path.join(os.homedir(), '.config/autostart')])
      for (const f of await fsp.readdir(dir).catch(() => []))
        if (f.endsWith('.desktop')) out.push({ ...desktopEntry(await text(path.join(dir, f))), source: dir });
    return out;
  }
  async kill(pid, start) {
    const p = await readProc('/proc', String(pid), +/btime (\d+)/.exec(await text('/proc/stat'))[1]);
    if (!p || p.start !== start) throw new Error('That process has already ended.');
    process.kill(pid, 'SIGTERM');
  }
}
