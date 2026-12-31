// Ties the parts together: sampling rhythm, deep scan, actions, settings.
import fs from 'node:fs';
import path from 'node:path';
import { Engine, size } from './engine.js';
import { base, task } from './owner.js';
import { Advisor } from './advisor.js';
import { scanSpace, drives } from './space.js';
import { Updates } from './updates.js';
import * as platform from './platform.js';

const FAST = 2000, SLOW = 10000;
// Tags whose meaning is documented by Microsoft (pooltag.txt).
const KNOWN = { MmSt: 'maps of open files', HalD: 'buffers for hardware transfers', EtwB: 'event tracing buffers', Ntff: 'NTFS file records', FMfn: 'file names kept by filter drivers', CM25: 'the registry', Toke: 'security tokens', Thre: 'threads', Proc: 'processes', File: 'open files', Even: 'events', NVRM: 'NVIDIA graphics driver' };

export function exeOf(cmd) {
  return (/^\s*"([^"]+)"/.exec(cmd) ?? /^\s*(.+?\.exe)(?=\s|$)/i.exec(cmd) ?? /^\s*(\S+)/.exec(cmd) ?? [])[1] ?? '';
}

export class App {
  constructor({ collector, dir }) {
    this.collector = collector; this.dir = dir;
    this.engine = new Engine({ dir });
    this.driverMap = {}; this.result = null; this.lastAsk = 0; this.error = null;
    this.prefs = { background: true }; this.chosen = false; // chosen: the user has set it, so it counts even without a tray icon
    try { this.prefs.background = JSON.parse(fs.readFileSync(path.join(dir, 'settings.json'), 'utf8')).background === true; this.chosen = true; } catch { /* first run */ }
    this.updates = new Updates({ dir, version: p => collector.version?.(p) ?? '' });
    this.advisor = new Advisor({ dir, kill: (pid, start) => this.kill(pid, start) });
  }

  async tick() {
    const s = await this.collector.sample();
    if (!this.engine.last) this.engine.adoptTags(s.sys.bootMs);
    this.engine.ingest(s);
    const now = Date.now();
    if (now - (this.tagsAt || 0) > 30000) { this.tagsAt = now; await this.readKernel(); }
    if (now - (this.savedAt ??= now) > 300000) { this.savedAt = now; this.engine.save(); }
    if (now - (this.notedAt || 0) > 300000) { this.notedAt = now; await this.watch(s.procs); }
    if (this.timer && now - (this.lookedAt || 0) > 600000) this.advice().catch(() => {}); // look for unused things every ten minutes
    this.onTick?.();
  }
  /** Notes how much each program holds and in which version. A record that cannot be written must not stop the readings. */
  async watch(procs) {
    try { await this.updates.note(procs); } catch { /* disk full or read-only */ }
    this.engine.changes = this.updates.changes();
  }
  watched() { return { changes: this.engine.changes, programs: this.updates.programs, since: this.updates.since }; }
  async readKernel() {
    const [tags, zombies] = [await this.collector.tags(), await this.collector.zombies(this.engine.last)];
    for (const t of tags) { t.drivers = this.driverMap[t.raw] ?? []; t.owner = KNOWN[t.tag]; }
    this.engine.setTags(Math.round(Date.now() / 1000), tags);
    this.engine.setZombies(zombies);
  }
  /** Looks for what is not used. Reads only. */
  advice() {
    this.lookedAt = Date.now();
    return this.looking ??= this.advisor.look(this.engine.last?.procs ?? [], this.engine.findings()).finally(() => (this.looking = null));
  }
  async change(what, list) {
    if (!Array.isArray(list) || list.some(i => typeof i !== 'string')) throw new Error('Nothing is ticked.');
    const r = await this.advisor[what](list);
    return { ...r, advice: await this.advice() };
  }
  safe() { return this.advisor.tips.filter(t => t.safe).length; }
  /** The numbers for the tray menu. */
  brief(findings = this.engine.findings()) {
    const l = this.engine.live(), s = l.sys, top = l.groups?.filter(g => !g.procs.every(p => p.system || p.pid === process.pid)).sort((a, b) => b.privWs - a.privWs)[0];
    return { total: s.total, available: s.available, cpu: l.cpu, eater: top && top.privWs >= s.total / 10 ? { label: top.label, bytes: top.privWs } : null, safe: this.safe(), serious: findings.filter(f => f.severity !== 'info').length };
  }
  run() {
    const loop = async () => {
      try { await this.tick(); this.error = null; } catch (e) { this.error = e.message; }
      if (!this.closed) this.timer = setTimeout(loop, Date.now() - this.lastAsk < 10000 ? FAST : SLOW);
    };
    return loop();
  }
  close() {
    this.closed = true; clearTimeout(this.timer);
    try { this.engine.save(); } catch { /* disk full or read-only: nothing useful to do while closing */ }
    this.collector.stop();
  }

  live() {
    const slow = Date.now() - this.lastAsk > 10000;
    this.lastAsk = Date.now();
    if (slow && this.timer) { clearTimeout(this.timer); this.run(); }
    const l = this.engine.live();
    for (const g of l.groups ?? []) for (const p of g.procs) { p.task = task(p); delete p.cmd; }
    return { ...l, error: this.error, self: process.pid, safe: this.safe(), findings: this.engine.findings() };
  }
  findings() { return this.engine.findings(); }
  layers() { return this.engine.layers(); }
  history() { return this.engine.history(); }
  lastScan() {
    return { tags: [...this.engine.tags].sort((a, b) => b.nonpaged + b.paged - a.nonpaged - a.paged).slice(0, 40), zombies: this.engine.zombies, deep: this.result };
  }
  async process(pid, start) {
    const p = this.engine.process(pid, start);
    if (!p) throw new Error('That process has already ended.');
    return { ...p, task: task(p), inside: await this.collector.inspect(pid) };
  }

  /** Reads driver files, start-up programs and disk usage: too heavy to repeat all the time. */
  scan() {
    return this.scanning ??= this.deepScan().finally(() => (this.scanning = null));
  }
  async deepScan() {
    const t0 = Date.now();
    await this.readKernel();
    const top = this.engine.tags.filter(t => t.raw).sort((a, b) => b.nonpaged + b.paged - a.nonpaged - a.paged).slice(0, 40).map(t => t.raw);
    const [space, disks] = await Promise.all([scanSpace(), drives(), (async () => {
      this.driverMap = await this.collector.drivers(top);
      this.items = await this.collector.startup();
      await this.readKernel();
    })()]);
    const startup = this.items.map(i => {
      const exe = exeOf(i.command), name = base(exe).toLowerCase();
      const run = this.engine.last.procs.filter(p => p.name.toLowerCase() === name);
      return { ...i, exe, running: run.length > 0, private: run.reduce((a, p) => a + p.private, 0), cpuSeconds: run.reduce((a, p) => a + p.cpuTime, 0) / 1e7 };
    }).sort((a, b) => b.private - a.private);
    this.result = { at: Date.now(), took: Date.now() - t0, startup, space, drives: disks };
    return this.lastScan();
  }

  target(pid, start) {
    const p = this.engine.last?.procs.find(x => x.pid === pid && x.start === start);
    if (!p) throw new Error('That process has already ended.');
    return p;
  }
  async kill(pid, start) {
    const p = this.target(pid, start);
    if (p.system) throw new Error(`${p.name} is part of the operating system. Ending it would crash the computer or log you out.`);
    if (pid === process.pid || pid === this.collector.child?.pid) throw new Error('This is WhoAteMyRAM itself. Close its window instead.');
    await this.collector.kill(pid, start);
    await this.tick();
    return { ok: true };
  }
  reveal(pid, start) {
    const p = this.target(pid, start);
    if (!p.path) throw new Error('The location of this program is not readable.');
    platform.reveal(p.path);
    return { ok: true };
  }

  settings() { return { background: this.prefs.background, autostart: platform.autostart() }; }
  setSettings(b) {
    if (typeof b.background === 'boolean') {
      this.prefs.background = b.background; this.chosen = true;
      fs.mkdirSync(this.dir, { recursive: true });
      fs.writeFileSync(path.join(this.dir, 'settings.json'), JSON.stringify(this.prefs));
    }
    if (typeof b.autostart === 'boolean') platform.setAutostart(b.autostart);
    return this.settings();
  }

  report() {
    const l = this.engine.live(), s = l.sys, out = [`# WhoAteMyRAM report, ${new Date(l.time).toLocaleString()}`, '',
      `RAM ${size(s.total)}, available ${size(s.available)}. Reserved by programs ${size(s.commitUsed)} of ${size(s.commitLimit)}. CPU ${l.cpu.toFixed(0)}%.`, '', '## Where the RAM is', ''];
    for (const g of s.segments) out.push(`- ${g.label}: ${size(g.bytes)}`);
    out.push('', '## Findings', '');
    for (const f of this.engine.findings()) out.push(`### ${f.title} (${f.severity})`, '', ...f.evidence.map(e => '- ' + e), '', f.advice, '');
    out.push('## Largest programs', '', '| Program | Memory | In RAM | CPU | Processes |', '|---|---|---|---|---|');
    for (const g of l.groups.slice(0, 25)) out.push(`| ${g.label.replaceAll('|', '/')} | ${size(g.private)} | ${size(g.privWs)} | ${g.cpu.toFixed(1)}% | ${g.procs.length} |`);
    out.push('', '## Kernel memory by tag', '');
    for (const t of this.lastScan().tags.slice(0, 15)) out.push(`- ${t.tag.trim()}: ${size(t.nonpaged + t.paged)} ${[t.owner, ...t.drivers.slice(0, 2)].filter(Boolean).join(', ')}`);
    return { name: `whoatemyram-report-${new Date().toISOString().slice(0, 16).replace(':', '')}.md`, text: out.join('\n') };
  }
}
