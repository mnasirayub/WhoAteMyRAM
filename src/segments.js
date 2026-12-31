const DEFS = {
  apps: ['Programs', 'Memory that belongs to one running program and to nothing else.'],
  shared: ['Shared and mapped', 'System libraries, mapped files, active file cache, page tables and memory lent to the graphics chip. Several programs use it at once, so it belongs to no single one.'],
  kernel: ['Kernel and drivers', 'Memory held by the operating system core and by drivers. No program list shows it.'],
  compressed: ['Compressed', 'Rarely used memory that was squeezed instead of being written to disk.'],
  modified: ['Waiting to be written', 'Changed data that must be saved to disk before the RAM can be reused.'],
  cached: ['File cache', 'Copies of recently used files. It is handed over the moment a program needs RAM, so it counts as available.'],
  free: ['Empty', 'Holds nothing right now.'],
};

/** Turns measured parts into slices that add up to exactly `total`. Whatever was
 *  not measured is "shared". The parts are read at slightly different moments, so
 *  a small overshoot is possible; it is taken off the largest slices. */
export function fillSegments(total, parts) {
  const known = { ...parts };
  let over = Object.values(known).reduce((a, b) => a + b, 0) - total;
  known.shared = Math.max(0, -over);
  while (over > 0) {
    const k = Object.keys(known).reduce((a, b) => (known[b] > known[a] ? b : a));
    const cut = Math.min(over, known[k]);
    known[k] -= cut; over -= cut;
  }
  return Object.keys(DEFS).filter(k => known[k] > 0)
    .map(key => ({ key, label: DEFS[key][0], explain: DEFS[key][1], bytes: known[key] }));
}
