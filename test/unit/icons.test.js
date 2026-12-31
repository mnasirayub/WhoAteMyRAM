import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import { ICONS } from '../../web/icons.js';

const app = fs.readFileSync(new URL('../../web/app.js', import.meta.url), 'utf8');
test('every page has an icon that stays inside its box', () => {
  for (const t of ['Overview', 'Optimize', 'Programs', 'Findings', 'Updates', 'Kernel', 'Startup', 'Storage', 'Settings']) assert.ok(ICONS[t], t);
  for (const [k, d] of Object.entries(ICONS)) { assert.match(d, /^M[\dMLCZ .-]+$/, k); for (const n of d.match(/-?[\d.]+/g)) assert.ok(n >= 1 && n <= 23, k + ' ' + n); }
});
test('both versions show the same icons', () => {
  const cs = fs.readFileSync(new URL('../../windows/Icons.cs', import.meta.url), 'utf8');
  for (const [k, d] of Object.entries(ICONS)) assert.ok(cs.includes(`{ "${k}", "${d}" }`), k);
  assert.match(app, /from '\/icons\.js'/);
});
