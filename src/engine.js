// Turns raw samples into rates, owners, trends and findings.
import fs from 'node:fs';
import path from 'node:path';
import { Series, analyse } from './trend.js';
import { owner, runtimeOf, stem, projectDir } from './owner.js';
import { heavier, sure, unlike } from './updates.js';

const MB = 2 ** 20, GB = 2 ** 30, CORE = 1e7; // CPU counters tick 1e7 times per core-second
const STEP = 5, CAP = 240, WARMUP = 60;
const RULES = {
  private: { minGrowth: 20 * MB, minRel: 0.05 },
  handles: { minGrowth: 200, minRel: 0.1 },
  threads: { minGrowth: 20, minRel: 0.2 },
  gdi: { minGrowth: 100, minRel: 0.1 },
  user: { minGrowth: 100, minRel: 0.1 },
};
const POOL_RULE = { minGrowth: 30 * MB, minRel: 0.05 };
const RANK = { critical: 0, warning: 1, info: 2 };
const leaking = r => r?.verdict === 'suspected' || r?.verdict === 'likely';

export const size = b => b >= GB ? (b / GB).toFixed(1) + ' GB' : b >= MB ? Math.round(b / MB) + ' MB' : Math.round(b / 1024) + ' KB';
export const span = s => s >= 172800 ? Math.round(s / 86400) + ' days' : s >= 5400 ? (s / 3600).toFixed(1) + ' hours' : s >= 90 ? Math.round(s / 60) + ' minutes' : Math.round(s) === 1 ? '1 second' : Math.round(s) + ' seconds';
const date = d => new Date(d + 'T12:00').toLocaleDateString('en-GB', { day: 'numeric', month: 'long' });
const own = p => owner(p).key === 'app:self'; // detached and quiet on purpose
const id = p => p.pid + ':' + p.start;

export class Engine {
  constructor({ dir } = {}) {
    this.dir = dir;
    this.tracks = new Map(); // pid:start -> history of one process
    this.sys = Object.fromEntries(['cpu', 'used', 'commit', 'nonpaged', 'paged'].map(k => [k, new Series(600, 2)]));
    this.ground = new Series(180, 2); this.names = {}; // what filled RAM over time
    this.tagSeries = new Map();
    this.changes = []; // what updates did, see updates.js
    this.tags = []; this.zombies = []; this.last = null; this.cpu = 0; this.cores = []; this.interrupt = 0;
    this.load();
  }

  ingest(s) {
    const prev = this.last, t = Math.round(s.time / 1000), dt = prev ? (s.time - prev.time) / 1000 : 0;
    const before = new Map(prev?.procs.map(p => [id(p), p]));
    const n = s.sys.cpus.length || 1;
    for (const p of s.procs) {
      const b = before.get(id(p));
      const rate = f => b && dt > 0 ? Math.max(0, p[f] - b[f]) / dt : 0;
      p.cpu = Math.min(100, rate('cpuTime') / CORE / n * 100);
      p.readRate = rate('read'); p.writeRate = rate('write');
      this.track(p, t);
    }
    if (prev && dt > 0) this.cpuUse(prev.sys.cpus, s.sys.cpus);
    this.last = s;
    this.sys.used.add(t, s.sys.total - s.sys.available);
    this.sys.commit.add(t, s.sys.commitUsed);
    this.sys.nonpaged.add(t, s.sys.nonpaged);
    this.sys.paged.add(t, s.sys.paged);
    if (prev) this.sys.cpu.add(t, this.cpu);
    this.layer(s, t);
    const alive = new Set(s.procs.map(id));
    for (const k of this.tracks.keys()) if (!alive.has(k)) this.tracks.delete(k);
  }

  /** Remembers what filled RAM at this moment: the kinds of memory and the 16 largest programs. */
  layer(s, t) {
    const last = this.ground.p.at(-1);
    if (last && t - last[0] < this.ground.step) return;
    const apps = new Map(), kinds = Object.fromEntries((s.sys.segments ?? []).map(x => [x.key, x.bytes]));
    for (const p of s.procs) {
      if (/^mem(ory )?compression$/i.test(p.name)) continue; // has its own layer
      const o = owner(p);
      this.names[o.key] = o.label;
      apps.set(o.key, (apps.get(o.key) ?? 0) + p.privWs);
    }
    this.ground.add(t, { kinds, apps: Object.fromEntries([...apps].sort((a, b) => b[1] - a[1]).slice(0, 16)) });
    const kept = new Set(this.ground.p.flatMap(x => Object.keys(x[1].apps)));
    for (const k of Object.keys(this.names)) if (!kept.has(k)) delete this.names[k];
  }
  layers() { return { names: this.names, points: this.ground.p }; }

  track(p, t) {
    let tr = this.tracks.get(id(p));
    if (!tr) this.tracks.set(id(p), tr = { cpu: new Series(CAP, STEP) });
    tr.cpu.add(t, p.cpuTime);
    if (p.start / 1000 + WARMUP > t) return; // start-up growth is not evidence
    for (const k in RULES) (tr[k] ??= new Series(CAP, STEP)).add(t, p[k]);
  }

  cpuUse(a, b) {
    let busy = 0, all = 0, intr = 0;
    this.cores = b.map((c, i) => {
      const d = k => Math.max(0, c[k] - (a[i]?.[k] ?? c[k]));
      const work = d('user') + d('kernel'), total = work + d('idle');
      busy += work; all += total; intr += d('interrupt');
      return total ? work / total * 100 : 0;
    });
    if (all) { this.cpu = busy / all * 100; this.interrupt = intr / all * 100; }
  }

  trend(pid, start) {
    const tr = this.tracks.get(pid + ':' + start);
    if (!tr) return null;
    return Object.fromEntries(Object.keys(RULES).map(k => [k, analyse(tr[k]?.p ?? [], RULES[k])]));
  }

  /** Average load in percent of one core over at least `secs`, or null if not watched that long. */
  load1(p, secs) {
    const pts = this.tracks.get(id(p))?.cpu.p ?? [], end = pts.at(-1);
    for (let i = pts.length - 1; i >= 0; i--)
      if (end[0] - pts[i][0] >= secs) return (end[1] - pts[i][1]) / CORE / (end[0] - pts[i][0]) * 100;
    return null;
  }

  setTags(t, tags) {
    this.tags = tags;
    for (const g of [...tags].sort((a, b) => b.nonpaged + b.paged - a.nonpaged - a.paged).slice(0, 60)) {
      if (!this.tagSeries.has(g.tag)) this.tagSeries.set(g.tag, new Series(CAP, STEP));
      this.tagSeries.get(g.tag).add(t, g.nonpaged + g.paged);
    }
    for (const g of tags) {
      const s = this.tagSeries.get(g.tag);
      if (s) g.trend = analyse(s.p, POOL_RULE);
    }
  }
  setZombies(z) { this.zombies = z; }

  live() {
    const s = this.last;
    if (!s) return { ready: false };
    const groups = new Map();
    for (const p of s.procs) {
      const o = owner(p);
      let g = groups.get(o.key);
      if (!g) groups.set(o.key, g = { key: o.key, label: o.label, dir: o.dir, private: 0, privWs: 0, cpu: 0, handles: 0, threads: 0, io: 0, gpu: 0, verdict: 'stable', procs: [] });
      const t = this.trend(p.pid, p.start), bad = Object.values(t).find(r => r.verdict === 'likely') || Object.values(t).find(leaking);
      const verdict = bad?.verdict ?? t.private.verdict;
      const io = p.readRate + p.writeRate;
      g.private += p.private; g.privWs += p.privWs; g.cpu += p.cpu; g.handles += p.handles; g.threads += p.threads; g.io += io; g.gpu += p.gpu || 0;
      if (leaking(bad)) g.verdict = verdict;
      g.procs.push({ pid: p.pid, start: p.start, name: p.name, private: p.private, privWs: p.privWs, ws: p.ws, cpu: p.cpu, handles: p.handles, threads: p.threads, io, gpu: p.gpu || 0, verdict, system: !!p.system, cmd: p.cmd });
    }
    const list = [...groups.values()].sort((a, b) => b.private - a.private);
    for (const g of list) {
      g.procs.sort((a, b) => b.private - a.private);
      g.spark = this.spark(g.procs);
    }
    const { cpus, ...sys } = s.sys;
    return { ready: true, time: s.time, cpu: this.cpu, cores: this.cores, interrupt: this.interrupt, sys, groups: list, processes: s.procs.length };
  }

  spark(procs) {
    const p = this.tracks.get(procs[0].pid + ':' + procs[0].start)?.private?.p ?? [];
    const every = Math.max(1, Math.floor(p.length / 24));
    return p.filter((_, i) => i % every === 0).map(x => x[1]);
  }

  history() { return Object.fromEntries(Object.entries(this.sys).map(([k, s]) => [k, s.p])); }
  process(pid, start) {
    const p = this.last?.procs.find(x => x.pid === pid && x.start === start);
    if (!p) return null;
    const tr = this.tracks.get(id(p));
    const parent = this.parent(p);
    const { cpuTime, ...info } = p;
    return { ...info, cpuSeconds: cpuTime / CORE, owner: owner(p), parent: parent && { pid: parent.pid, name: parent.name },
      trend: this.trend(pid, start), series: Object.fromEntries(Object.keys(RULES).map(k => [k, tr[k]?.p ?? []])) };
  }
  /** A process younger than its child only reuses the PID; it is not the parent. */
  parent(p) {
    this.byPid = this.byPidOf === this.last ? this.byPid : new Map(this.last.procs.map(x => [x.pid, x]));
    this.byPidOf = this.last;
    const q = this.byPid.get(p.ppid);
    return q && q.start <= p.start ? q : null;
  }

  findings() {
    const s = this.last, out = [];
    if (!s) return out;
    const add = (kind, severity, title, evidence, advice, bytes = 0, p) =>
      out.push({ id: `${kind}:${p ? id(p) : title}`, kind, severity, title, evidence, advice, bytes, pid: p?.pid, start: p?.start });
    const total = s.sys.total, now = s.time / 1000;
    const called = p => { const o = owner(p); return `${o.label} (${stem(p.name)}, PID ${p.pid})`; };
    const orphans = new Set();

    for (const p of s.procs) {
      const t = this.trend(p.pid, p.start), m = t.private;
      if (leaking(m)) {
        const room = s.sys.commitLimit - s.sys.commitUsed, hours = room / m.perHour;
        const ev = [`Grew by ${size(m.growth)} in ${span(m.span)}, about ${size(m.perHour)} per hour`, m.reason, `Now holds ${size(p.private)}`];
        if (hours < 72) ev.push(`At this rate the whole system runs out of memory in about ${span(hours * 3600)}`);
        add('memory-leak', m.verdict === 'likely' && (m.growth > GB || hours < 24) ? 'critical' : 'warning',
          `${called(p)} ${m.verdict === 'likely' ? 'is leaking memory' : 'may be leaking memory'}`, ev,
          'Restart it to get the memory back now. If it grows again, update it or report the leak to its developer.', m.growth, p);
      }
      for (const [k, what] of [['handles', 'handles'], ['threads', 'threads'], ['gdi', 'graphics objects'], ['user', 'window objects']]) {
        const r = t[k];
        if (leaking(r)) add(k === 'handles' ? 'handle-leak' : k + '-leak', 'warning', `${called(p)} keeps opening ${what} without closing them`,
          [`Up by ${Math.round(r.growth)} in ${span(r.span)}, now ${p[k]}`, r.reason], 'Restart it. Each open object also holds kernel memory that is not counted against the program.', 0, p);
      }
      if (p.pid > 4 && p.handles > 10000 && !leaking(t.handles))
        add('handle-count', 'warning', `${called(p)} holds ${p.handles.toLocaleString('en')} handles`, ['Most programs stay under 2,000', t.handles.verdict === 'learning' ? 'Not watched long enough to say whether it is still growing' : 'Not growing at the moment'], 'If it has been running for days, a restart releases them.', 0, p);
      if (p.gdi > 7000 || p.user > 7000)
        add('gdi-count', 'critical', `${called(p)} is close to the 10,000 graphics object limit`, [`${p.gdi} GDI and ${p.user} window objects`], 'Save your work in it and restart it. At the limit it stops drawing or crashes.', 0, p);

      const busy = this.load1(p, 180);
      if (busy !== null && busy > 80 && p.pid > 4)
        add('cpu', busy > 300 ? 'critical' : 'warning', `${called(p)} has kept the CPU busy for minutes`, [`Average of ${(busy / 100).toFixed(1)} cores over the last 3 minutes`], 'Normal while it builds, scans or renders. If it should be doing nothing, restart it.', 0, p);

      const age = now - p.start / 1000;
      if (!own(p) && runtimeOf(p) && !p.services?.length && !p.system && p.ppid > 1 && !this.parent(p) && age > 600) {
        orphans.add(p.pid);
        add('orphan', 'warning', `${called(p)} was left behind`, [`The program that started it (PID ${p.ppid}) has closed`, `Running for ${span(age)}, holding ${size(p.private)}`, p.cmd ? `Command: ${p.cmd.slice(0, 160)}` : ''].filter(Boolean),
          'Usually a dev server or build tool that outlived its terminal or editor. End it if you are not using it.', p.private, p);
      }
      const idle = this.load1(p, 600);
      if (!own(p) && idle !== null && idle < 0.5 && p.private > 200 * MB && !p.system && !orphans.has(p.pid) && !p.services?.length)
        add('idle', 'info', `${called(p)} is doing nothing but holds ${size(p.private)}`, [`Used ${idle.toFixed(2)}% of one core over the last 10 minutes or more`, `${size(p.privWs)} of it is in RAM right now`], 'Close it if you do not need it.', p.private, p);
    }

    const same = new Map();
    for (const p of s.procs) if (!own(p) && runtimeOf(p) && p.cmd) {
      const k = p.cmd + '|' + p.cwd;
      same.set(k, [...(same.get(k) ?? []), p]);
    }
    for (const ps of same.values()) {
      const pids = new Set(ps.map(p => p.pid)), parents = new Set();
      const roots = ps.filter(p => !pids.has(p.ppid) && !parents.has(p.ppid) && parents.add(p.ppid));
      if (roots.length > 1) {
        const extra = roots.slice(1).reduce((a, p) => a + p.private, 0);
        add('duplicate', 'warning', `${owner(ps[0]).label} is running ${roots.length} times`, [`Same command: ${ps[0].cmd.slice(0, 160)}`, `Folder: ${projectDir(ps[0]) || 'unknown'}`, `PIDs ${roots.map(p => p.pid).join(', ')}`], 'Keep one and end the others.', extra, roots.at(-1));
      }
    }

    for (const c of this.changes) if (heavier(c)) {
      const p = s.procs.filter(p => owner(p).key === c.key).sort((a, b) => b.private - a.private)[0];
      add('update', sure(c) ? 'warning' : 'info', `${c.label} ${sure(c) ? 'is' : 'may be'} ${c.percent}% heavier since version ${c.to}`, [
        `Typically held ${size(c.before)} over ${c.daysBefore} days before, and ${size(c.after)} over ${c.daysAfter} days since`,
        `Version ${c.to} was first seen on ${date(c.day)}, after ${c.from}` + (c.now !== c.to ? `. It is now at ${c.now}` : ''),
        c.agree === 1 ? 'Even its lightest day since was above its heaviest day before' : 'Nearly every day since was above the days before',
        unlike(c.procsBefore, c.procsAfter) ? `It ran ${c.procsBefore} process${c.procsBefore === 1 ? '' : 'es'} before and ${c.procsAfter} since, so part of this can be different work` : ''].filter(Boolean),
        sure(c) ? 'A restart does not help if the update is the cause. Look for a newer version, or send these numbers to its developer.' : 'Use it as usual. More days of use will show whether the update is the cause.', c.after - c.before, p);
    }

    const pool = s.sys.nonpaged + s.sys.paged, share = pool / total;
    const top = [...this.tags].sort((a, b) => b.nonpaged + b.paged - a.nonpaged - a.paged);
    const tagLine = g => `${size(g.nonpaged + g.paged)} under tag "${g.tag.trim()}"` + (g.owner ? `: ${g.owner}` : '') + (g.drivers?.length ? ` (${g.drivers.slice(0, 3).join(', ')})` : '');
    if (share > 0.07)
      add('kernel-pool', share > 0.15 ? 'critical' : share > 0.1 ? 'warning' : 'info', `The kernel and drivers hold ${size(pool)}`,
        [`${size(s.sys.nonpaged)} can never leave RAM, ${size(s.sys.paged)} can be paged out`, ...top.slice(0, 4).map(tagLine)], 'This is invisible in program lists. If one driver dominates, update that driver. A restart frees it.', pool);
    for (const g of top) if (leaking(g.trend))
      add('driver-leak', g.trend.growth > 300 * MB ? 'critical' : 'warning', `Kernel memory tagged "${g.tag.trim()}" keeps growing`, [tagLine(g), `Up ${size(g.trend.growth)} in ${span(g.trend.span)}`, g.trend.reason], 'Update the driver named here. Only a restart returns the memory.', g.trend.growth);

    const names = new Map();
    for (const z of this.zombies) names.set(z.name, [...(names.get(z.name) ?? []), z]);
    for (const [name, zs] of names) if (zs.length >= 10) {
      const from = [...new Set(zs.map(z => z.parentName).filter(Boolean))].slice(0, 3);
      add('zombie', zs.length >= 100 ? 'warning' : 'info', `${zs.length} finished copies of ${stem(name)} were never released`, ['They have exited, but another program still holds a handle to them', from.length ? `Started by ${from.join(', ')}` : 'The program that started them has closed'], 'Restarting the program that started them usually releases them. Each one costs kernel memory.');
    }

    const commit = s.sys.commitUsed / s.sys.commitLimit, avail = s.sys.available / total;
    if (commit > 0.85) add('commit', commit > 0.95 ? 'critical' : 'warning', `Programs have reserved ${Math.round(commit * 100)}% of all memory Windows can promise`, [`${size(s.sys.commitUsed)} of ${size(s.sys.commitLimit)} (RAM plus page file)`], 'At 100% programs crash, even if RAM looks free. Close the largest program or enlarge the page file.');
    if (avail < 0.1) add('pressure', avail < 0.05 ? 'critical' : 'warning', `Only ${size(s.sys.available)} of RAM is available`, ['The system is moving memory to disk, which makes everything slower'], 'Close the largest program in the list.');
    if (this.interrupt > 5) add('interrupts', 'warning', `Drivers are using ${this.interrupt.toFixed(1)}% of the CPU`, ['Time spent in hardware interrupts, which no program list shows'], 'Often a network, audio, USB or storage driver. Update drivers and unplug devices one at a time.');

    return out.sort((a, b) => RANK[a.severity] - RANK[b.severity] || b.bytes - a.bytes);
  }

  get file() { return this.dir && path.join(this.dir, 'history.json'); }
  save() {
    if (!this.dir || !this.last) return;
    const flat = s => [s.step, ...s.p.flat()];
    const procs = this.last.procs.filter(p => p.private > 10 * MB || p.handles > 1000)
      .map(p => [id(p), Object.fromEntries(Object.entries(this.tracks.get(id(p)) ?? {}).map(([k, s]) => [k, flat(s)]))]);
    const tags = [...this.tagSeries].map(([k, s]) => [k, flat(s)]);
    fs.mkdirSync(this.dir, { recursive: true });
    fs.writeFileSync(this.file + '.tmp', JSON.stringify({ boot: this.last.sys.bootMs, procs, tags }), { mode: 0o600 });
    fs.renameSync(this.file + '.tmp', this.file);
  }
  load() {
    if (!this.dir) return;
    const series = f => new Series(CAP, f[0], Array.from({ length: (f.length - 1) / 2 }, (_, i) => [f[1 + i * 2], f[2 + i * 2]]));
    try {
      const d = JSON.parse(fs.readFileSync(this.file, 'utf8'));
      this.savedTags = { boot: d.boot, tags: d.tags.map(([k, f]) => [k, series(f)]) };
      this.tracks = new Map(d.procs.map(([k, o]) => [k, Object.fromEntries(Object.entries(o).map(([n, f]) => [n, series(f)]))]));
    } catch { /* no history yet, or it is damaged: start fresh */ }
  }
  /** Kernel memory restarts from zero at boot, so old tag history only counts within one boot. */
  adoptTags(bootMs) {
    if (this.savedTags && Math.abs(this.savedTags.boot - bootMs) < 5000) this.tagSeries = new Map(this.savedTags.tags);
    this.savedTags = null;
  }
}
