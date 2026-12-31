// Decides what is worth a notification while no window is open. The desktop shows it, so its "Do not disturb" and its list keep working.
import fs from 'node:fs';
import path from 'node:path';
import { size } from './engine.js';
import { ICONS } from '../web/icons.js';

const AGAIN = 30 * 60000, COLOR = { critical: '#c93033', warning: '#a86400', info: '#2b7fd1' };
const plural = (n, one) => `${n} ${one}${n === 1 ? '' : 's'}`;

export const staying = () => ({ icon: 'Overview', tone: 'info', title: 'WhoAteMyRAM is still watching', body: 'Click its icon in the top bar to see your memory. You can turn this off in Settings.', button: 'Settings', page: 'Settings' });
export const low = ({ total, available, eater }) => ({ icon: 'Kernel', tone: 'critical', title: 'Your computer is running out of memory', button: 'See programs', page: 'Programs',
  body: `Only ${size(available)} of ${size(total)} is left. ` + (eater ? `${eater.label} holds ${size(eater.bytes)}.` : 'Many programs share the rest.') });
export const leak = f => ({ icon: 'Findings', tone: f.severity, title: f.title.replace(/ \([^()]*, PID \d+\)/, ''), body: f.evidence[0] + '.' + (f.kind === 'memory-leak' ? ` ${f.evidence[2]}.` : ''), button: 'See details', page: 'Findings' });
export const update = c => ({ icon: 'Updates', tone: 'warning', title: `${c.label} got ${c.percent}% heavier`, body: `Version ${c.to} typically holds ${size(c.after)}. Before the update it was ${size(c.before)}.`, button: 'Compare', page: 'Updates' });
export function unused(tips) {
  const l = [...tips].sort((a, b) => b.ram - a.ram), show = l.length > 4 ? 3 : l.length, ram = l.reduce((a, t) => a + t.ram, 0);
  return { icon: 'Optimize', tone: 'info', title: `${plural(l.length, 'thing')} can be stopped safely`, button: 'Review', page: 'Optimize',
    body: l.slice(0, show).map(t => t.title).join(', ') + (l.length > show ? ` and ${l.length - show} more` : '') + '. ' + (ram ? `Frees about ${size(ram)} of RAM. ` : '') + 'Nothing stops until you agree.' };
}

/** The picture of a notification: an icon of the app on a tile in the colour of its urgency. */
export const tile = ({ icon, tone }) => `<svg xmlns="http://www.w3.org/2000/svg" width="96" height="96" viewBox="0 0 48 48"><rect width="48" height="48" rx="11" fill="${COLOR[tone]}"/><path transform="translate(10 10) scale(1.1667)" d="${ICONS[icon]}" fill="none" stroke="#fff" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"/></svg>`;

export class Teller {
  constructor(dir) { this.dir = dir; this.told = new Set(); this.lowAt = -Infinity; this.open = false; }
  /** True if all of these were told before, also before a restart. Remembers them. */
  knows(ids) {
    const f = path.join(this.dir, 'told.txt'); let old = [];
    try { old = fs.readFileSync(f, 'utf8').split('\n'); } catch { /* nothing told yet */ }
    const add = ids.filter(i => !old.includes(i));
    if (add.length) try { fs.mkdirSync(this.dir, { recursive: true }); fs.appendFileSync(f, add.map(i => i + '\n').join('')); } catch { /* read-only: told again after a restart */ }
    return !add.length;
  }
  fresh(id) { return !this.told.has(id) && !!this.told.add(id); }

  /** The one thing to say now, or null. What the open window already shows is not news. */
  next({ viewers, stays, findings, brief, changes, tips }, now = Date.now()) {
    if (viewers) { this.open = true; for (const f of findings) this.told.add(f.id); return null; }
    if (this.open) { this.open = false; if (stays && !this.knows(['staying'])) return staying(); }
    if (now - this.lowAt > AGAIN && findings.some(f => f.kind === 'pressure' && f.severity === 'critical')) { this.lowAt = now; return low(brief); } // not "commit": Linux may promise more than it has without any harm
    for (const f of findings) if (f.severity !== 'info' && f.kind.endsWith('-leak') && this.fresh(f.id)) return leak(f);
    for (const c of changes) if (c.effect === 'heavier') { const id = `update:${c.key}:${c.to}`; if (this.fresh(id) && !this.knows([id])) return update(c); }
    const safe = tips.filter(t => t.safe), news = safe.filter(t => this.fresh(t.id));
    return news.length && !this.knows(safe.map(t => t.id)) ? unused(safe) : null;
  }
  /** Writes the picture to a file, because the desktop reads it from there. */
  picture(n) {
    const f = path.join(this.dir, `notice-${n.icon}-${n.tone}.svg`);
    try { fs.mkdirSync(this.dir, { recursive: true }); fs.writeFileSync(f, tile(n)); return f; } catch { return ''; }
  }
}
