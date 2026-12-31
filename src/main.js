#!/usr/bin/env node
// `whoatemyram` opens the window. If the engine is not running yet, it is started first.
import { spawn } from 'node:child_process';
import fs from 'node:fs';
import { randomBytes } from 'node:crypto';
import { fileURLToPath } from 'node:url';
import { Idle } from './idle.js';
import { App } from './app.js';
import { createServer } from './server.js';
import { LinuxCollector } from './linux.js';
import { Tray, menu } from './tray.js';
import { Teller } from './notice.js';
import * as platform from './platform.js';
import { wake, stateFile } from './wake.js';

const args = process.argv.slice(2), has = f => args.includes(f);
const dir = args.find(a => a.startsWith('--data='))?.slice(7) || platform.dataDir();

async function engine() {
  const app = new App({ collector: new LinuxCollector(), dir }), secret = randomBytes(24).toString('hex');
  const server = createServer(app, { secret });
  const idle = new Idle(Date.now());
  const link = () => `http://127.0.0.1:${server.port}/?k=${server.launchKey()}`;
  app.openWindow = go => { idle.expect(Date.now()); platform.openWindow(link() + (go ? '&go=' + go : ''), dir); };
  await server.start();
  fs.mkdirSync(dir, { recursive: true });
  fs.writeFileSync(stateFile(dir), JSON.stringify({ port: server.port, secret, pid: process.pid }), { mode: 0o600 });

  const tray = new Tray(c => c === 'quit' ? app.quit() : app.openWindow(c === 'open' ? '' : c));
  const quit = () => { tray.stop(); app.close(); server.stop(); fs.rmSync(stateFile(dir), { force: true }); process.exit(0); };
  app.quit = () => setTimeout(quit, 100);
  process.on('SIGINT', quit).on('SIGTERM', quit);
  if (has('--print-url')) console.log(link()); // for tests: no window, runs until stopped
  else {
    setInterval(() => { if (idle.done(Date.now(), server.viewers(), app.prefs.background && (tray.alive || app.chosen))) quit(); }, 2000); // without an icon nobody would know that it still runs
    tray.start(); const teller = new Teller(dir);
    app.onTick = () => {
      const findings = app.findings(), brief = app.brief(findings); tray.update(menu(brief)); if (!tray.p) return;
      const n = teller.next({ viewers: server.viewers(), stays: app.prefs.background && tray.alive, findings, brief, changes: app.watched().changes, tips: app.advisor.tips });
      if (n) tray.notify({ ...n, image: teller.picture(n) });
    };
    if (!has('--hidden')) app.openWindow();
  }
  app.run();
}

if (process.platform !== 'linux') { console.error('This is the Ubuntu version. On Windows, run install.cmd.'); process.exitCode = 1; }
else if (has('--engine') || has('--print-url')) await engine();
else if (!(await wake(dir, has('--hidden') ? 'quiet' : 'show')))
  spawn(process.execPath, [fileURLToPath(import.meta.url), '--engine', ...args], { detached: true, stdio: 'ignore' }).unref();
