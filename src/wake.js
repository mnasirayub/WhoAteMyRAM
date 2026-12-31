import fs from 'node:fs';
import http from 'node:http';
import path from 'node:path';

export const stateFile = dir => path.join(dir, 'engine.json');

/** Talks to a running engine: 'show' opens its window, 'quiet' only checks, 'quit' stops it.
 *  Resolves to false when none is running. */
export function wake(dir, what) {
  let s; try { s = JSON.parse(fs.readFileSync(stateFile(dir), 'utf8')); } catch { return Promise.resolve(false); }
  return new Promise(ok => http.request({ host: '127.0.0.1', port: s.port, path: '/launch?' + what, method: 'POST', timeout: 3000, headers: { 'x-whoatemyram-secret': s.secret } },
    r => { r.resume(); ok(r.statusCode === 200); }).on('error', () => ok(false)).on('timeout', function () { this.destroy(); }).end());
}
