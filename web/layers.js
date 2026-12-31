// Turns the memory history into layers, deepest first. No page code here, so it can be tested.
const BELOW = ['kernel', 'shared', 'compressed'], ABOVE = ['modified', 'cached', 'free'];

/** points: [time, { kinds: {kind: bytes}, apps: {program: bytes} }]. Every returned layer has
 *  one value per point, and at each point the layers add up to what the kinds add up to. */
export function layers(points, { total, max }) {
  const peak = new Map();
  for (const [, v] of points) for (const [k, b] of Object.entries(v.apps)) peak.set(k, Math.max(peak.get(k) ?? 0, b));
  const shown = [...peak].filter(([, b]) => b >= total * 0.006).sort((a, b) => b[1] - a[1]).slice(0, max).map(([k]) => k);
  const programs = shown.map(key => ({ key, kind: 'apps', values: [] })), rest = { key: 'rest', kind: 'apps', values: [] };
  for (const [, v] of points) {
    const room = v.kinds.apps ?? 0, sum = shown.reduce((a, k) => a + (v.apps[k] ?? 0), 0);
    const fit = sum > room ? room / sum : 1; // both are read at slightly different moments
    for (const l of programs) l.values.push((v.apps[l.key] ?? 0) * fit);
    rest.values.push(Math.max(0, room - sum));
  }
  const kinds = ks => ks.map(key => ({ key, kind: key, values: points.map(p => p[1].kinds[key] ?? 0) }));
  return [...kinds(BELOW), ...programs, rest, ...kinds(ABOVE)].filter(l => l.values.some(v => v > 0));
}

/** Moves label centres apart so that they are at least `gap` from each other. Keeps the order. */
export function spread(centres, gap, from, to) {
  const y = [...centres];
  for (let i = 0; i < y.length; i++) y[i] = Math.max(y[i], i ? y[i - 1] + gap : from + gap / 2);
  for (let i = y.length - 1; i >= 0; i--) y[i] = Math.min(y[i], i < y.length - 1 ? y[i + 1] - gap : to - gap / 2);
  return y;
}
