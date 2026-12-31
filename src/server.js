// Loopback-only HTTP server. A launch key works once and is traded for a strict cookie.
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import { randomBytes, timingSafeEqual } from 'node:crypto';
import { fileURLToPath } from 'node:url';

const WEB = path.join(path.dirname(fileURLToPath(import.meta.url)), '..', 'web');
const FILES = { '/': ['index.html', 'text/html'], '/app.js': ['app.js', 'text/javascript'], '/layers.js': ['layers.js', 'text/javascript'], '/icons.js': ['icons.js', 'text/javascript'],
  '/style.css': ['style.css', 'text/css'], '/icon.svg': ['icon.svg', 'image/svg+xml'], '/archivo.woff2': ['archivo.woff2', 'font/woff2'] };
const CSP = "default-src 'self'; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
const same = (a, b) => { const x = Buffer.from(String(a ?? '')), y = Buffer.from(b); return x.length === y.length && timingSafeEqual(x, y); };

export function createServer(app, { secret }) {
  const session = randomBytes(24).toString('hex'), keys = new Set();
  const viewers = new Set();
  let port = 0;
  const api = {
    'GET /api/live': () => app.live(),
    'GET /api/findings': () => app.findings(),
    'GET /api/updates': () => app.watched(),
    'GET /api/layers': () => app.layers(),
    'GET /api/history': () => app.history(),
    'GET /api/process': q => app.process(+q.get('pid'), +q.get('start')),
    'GET /api/scan': () => app.lastScan(),
    'GET /api/advice': () => app.advice(),
    'POST /api/optimize': (q, b) => app.change('apply', b.ids),
    'POST /api/restore': (q, b) => app.change('restore', b.units),
    'GET /api/settings': () => app.settings(),
    'GET /api/report': () => app.report(),
    'POST /api/scan': () => app.scan(),
    'POST /api/settings': (q, b) => app.setSettings(b),
    'POST /api/kill': (q, b) => app.kill(Number(b.pid), Number(b.start)),
    'POST /api/reveal': (q, b) => app.reveal(Number(b.pid), Number(b.start)),
  };

  async function handle(req, res) {
    const send = (status, body, headers = {}) => {
      res.writeHead(status, { 'cache-control': 'no-store', 'x-content-type-options': 'nosniff', 'referrer-policy': 'no-referrer', 'content-security-policy': CSP, ...headers });
      res.end(body);
    };
    const json = (status, o) => send(status, JSON.stringify(o ?? null), { 'content-type': 'application/json' });
    const self = `127.0.0.1:${port}`;
    if (req.headers.host !== self) return json(403, { error: 'Wrong host' });
    const url = new URL(req.url, `http://${self}`);

    // The launcher (same user, reads the secret from a private file) asks for a window.
    if (url.pathname === '/launch' && req.method === 'POST') {
      if (!same(req.headers['x-whoatemyram-secret'], secret)) return json(401, { error: 'Not allowed' });
      if (url.search === '?show') app.openWindow();
      if (url.search === '?quit') app.quit();
      return json(200, { ok: true });
    }
    const key = url.searchParams.get('k');
    if (key && url.pathname === '/') {
      if (!keys.delete(key)) return send(401, 'This link was already used. Open WhoAteMyRAM again from the menu.');
      return send(303, '', { location: /^[A-Za-z]{1,20}$/.test(url.searchParams.get('go') ?? '') ? '/#' + url.searchParams.get('go') : '/', 'set-cookie': `whoatemyram=${session}; HttpOnly; SameSite=Strict; Path=/` });
    }
    const cookie = /(?:^|;\s*)whoatemyram=([^;]+)/.exec(req.headers.cookie ?? '')?.[1];
    if (!same(cookie, session)) return url.pathname.startsWith('/api/') ? json(401, { error: 'Session ended. Open WhoAteMyRAM again.' }) : send(401, 'Open WhoAteMyRAM from the menu.');

    const file = FILES[url.pathname];
    if (file && req.method === 'GET') return send(200, fs.readFileSync(path.join(WEB, file[0])), { 'content-type': file[1] + (/^font/.test(file[1]) ? '' : '; charset=utf-8') });
    if (url.pathname === '/api/stream' && req.method === 'GET') { // stays open as long as a window does
      res.writeHead(200, { 'content-type': 'text/event-stream', 'cache-control': 'no-store' });
      res.write('retry: 2000\n\n');
      viewers.add(res);
      return void req.on('close', () => viewers.delete(res));
    }
    const route = api[`${req.method} ${url.pathname}`];
    if (!route) return json(404, { error: 'Not found' });
    let body = {};
    if (req.method === 'POST') {
      if (req.headers.origin !== `http://${self}`) return json(403, { error: 'Wrong origin' });
      let raw = '';
      for await (const c of req) if ((raw += c).length > 1e4) return json(413, { error: 'Too large' });
      try { body = JSON.parse(raw || '{}') ?? {}; } catch { return json(400, { error: 'Bad JSON' }); }
    }
    try { json(200, await route(url.searchParams, body)); } catch (e) { json(409, { error: e.message }); }
  }

  const server = http.createServer((q, s) => handle(q, s).catch(() => { if (!s.headersSent) s.writeHead(500); s.end(); }));
  return {
    launchKey() { const k = randomBytes(24).toString('hex'); keys.add(k); return k; },
    start: () => new Promise((ok, bad) => server.once('error', bad).listen(0, '127.0.0.1', () => ok(port = server.address().port))),
    stop: () => { server.close(); server.closeAllConnections?.(); },
    viewers: () => viewers.size,
    get port() { return port; },
  };
}
