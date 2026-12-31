import test, { before, after } from 'node:test';
import assert from 'node:assert/strict';
import http from 'node:http';
import fs from 'node:fs';
import { createServer } from '../../src/server.js';

let srv, port, killed = [];
const app = { live: () => ({ ok: 1 }), kill: async (pid, start) => { killed.push([pid, start]); return { ok: true }; } };
before(async () => { srv = createServer(app, { secret: 's3cret' }); port = await srv.start(); });
after(() => srv.stop());

const req = (path, { method = 'GET', headers = {}, body } = {}) => new Promise((ok, bad) => {
  const r = http.request({ host: '127.0.0.1', port, path, method, headers }, res => {
    let b = ''; res.on('data', d => (b += d)).on('end', () => ok({ status: res.statusCode, headers: res.headers, body: b }));
  }).on('error', bad);
  r.end(body);
});
const login = async () => (await req(`/?k=${srv.launchKey()}`)).headers['set-cookie'][0].split(';')[0];

test('refuses requests without a session', async () => assert.equal((await req('/api/live')).status, 401));
test('a launch key opens a strict, script-proof session', async () => {
  const r = await req(`/?k=${srv.launchKey()}`);
  assert.equal(r.status, 303);
  assert.match(r.headers['set-cookie'][0], /HttpOnly/);
  assert.match(r.headers['set-cookie'][0], /SameSite=Strict/);
  const cookie = r.headers['set-cookie'][0].split(';')[0];
  assert.equal((await req('/api/live', { headers: { cookie } })).status, 200);
});
test('a window can open on a page, but only by a plain name', async () => {
  const to = async go => (await req(`/?k=${srv.launchKey()}&go=${encodeURIComponent(go)}`)).headers.location;
  assert.equal(await to('Findings'), '/#Findings'); assert.equal(await to('optimize'), '/#optimize'); assert.equal(await to('//evil.test'), '/'); assert.equal((await req(`/?k=${srv.launchKey()}`)).headers.location, '/');
});
test('a launch key works once', async () => {
  const k = srv.launchKey();
  await req(`/?k=${k}`);
  assert.equal((await req(`/?k=${k}`)).status, 401);
});
test('refuses another host name (DNS rebinding)', async () => {
  const cookie = await login();
  assert.equal((await req('/api/live', { headers: { cookie, host: `evil.test:${port}` } })).status, 403);
});
test('ending a process needs our own origin', async () => {
  const cookie = await login(), body = JSON.stringify({ pid: 5, start: 1 }), type = { 'content-type': 'application/json' };
  assert.equal((await req('/api/kill', { method: 'POST', body, headers: { cookie, ...type, origin: 'http://evil.test' } })).status, 403);
  assert.equal((await req('/api/kill', { method: 'POST', body, headers: { cookie, ...type } })).status, 403);
  assert.deepEqual(killed, []);
  assert.equal((await req('/api/kill', { method: 'POST', body, headers: { cookie, ...type, origin: `http://127.0.0.1:${port}` } })).status, 200);
  assert.deepEqual(killed, [[5, 1]]);
});
test('does not serve files outside the web folder', async () => {
  const cookie = await login();
  for (const p of ['/../package.json', '/..%2fpackage.json', '/%2e%2e/package.json'])
    assert.equal((await req(p, { headers: { cookie } })).status, 404, p);
});
test('bad JSON is a 400, not a crash', async () => {
  const cookie = await login();
  assert.equal((await req('/api/kill', { method: 'POST', body: '{', headers: { cookie, 'content-type': 'application/json', origin: `http://127.0.0.1:${port}` } })).status, 400);
});
test('an open window is counted, a closed one is not', async () => {
  const cookie = await login();
  await new Promise(done => {
    const r = http.get({ host: '127.0.0.1', port, path: '/api/stream', headers: { cookie } }, res => res.once('data', () => {
      assert.equal(srv.viewers(), 1);
      r.destroy();
      setTimeout(() => { assert.equal(srv.viewers(), 0); done(); }, 100);
    }));
    r.on('error', () => {});
  });
});
test('serves the bundled font unchanged', async () => {
  const cookie = await login(), r = await req('/archivo.woff2', { headers: { cookie } });
  assert.equal(r.status, 200);
  assert.equal(r.headers['content-type'], 'font/woff2');
});
