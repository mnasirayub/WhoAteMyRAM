// Window, autostart and folders on an Ubuntu desktop.
import { spawn } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

export const ROOT = path.join(path.dirname(fileURLToPath(import.meta.url)), '..');
export const dataDir = () => path.join(process.env.XDG_STATE_HOME || path.join(os.homedir(), '.local/state'), 'whoatemyram');
const autostartFile = () => path.join(process.env.XDG_CONFIG_HOME || path.join(os.homedir(), '.config'), 'autostart/whoatemyram.desktop');

export const autostart = () => fs.existsSync(autostartFile());
export function setAutostart(on) {
  const f = autostartFile();
  if (!on) return fs.rmSync(f, { force: true });
  fs.mkdirSync(path.dirname(f), { recursive: true });
  fs.writeFileSync(f, `[Desktop Entry]\nType=Application\nName=WhoAteMyRAM\nExec="${process.execPath}" "${path.join(ROOT, 'src/main.js')}" --hidden\n`);
}

function browser() {
  for (const n of ['google-chrome', 'chromium', 'chromium-browser', 'microsoft-edge', 'brave-browser'])
    for (const d of (process.env.PATH || '').split(':')) if (fs.existsSync(path.join(d, n))) return path.join(d, n);
}
const start = (cmd, args) => spawn(cmd, args, { detached: true, stdio: 'ignore' }).on('error', () => {}).unref();

/** Opens an app window with its own profile, so it shares nothing with your browser. */
export function openWindow(url, dir) {
  const exe = browser();
  if (exe) start(exe, [`--app=${url}`, `--user-data-dir=${path.join(dir, 'window')}`, '--window-size=1320,900', '--no-first-run', '--no-default-browser-check', '--disable-extensions', '--disable-background-mode', '--disable-sync']);
  else start('xdg-open', [url]);
}

export const reveal = file => start('xdg-open', [path.dirname(file)]);
