// The icon in the top bar. A small Python helper shows it with the libraries that Ubuntu already has; they talk over its input and output.
import { spawn } from 'node:child_process';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { size } from './engine.js';

const HELPER = ['python3', [path.join(path.dirname(fileURLToPath(import.meta.url)), 'tray.py')]];

/** What the menu shows. */
export function menu({ total, available, cpu, eater, safe, serious }) {
  return { lines: [eater ? `${eater.label} ate ${size(eater.bytes)} of your RAM` : 'Nobody is eating your RAM', `RAM ${Math.round((1 - available / total) * 100)}%, CPU ${Math.round(cpu)}%`,
    ...(serious ? [`${serious} finding${serious > 1 ? 's need' : ' needs'} your attention`] : [])], optimize: safe ? `Optimize (${safe})…` : 'Optimize…' };
}

export class Tray {
  constructor(on, helper = HELPER) { this.on = on; this.helper = helper; this.alive = false; }
  start() {
    const p = this.p = spawn(this.helper[0], this.helper[1], { stdio: ['pipe', 'pipe', 'ignore'] });
    const gone = () => { this.alive = false; this.p = null; };
    p.on('error', gone).on('exit', gone); p.stdin.on('error', () => {});
    let rest = '';
    p.stdout.on('data', d => {
      const l = (rest + d).split('\n'); rest = l.pop();
      for (const c of l.map(c => c.trim())) if (c === 'ready') this.alive = true; else if (c === 'hidden') this.alive = false; else if (['open', 'optimize', 'quit'].includes(c)) this.on(c); else if (/^go [A-Z][a-z]+$/.test(c)) this.on(c.slice(3)); // the button of a notification names its page
    });
  }
  update(m) { const t = JSON.stringify(m); if (this.p && t !== this.sent) this.p.stdin.write((this.sent = t) + '\n'); }
  /** Shows a notification. False if there is no helper to do it. */
  notify(n) { if (!this.p) return false; this.p.stdin.write(JSON.stringify({ notice: n }) + '\n'); return true; }
  stop() { this.p?.stdin.end(); this.p?.kill(); }
}
