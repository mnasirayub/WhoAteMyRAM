// Update Watch: compares how much memory a program holds before and after an update.
// Keeps one short line for each program and day, only on this computer.
import fs from 'node:fs';
import path from 'node:path';
import { owner, runtimeOf } from './owner.js';

const MB = 2 ** 20, MAYBE = 4, CERTAIN = 7; // days on each side
const WINDOW = 14, ENOUGH = 6, NEWS = 30, KEEP = 60, SMALLEST = 30, SETTLED = 600; // days, readings of 5 minutes, days, days, MB, seconds
const STEP = 50, SHARE = 0.15;
const pad = n => String(n).padStart(2, '0'), dayOf = d => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
const ago = (now, n) => dayOf(new Date(now.getFullYear(), now.getMonth(), now.getDate() - n, 12));
const middle = l => [...l].sort((a, b) => a - b)[l.length >> 1];
const clean = s => String(s ?? '').replaceAll('|', '/').replace(/[\r\n]+/g, ' ').trim();
/** True if the number of processes changed so much that the program may be doing different work. */
export const unlike = (a, b) => Math.abs(a - b) >= 2 && Math.max(a, b) > 1.25 * Math.min(a, b);
export const heavier = c => /heavier$/.test(c.effect), lighter = c => /lighter$/.test(c.effect), sure = c => c.effect === 'heavier' || c.effect === 'lighter';

function read(line) {
  const f = line.split('|'), numbers = s => s.split(',').map(n => /^\d+$/.test(n) ? +n : NaN);
  if (f.length !== 7 || !/^\d{4}-\d\d-\d\d$/.test(f[0]) || !(+f[4] >= 1)) return null;
  const mb = numbers(f[5]), procs = numbers(f[6]);
  return [...mb, ...procs].some(Number.isNaN) ? null : { day: f[0], key: f[1], version: f[2], label: f[3], count: +f[4], mb, procs };
}

function judge(a, b) {
  const x = a.map(d => middle(d.mb)), y = b.map(d => middle(d.mb)), procs = l => l.length ? middle(l.map(d => middle(d.procs))) : 0;
  const before = x.length ? middle(x) : 0, after = y.length ? middle(y) : 0, step = after - before;
  const c = { effect: 'learning', daysBefore: a.length, daysAfter: b.length, split: a.length, bars: [...x, ...y].map(m => m * MB), before: before * MB, after: after * MB, procsBefore: procs(a), procsAfter: procs(b), agree: 0.5 };
  c.percent = before ? Math.round(Math.abs(step) / before * 100) : 0;
  if (a.length < MAYBE || b.length < MAYBE) return c;
  c.effect = 'same';
  c.agree = x.reduce((n, p) => n + y.reduce((m, q) => m + (q > p ? 1 : q === p ? 0.5 : 0), 0), 0) / (x.length * y.length);
  const agree = Math.max(c.agree, 1 - c.agree);
  if (Math.abs(step) < Math.max(STEP, before * SHARE) || agree < 0.9 || c.agree > 0.5 !== step > 0) return c;
  if ((middle(y.slice(0, 3)) - middle(x.slice(-3))) / step < 0.5) return c; // it was changing anyway
  const certain = a.length >= CERTAIN && b.length >= CERTAIN && agree >= 0.95 && !unlike(c.procsBefore, c.procsAfter);
  c.effect = (certain ? '' : 'maybe-') + (step > 0 ? 'heavier' : 'lighter');
  return c;
}
const rank = c => (sure(c) ? 10 : 0) + Math.abs(c.agree - 0.5) * 10 + Math.min(0.9, Math.abs(c.after - c.before) / Math.max(1, c.after + c.before));

/** Judges the updates of one program, oldest day first, and returns the one that made the clearest step,
 *  or else the latest one. Null if there was none. */
export function compare(all, now) {
  const news = ago(now, NEWS); let best = null, latest = null;
  for (let i = 1; i < all.length; i++) {
    if (all[i].version === all[i - 1].version || all[i].day < news) continue;
    const old = new Set(all.slice(0, i).map(d => d.version));
    if (all.slice(i).some(d => old.has(d.version))) continue; // used side by side
    const enough = l => l.filter(d => d.count >= ENOUGH).slice(-WINDOW), last = all.at(-1);
    latest = { key: last.key, label: last.label, from: all[i - 1].version, to: all[i].version, now: last.version, day: all[i].day, ...judge(enough(all.slice(0, i)), enough(all.slice(i))) };
    if ((heavier(latest) || lighter(latest)) && (!best || rank(latest) > rank(best))) best = latest;
  }
  return best ?? latest;
}

export class Updates {
  constructor({ dir, version }) {
    this.file = path.join(dir, 'updates.txt'); this.version = version; this.list = [];
    try { this.list = fs.readFileSync(this.file, 'utf8').split('\n').map(read).filter(Boolean); } catch { /* first run */ }
  }
  /** Adds one reading of every program that has settled. `version` answers '' if it cannot tell. */
  async note(procs, now = new Date()) {
    const today = dayOf(now), oldest = ago(now, KEEP), apps = new Map();
    this.list = this.list.filter(d => d.day >= oldest);
    for (const d of this.list) if (d.day !== today && d.mb.length > 1) { d.mb = [middle(d.mb)]; d.procs = [middle(d.procs)]; }
    for (const p of procs) {
      if (p.system || runtimeOf(p)) continue;
      const o = owner(p); if (!o.key.startsWith('app:') || o.key === 'app:self') continue;
      const g = apps.get(o.key) ?? { label: o.label, bytes: 0, procs: [] }; g.bytes += p.private; g.procs.push(p); apps.set(o.key, g);
    }
    for (const [key, g] of apps) {
      if (g.bytes < SMALLEST * MB || now - Math.min(...g.procs.map(p => p.start)) < SETTLED * 1000) continue;
      const paths = new Map(g.procs.map(p => [p.path, p])), found = new Set();
      for (const p of paths.values()) found.add(clean(await this.version(p)));
      const [version] = found; if (found.size !== 1 || !version) continue;
      let d = this.list.find(d => d.day === today && d.key === key && d.version === version);
      if (!d) this.list.push(d = { day: today, key, version, count: 0, mb: [], procs: [] });
      d.label = clean(g.label); d.count++; d.mb.push(Math.floor(g.bytes / MB)); d.procs.push(g.procs.length);
    }
    fs.mkdirSync(path.dirname(this.file), { recursive: true });
    fs.writeFileSync(this.file + '.tmp', this.list.map(d => [d.day, d.key, d.version, d.label, d.count, d.mb.join(), d.procs.join()].join('|') + '\n').join(''));
    fs.renameSync(this.file + '.tmp', this.file);
  }
  /** The updates of the last 30 days: heavier programs first, then lighter ones, then the rest. */
  changes(now = new Date()) {
    const by = new Map(), order = c => heavier(c) ? 0 : lighter(c) ? 1 : c.effect === 'same' ? 2 : 3;
    for (const d of this.list) by.set(d.key, [...by.get(d.key) ?? [], d]);
    return [...by.values()].map(l => compare(l, now)).filter(Boolean).sort((a, b) => order(a) - order(b) || sure(b) - sure(a) || Math.abs(b.after - b.before) - Math.abs(a.after - a.before));
  }
  get programs() { return new Set(this.list.map(d => d.key)).size; }
  get since() { return this.list.reduce((a, d) => !a || d.day < a ? d.day : a, null); }
}
