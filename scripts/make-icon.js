// Draws the icon as web/icon.svg, web/icon.png and windows/icon.ico without any image library.
import fs from 'node:fs';
import zlib from 'node:zlib';
const S = 256, N = 4, px = Buffer.alloc(S * S * 4); // N x N samples per pixel keep the curves smooth
// A memory chip with a bite taken out of it, in 64ths of the icon.
const BLUE = '#2b7fd1', R = 14;
const PINS = [22, 30, 38];
const WHITE = [[16, 16, 32, 32], ...PINS.flatMap(p => [[p, 9, 4, 5], [p, 50, 4, 5], [9, p, 5, 4], [50, p, 5, 4]])];
const CHIPS = [], BITES = [[48, 15, 10], [38, 11.5, 6], [52, 26, 6]];
const rgb = c => [1, 3, 5].map(i => parseInt(c.slice(i, i + 2), 16));
const inside = (x, y) => ([a, b, w, h]) => x >= a && x < a + w && y >= b && y < b + h;
function sample(x, y) {
  const dx = Math.max(R - x, x - 64 + R, 0), dy = Math.max(R - y, y - 64 + R, 0);
  if (Math.hypot(dx, dy) > R) return null;
  return WHITE.some(inside(x, y)) && !CHIPS.some(inside(x, y)) && !BITES.some(([a, b, r]) => Math.hypot(x - a, y - b) < r) ? [255, 255, 255] : rgb(BLUE);
}
for (let j = 0; j < S; j++) for (let i = 0; i < S; i++) {
  const sum = [0, 0, 0]; let n = 0;
  for (let k = 0; k < N * N; k++) { const c = sample((i + (k % N + .5) / N) / 4, (j + (Math.floor(k / N) + .5) / N) / 4); if (c) { n++; c.forEach((v, m) => (sum[m] += v)); } }
  if (n) px.set([...sum.map(v => Math.round(v / n)), Math.round(n / N / N * 255)], (j * S + i) * 4);
}
const rects = (a, c) => a.map(([x, y, w, h]) => `<rect x="${x}" y="${y}" width="${w}" height="${h}" fill="${c}"/>`).join('');
const svg = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64"><rect width="64" height="64" rx="${R}" fill="${BLUE}"/>${rects(WHITE, '#fff')}${rects(CHIPS, BLUE)}${BITES.map(([x, y, r]) => `<circle cx="${x}" cy="${y}" r="${r}" fill="${BLUE}"/>`).join('')}</svg>\n`;
const raw = Buffer.concat(Array.from({ length: S }, (_, y) => Buffer.concat([Buffer.of(0), px.subarray(y * S * 4, (y + 1) * S * 4)])));
const chunk = (t, d) => { const b = Buffer.concat([Buffer.from(t), d]), o = Buffer.alloc(8 + b.length); o.writeUInt32BE(d.length); b.copy(o, 4); o.writeUInt32BE(zlib.crc32(b), 4 + b.length); return o; };
const ihdr = Buffer.alloc(13); ihdr.writeUInt32BE(S, 0); ihdr.writeUInt32BE(S, 4); ihdr.set([8, 6, 0, 0, 0], 8);
const png = Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', ihdr), chunk('IDAT', zlib.deflateSync(raw)), chunk('IEND', Buffer.alloc(0))]);
const head = Buffer.alloc(22); head.writeUInt16LE(1, 2); head.writeUInt16LE(1, 4); head.writeUInt16LE(1, 10); head.writeUInt16LE(32, 12); head.writeUInt32LE(png.length, 14); head.writeUInt32LE(22, 18);
const web = new URL('../web/', import.meta.url);
fs.writeFileSync(new URL('../windows/icon.ico', import.meta.url), Buffer.concat([head, png])); fs.writeFileSync(new URL('icon.png', web), png);
fs.writeFileSync(new URL('icon.svg', web), svg);
