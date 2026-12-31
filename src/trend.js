// Decides whether a measurement is leaking.

/** Keeps a measurement's whole lifetime in bounded memory: when full, it drops
 *  every second point and doubles its step. Points are [unixSeconds, value]. */
export class Series {
  constructor(cap, step, p = []) { this.cap = cap; this.step = step; this.p = p; }
  add(t, v) {
    const last = this.p.at(-1);
    if (last && t - last[0] < this.step) return;
    if (this.p.length >= this.cap) {
      this.p = this.p.filter((_, i) => i % 2 === 0);
      this.step *= 2;
      if (t - this.p.at(-1)[0] < this.step) return;
    }
    this.p.push([t, v]);
  }
}

const WINDOWS = 8, MIN_POINTS = 24, MIN_SPAN = 110;

/** Compares the floor (minimum) of 8 consecutive windows. Garbage collection
 *  makes a total rise and fall, but only a leak keeps raising the floor.
 *  Verdicts: learning, stable, watching (<5 min), suspected (5+), likely (30+). */
export function analyse(p, { minGrowth, minRel }) {
  const n = p.length, span = n ? p[n - 1][0] - p[0][0] : 0;
  const r = { verdict: 'learning', growth: 0, perHour: 0, span, rises: 0, reason: 'Collecting evidence' };
  if (n < MIN_POINTS || span < MIN_SPAN) return r;

  const floor = [];
  for (let w = 0; w < WINDOWS; w++) {
    let m = Math.floor(w * n / WINDOWS);
    for (let i = m; i < Math.floor((w + 1) * n / WINDOWS); i++) if (p[i][1] < p[m][1]) m = i;
    floor.push(p[m]);
  }
  const v = i => floor[i][1], end = WINDOWS - 1;
  r.verdict = 'stable';
  r.growth = v(end) - v(0);
  r.perHour = slope(floor) * 3600;
  if (r.growth < Math.max(minGrowth, minRel * v(0))) { r.reason = 'No meaningful growth'; return r; }

  let biggest = 0;
  for (let w = 1; w < WINDOWS; w++) {
    const step = v(w) - v(w - 1);
    if (step > r.growth * 0.01) r.rises++;
    biggest = Math.max(biggest, step);
  }
  const recent = v(end) - v(end - 3); // 3 of 7 steps: about 43% of a steady climb
  if (biggest > r.growth * 0.6) r.reason = 'Grew in one jump, not steadily';
  else if (recent < r.growth * 0.2) r.reason = 'Grew at first, then levelled off';
  else if (r.rises < end - 1) r.reason = 'Goes up and down';
  else {
    r.reason = `Its lowest point rose in ${r.rises} of ${end} periods`;
    r.verdict = span >= 1800 ? 'likely' : span >= 300 ? 'suspected' : 'watching';
  }
  return r;
}

/** Theil-Sen: the median of all pairwise slopes, so outliers do not matter. */
function slope(p) {
  const s = [];
  for (let i = 0; i < p.length; i++)
    for (let j = i + 1; j < p.length; j++)
      if (p[j][0] > p[i][0]) s.push((p[j][1] - p[i][1]) / (p[j][0] - p[i][0]));
  s.sort((a, b) => a - b);
  return s.length ? s[s.length >> 1] : 0;
}
