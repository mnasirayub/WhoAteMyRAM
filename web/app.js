import { layers, spread } from '/layers.js';
import { ICONS } from '/icons.js';
const $ = s => document.querySelector(s), MB = 2 ** 20, GB = 2 ** 30;
const size = b => b >= GB ? (b / GB).toFixed(1) + '\u00a0GB' : b >= 10 * MB ? Math.round(b / MB) + '\u00a0MB' : b >= MB / 10 ? (b / MB).toFixed(1) + '\u00a0MB' : Math.round(b / 1024) + '\u00a0KB';
const pct = v => (v >= 10 || v === 0 ? Math.round(v) : v.toFixed(1)) + '%', num = n => Math.round(n).toLocaleString('en');
const span = s => s >= 172800 ? Math.round(s / 86400) + ' days' : s >= 5400 ? (s / 3600).toFixed(1) + ' hours' : s >= 90 ? Math.round(s / 60) + ' minutes' : Math.round(s) === 1 ? '1 second' : Math.round(s) + ' seconds';
const VERDICT = { learning: 'Collecting evidence', stable: 'Steady', watching: 'Growing, watching it', suspected: 'Possible leak', likely: 'Leaking' };
const SEV = { critical: 'Critical', warning: 'Warning', info: 'Note' };

/** Builds elements. Text always goes in as text, because process names are untrusted. */
function h(tag, props, ...kids) {
  const e = /^(svg|path|rect|line|text|g|defs|pattern|linearGradient|stop|clipPath|circle)$/.test(tag) ? document.createElementNS('http://www.w3.org/2000/svg', tag) : document.createElement(tag);
  for (const [k, v] of Object.entries(props ?? {})) {
    if (v === undefined || v === null || v === false) continue;
    if (k.startsWith('on')) e.addEventListener(k.slice(2), v); else if (k === 'style') e.style.cssText = v; else e.setAttribute(k, v === true ? '' : v);
  }
  e.append(...kids.flat(9).filter(k => k !== null && k !== undefined && k !== false && k !== ''));
  return e;
}
async function call(path, body) {
  const r = await fetch('/api/' + path, body ? { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body) } : undefined).catch(() => { throw new Error('WhoAteMyRAM’s engine has stopped. Close this window and open WhoAteMyRAM again.'); });
  const d = await r.json();
  if (!r.ok) throw new Error(d.error);
  return d;
}
function toast(t) { $('#toast').textContent = t; $('#toast').hidden = false; clearTimeout(toast.t); toast.t = setTimeout(() => ($('#toast').hidden = true), 5000); }
function tip(e, text) {
  const t = $('#tip'); t.hidden = !text; if (!text) return;
  t.textContent = text; const w = t.offsetWidth, x = Math.min(e.clientX + 14, innerWidth - w - 8);
  t.style.left = x + 'px'; t.style.top = (e.clientY + 18 + t.offsetHeight > innerHeight ? e.clientY - t.offsetHeight - 10 : e.clientY + 18) + 'px';
}

// ---- state
let live = null, hist = null, deep = null, prefs = null, tab = 'Overview', past = null, query = '', sort = 'private', open = new Set(), shown = null;
let watch = null, advice = null, flipped = new Set(), working = false;
const TABS = { Overview: overview, Optimize: optimize, Programs: programs, Findings: findings, Updates: updates, Kernel: kernel, Startup: startup, Storage: storage, Settings: settings };

const pic = name => h('svg', { class: 'ic', viewBox: '0 0 24 24', 'aria-hidden': 'true' }, h('path', { d: ICONS[name] }));

$('nav').append(...Object.keys(TABS).map(t => h('button', { role: 'tab', 'data-t': t, 'aria-selected': 'false', onclick: () => go(t) }, pic(t), t, t === 'Findings' || t === 'Optimize' ? h('span', { class: 'n', hidden: true }) : '')));

function draw() {
  if (!live?.ready) return;
  const n = live.findings.filter(f => f.severity !== 'info').length;
  for (const b of $('nav').children) b.setAttribute('aria-selected', String(b.dataset.t === tab));
  for (const [t, c] of [['Findings', n], ['Optimize', live.safe]]) { const b = $(`nav [data-t=${t}] .n`); b.hidden = !c; b.textContent = c > 99 ? '99+' : c; }
  const m = (t, v) => h('div', { class: 'meter' }, h('span', null, t), h('b', null, pct(v)), h('div', { class: 'track' + (v > 90 ? ' full' : '') }, h('i', { style: `width:${v}%` })));
  $('#meters').replaceChildren(m('RAM', (1 - live.sys.available / live.sys.total) * 100), m('CPU', live.cpu));
  if (!scanning && deep?.deep) $('#scanned').textContent = 'Last scan ' + new Date(deep.deep.at).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  const typing = document.activeElement?.id === 'q' && document.activeElement.selectionStart;
  $('#view').replaceChildren(...[TABS[tab]()].flat(9).filter(Boolean));
  if (typing !== false && $('#q')) { $('#q').focus(); $('#q').setSelectionRange(typing, typing); }
}
function go(t) { tab = t; if (t === 'Optimize') look(); if (t === 'Updates') poll(); tip(); draw(); scrollTo(0, 0); }

// ---- optimize
async function look() { try { advice = await call('advice'); } catch (e) { toast(e.message); } if (tab === 'Optimize') draw(); }
const picked = t => t.safe !== flipped.has(t.id);
function optimize() {
  if (!advice) return h('h1', null, 'Looking for unused things…');
  const { tips, unused, keptOff } = advice, safe = tips.filter(t => t.safe), own = tips.filter(t => !t.safe), n = tips.filter(picked).length;
  const row = t => h('label', { class: 'tip' }, h('input', { type: 'checkbox', ...(picked(t) ? { checked: true } : {}), onchange: () => { flipped.delete(t.id) || flipped.add(t.id); draw(); } }), h('span', null, h('b', null, t.title), h('span', { class: 'dim' }, t.why + ' ' + t.loses)), h('span', { class: 'num' }, t.ram ? size(t.ram) : ''));
  return [h('div', { class: 'top' }, h('div', null, h('h1', null, safe.length ? `${safe.length} thing${safe.length > 1 ? 's' : ''} can be stopped safely` : tips.length ? 'Nothing useless is running' : 'Nothing to stop'), h('p', { class: 'dim' }, 'You decide what is turned off. Nothing is deleted, and you can undo it here.')),
      h('button', { class: 'main', disabled: !n || working, onclick: askOptimize }, working ? 'Working…' : n ? `Optimize (${n})` : 'Optimize')),
    safe.length ? h('section', null, h('h2', null, 'Safe to stop'), safe.map(row)) : '',
    own.length ? h('section', null, h('h2', null, 'Your choice'), h('p', { class: 'dim' }, 'You may need these. Tick only what you do not use.'), own.map(row)) : '',
    unused.length ? h('section', null, h('h2', null, 'Not opened for a long time'), h('p', { class: 'dim' }, 'These programs only take disk space. WhoAteMyRAM never removes a program; you can do that in the App Center.'), table(['Program', 'Last opened'], unused.map(u => [u.name, new Date(u.last).toLocaleDateString([], { dateStyle: 'long' })]))) : '',
    keptOff.length ? h('section', null, h('h2', null, 'Kept off by you'), table(['Service', '#'], keptOff.map(u => [u.title, h('button', { class: 'act', disabled: working, onclick: () => change('restore', { units: [u.name] }) }, 'Turn on')]))) : ''];
}
async function change(what, body) {
  working = true; draw();
  try { const r = await call(what, body); advice = r.advice; toast(r.message); } catch (e) { toast(e.message); }
  working = false; draw();
}
function askOptimize() {
  const l = advice?.tips.filter(picked) ?? [], d = $('#confirm'), ram = l.reduce((a, t) => a + t.ram, 0); if (!l.length) return toast('Nothing is ticked, so there is nothing to stop.');
  d.replaceChildren(h('h2', null, `Turn off ${l.length} thing${l.length > 1 ? 's' : ''}?`), h('p', null, l.map(t => t.title).join(', ') + '.'), ram ? h('p', null, `They hold ${size(ram)} of RAM now.`) : '', h('p', null, 'Services stay off until you turn them on again on this page. Ubuntu asks for your password once. Nothing is deleted.'),
    h('div', { class: 'row' }, h('button', { class: 'act end', autofocus: true, onclick: () => d.close() }, 'Cancel'), h('button', { class: 'act danger', onclick: () => { d.close(); change('optimize', { ids: l.map(t => t.id) }); } }, 'Turn off')));
  d.showModal();
}

// ---- overview
function overview() {
  const s = live.sys, used = s.total - s.available, [a, b] = [...live.groups].sort((x, y) => y.privWs - x.privWs);
  const worst = live.findings.find(f => f.severity !== 'info');
  return [
    h('h1', null, `${size(used)} of ${size(s.total)} RAM is taken`),
    h('p', { class: 'lead' }, a ? `${a.label} holds the most with ${size(a.privWs)}${b ? `, then ${b.label} with ${size(b.privWs)}` : ''}.` : ''),
    h('section', null, ground(s), footnote(s)),
    h('div', { class: 'cols' },
      h('section', null, h('h2', null, 'Largest programs'), h('p', { class: 'dim small' }, 'Reserved is everything a program has asked for. Part of it can be compressed or in the page file, so it can be more than what is in RAM.'), top()),
      h('div', null,
        h('section', null, h('h2', null, worst ? 'Needs your attention' : 'Findings'),
          live.findings.length ? live.findings.slice(0, 4).map(f => h('button', { class: 'brief', onclick: () => go('Findings') }, h('span', { class: 'sev ' + f.severity }, SEV[f.severity]), h('span', null, f.title), h('span', { class: 'dim small' }, f.evidence[0]))) : h('p', { class: 'dim' }, 'Nothing suspicious so far. Leaks need at least 5 minutes of watching.'),
          live.findings.length > 4 ? h('button', { class: 'act', style: 'margin-top:8px', onclick: () => go('Findings') }, `Show all ${live.findings.length} findings`) : ''),
        h('section', null, chart('CPU', pct(live.cpu), hist?.cpu, { max: 100, fmt: pct }), h('div', { class: 'cores', role: 'img', 'aria-label': 'Load per core' }, live.cores.map((c, i) => h('i', { style: `--v:${c.toFixed(0)}%`, onmousemove: e => tip(e, `Core ${i + 1}: ${pct(c)}`), onmouseleave: () => tip() })))),
        h('section', null, chart('Memory promised to programs', `${size(s.commitUsed)} of ${size(s.commitLimit)}`, hist?.commit, { max: s.commitLimit, fmt: size }), h('p', { class: 'dim small', style: 'margin:8px 0 0' }, 'RAM plus page file. When this is full, programs crash.'))))];
}

// Each kind of memory has its own texture as well as its own colour, like rock on a survey sheet.
const TEXTURE = { kernel: 'M3 1v4M1 3h4M10 8v4M8 10h4', shared: 'M3 3h.1M9 9h.1M10 2h.1M4 10h.1', compressed: 'M1 3h6M8 9h5', modified: 'M1 5l3-3 3 3M7 11l3-3 3 3', cached: 'M3 4h.1M10 11h.1' };
let pressed = false, hot = null, born = 0, scanning = 0;

function ground(s) {
  const css = getComputedStyle($('#view')), W = Math.floor($('#view').clientWidth - parseFloat(css.paddingLeft) - parseFloat(css.paddingRight));
  let pts = past?.points ?? [];
  if (!pts.length) return h('p', { class: 'empty' }, 'Taking the first sample…');
  if (pts.length === 1) pts = [[pts[0][0] - 2, pts[0][1]], pts[0]];
  const flat = W < 720, H = Math.max(400, Math.min(540, innerHeight - 300)), LEFT = 46, CORE = flat ? 56 : 96, GAP = 14, NAMES = flat ? 0 : 256, LEAD = 36;
  const right = W - NAMES - (flat ? 0 : LEAD), core = right - CORE, end = core - GAP, t0 = pts[0][0], t1 = pts.at(-1)[0], last = pts.length - 1;
  const ls = layers(pts, { total: s.total, max: 7 }), X = t => LEFT + (t - t0) / (t1 - t0) * (end - LEFT), Y = b => H - b / s.total * H;
  const info = Object.fromEntries(s.segments.map(x => [x.key, x])), group = k => live.groups.find(g => g.key === k);
  const f1 = n => n.toFixed(1), floor = pts.map(() => 0);
  let shade = 0;
  for (const l of ls) {
    l.lo = [...floor]; l.values.forEach((v, i) => (floor[i] += v)); l.hi = [...floor];
    l.fill = l.kind === 'apps' && shade++ % 2 ? 'apps2' : l.kind;
    l.label = l.key === 'rest' ? 'Smaller programs' : l.kind === 'apps' ? past.names[l.key] ?? l.key : info[l.kind]?.label ?? l.kind;
    l.bad = /likely|suspected/.test(group(l.key)?.verdict);
  }
  const attr = l => ({ 'data-l': l.key, 'data-f': l.fill });
  const edge = (l, side) => pts.map((p, i) => `${f1(X(p[0]))} ${f1(Y(l[side][i]))}`);
  const now = ls.filter(l => l.values[last] > 0), box = l => ({ x: core, y: f1(Y(l.hi[last])), width: CORE, height: f1(Math.max(1, Y(l.lo[last]) - Y(l.hi[last]))) });
  const top = ls.filter(l => l.kind !== 'cached' && l.kind !== 'free').at(-1), step = (s.total > 48 * GB ? 16 : s.total > 24 * GB ? 8 : s.total > 6 * GB ? 4 : 1) * GB;
  const cross = h('line', { class: 'cross', y1: 0, y2: H, visibility: 'hidden' });
  const svg = h('svg', { width: W - NAMES, height: H + 22, role: 'img', 'aria-label': 'RAM over time. Now: ' + now.map(l => `${l.label} ${size(l.values[last])}`).join(', ') },
    h('defs', null, Object.entries(TEXTURE).map(([k, d]) => h('pattern', { id: 'tex-' + k, width: 14, height: 14, patternUnits: 'userSpaceOnUse' }, h('path', { class: 'tex', d }))),
      h('linearGradient', { id: 'round' }, [[0, .3], [.3, 0], [.62, 0], [1, .34]].map(([o, a]) => h('stop', { offset: o, 'stop-color': '#0b1220', 'stop-opacity': a }))),
      h('clipPath', { id: 'coreclip' }, h('rect', { x: core, y: 0, width: CORE, height: H, rx: 7 }))),
    Array.from({ length: Math.floor(s.total / step) + 1 }, (_, i) => h('text', { x: LEFT - 8, y: f1(Math.max(10, Y(i * step) - (i ? -4 : 1))), 'text-anchor': 'end' }, i ? `${i * step / GB} GB` : '0')),
    ls.map(l => { const d = 'M' + edge(l, 'hi').join('L') + 'L' + edge(l, 'lo').reverse().join('L') + 'Z'; return [h('path', { ...attr(l), class: 'edge', d }), TEXTURE[l.kind] ? h('path', { d, fill: `url(#tex-${l.kind})`, 'pointer-events': 'none' }) : '']; }),
    top ? h('path', { class: 'surface', d: 'M' + edge(top, 'hi').join('L') }) : '',
    h('g', { 'clip-path': 'url(#coreclip)' }, now.map(l => [h('rect', { ...attr(l), class: 'edge', ...box(l) }), TEXTURE[l.kind] ? h('rect', { ...box(l), fill: `url(#tex-${l.kind})`, 'pointer-events': 'none' }) : '']), h('rect', { x: core, y: 0, width: CORE, height: H, fill: 'url(#round)', 'pointer-events': 'none' })),
    h('text', { x: LEFT, y: H + 17 }, span(t1 - t0) + ' ago'), h('text', { x: core + CORE / 2, y: H + 17, 'text-anchor': 'middle' }, 'Now'), cross);
  const at = (l, i) => tip.at && tip(tip.at, `${l.label}: ${size(l.values[i])}${i === last ? '' : ' at ' + new Date(pts[i][0] * 1000).toLocaleTimeString()}` + (l.kind === 'apps' ? '' : '\n' + (info[l.kind]?.explain ?? '')));
  const over = e => {
    const r = svg.getBoundingClientRect(), x = e.clientX - r.left, b = (1 - (e.clientY - r.top) / H) * s.total;
    const i = x >= end ? last : pts.reduce((m, p, j) => Math.abs(X(p[0]) - x) < Math.abs(X(pts[m][0]) - x) ? j : m, 0), l = x < LEFT || (x > end && x < core) || x > right ? null : ls.find(l => b >= l.lo[i] && b < l.hi[i]);
    cross.setAttribute('visibility', l && x < end ? 'visible' : 'hidden'); cross.setAttribute('x1', X(pts[i][0])); cross.setAttribute('x2', X(pts[i][0]));
    light(l?.key ?? null); tip.at = e; l ? at(l, i) : tip();
    return l;
  };
  svg.addEventListener('mousemove', over);
  svg.addEventListener('mouseleave', () => { cross.setAttribute('visibility', 'hidden'); light(null); tip(); });
  const visit = l => { if (group(l.key)) reveal(l.key); else if (l.key === 'rest') go('Programs'); else if (l.kind === 'kernel') go('Kernel'); };
  svg.addEventListener('click', e => { const l = over(e); if (l) { tip(); visit(l); } });

  const list = [...now].reverse(), mid = l => Y((l.lo[last] + l.hi[last]) / 2), ys = spread(list.map(mid), 25, 0, H);
  if (!flat) svg.append(...list.map((l, i) => h('path', { class: 'lead', d: `M${right + 3} ${f1(mid(l))}h6L${right + LEAD - 8} ${f1(ys[i])}h5` })));
  const names = h('div', { class: 'names' }, list.map((l, i) => h('button', { 'data-l': l.key, style: flat ? '' : `left:${W - NAMES}px;width:${NAMES}px;top:${f1(ys[i] - 12)}px`,
    onclick: () => { tip(); visit(l); }, onmousemove: e => { light(l.key); if (l.kind !== 'apps') tip(e, info[l.kind]?.explain); }, onmouseleave: () => { light(null); tip(); }, onfocus: () => light(l.key), onblur: () => light(null) },
    h('span', { class: 'sw', style: `background:var(--l-${l.fill})` }), h('span', { class: 't' }, l.label), l.bad ? h('span', { class: 'sev warning', title: 'May be leaking' }) : '', h('b', null, size(l.values[last])))));

  const age = Date.now() - (born ||= Date.now());
  const el = h('div', { class: `ground${flat ? ' flat' : ''}${age < 900 ? ' rise' : ''}` }, svg, names,
    top ? h('div', { class: 'taken', style: `left:${LEFT}px;top:${f1(Math.max(26, Y(top.hi[0])))}px` }, 'Taken') : '',
    scanning ? h('div', { class: 'drill', style: `--h:${H}px;left:${LEFT}px;width:${right - LEFT}px;animation-delay:-${(Date.now() - scanning) % 2400}ms` }) : '');
  if (age < 900) svg.style.animationDelay = `-${age}ms`;
  mark(el);
  return el;
}
function mark(el) {
  const hit = hot && [...el.querySelectorAll('path[data-l]')].some(x => x.dataset.l === hot);
  el.classList.toggle('pick', !!hit);
  for (const x of el.querySelectorAll('[data-l]')) x.classList.toggle('on', x.dataset.l === hot);
}
/** Highlights one layer without redrawing the page. */
function light(key) { if (key === hot) return; hot = key; const el = $('.ground'); if (el) mark(el); }
function reveal(key) { open.add(key); query = ''; hot = null; go('Programs'); document.querySelector(`tr[data-g="${CSS.escape(key)}"]`)?.scrollIntoView({ block: 'center' }); }
function footnote(s) {
  const hidden = s.installed - s.total;
  return h('p', { class: 'dim small' }, 'Everything below the Taken line is in use. The file cache and empty RAM above it are ready for any program.' + (hidden > 50 * MB ? ` Another ${size(hidden)} is reserved by hardware.` : '') + (s.gpuShared > 200 * MB ? ` Programs have lent ${size(s.gpuShared)} to the graphics chip.` : ''));
}
function top() {
  const max = live.groups[0].private;
  return h('table', null, h('thead', null, h('tr', null, h('th', null, 'Program'), h('th', { class: 'num' }, 'Reserved'), h('th', { class: 'num' }, 'In RAM'), h('th', { class: 'num' }, 'CPU'))),
    h('tbody', null, live.groups.slice(0, 12).map(g => h('tr', { class: 'click', onclick: () => reveal(g.key), onmouseenter: () => light(g.key), onmouseleave: () => light(null) },
      h('td', null, h('button', { class: 'link' }, g.label), g.procs.length > 1 ? h('span', { class: 'dim' }, ` ${g.procs.length} processes`) : '', h('div', { class: 'bar', style: `width:${g.private / max * 100}%` })),
      h('td', { class: 'num' }, size(g.private)), h('td', { class: 'num' }, size(g.privWs)), h('td', { class: 'num' }, pct(g.cpu))))));
}

function chart(title, now, pts, { max, fmt }) {
  const head = h('div', { class: 'chead' }, h('h3', null, title), h('b', null, now));
  if (!pts || pts.length < 2) return h('div', { class: 'chart' }, head, h('p', { class: 'dim small' }, 'The line appears after a few seconds.'));
  const t0 = pts[0][0], t1 = pts.at(-1)[0], top = max ?? (Math.max(...pts.map(p => p[1])) * 1.1 || 1);
  const x = t => (t - t0) / (t1 - t0) * 100, y = v => 100 - Math.min(1, v / top) * 100;
  const d = pts.map((p, i) => (i ? 'L' : 'M') + x(p[0]).toFixed(2) + ' ' + y(p[1]).toFixed(2)).join('');
  const svg = h('svg', { viewBox: '0 0 100 100', preserveAspectRatio: 'none', 'aria-hidden': 'true' }, h('path', { class: 'a', d: d + 'L100 100L0 100Z' }), h('path', { class: 'l', d }));
  const cross = h('div', { class: 'cross', hidden: true }), box = h('div', { style: 'position:relative' }, svg, cross);
  box.addEventListener('mousemove', e => {
    const r = svg.getBoundingClientRect(), t = t0 + (e.clientX - r.left) / r.width * (t1 - t0);
    const p = pts.reduce((a, b) => Math.abs(b[0] - t) < Math.abs(a[0] - t) ? b : a);
    cross.hidden = false; cross.style.left = x(p[0]) + '%'; tip(e, `${fmt(p[1])} at ${new Date(p[0] * 1000).toLocaleTimeString()}`);
  });
  box.addEventListener('mouseleave', () => { cross.hidden = true; tip(); });
  return h('div', { class: 'chart' }, head, box, h('div', { class: 'axis' }, h('span', null, span(t1 - t0) + ' ago'), h('span', null, 'now')));
}

// ---- programs
const COLS = [['label', 'Program'], ['private', 'Reserved'], ['privWs', 'In RAM'], ['cpu', 'CPU'], ['io', 'Disk'], ['handles', 'Handles'], ['threads', 'Threads'], ['gpu', 'Graphics RAM']];
const val = (g, k) => k === 'cpu' ? pct(g.cpu) : k === 'io' ? (g.io > 1024 ? size(g.io) + '/s' : '') : k === 'gpu' ? (g.gpu > MB ? size(g.gpu) : '') : k === 'handles' || k === 'threads' ? num(g[k]) : size(g[k]);
function programs() {
  const q = query.toLowerCase(), hit = p => (p.name + ' ' + p.task + ' ' + p.pid).toLowerCase().includes(q);
  const list = live.groups.filter(g => !q || (g.label + ' ' + (g.dir ?? '')).toLowerCase().includes(q) || g.procs.some(hit)).sort((a, b) => sort === 'label' ? a.label.localeCompare(b.label) : b[sort] - a[sort]);
  return [h('h1', null, `${live.processes} processes, grouped by who they really belong to`),
    h('input', { id: 'q', type: 'search', placeholder: 'Find a program, folder or PID', 'aria-label': 'Find a program', value: query, oninput: e => { query = e.target.value; draw(); } }),
    list.length ? h('div', { class: 'scroll' }, h('table', null,
      h('thead', null, h('tr', null, COLS.map(([k, t]) => h('th', { class: k === 'label' ? '' : 'num', 'aria-sort': sort === k ? (k === 'label' ? 'ascending' : 'descending') : undefined }, h('button', { onclick: () => { sort = k; draw(); } }, t))), h('th', null, 'Trend'), h('th', null, 'Verdict'))),
      h('tbody', null, list.map(g => {
        const many = g.procs.length > 1, isOpen = open.has(g.key) || (q && g.procs.some(hit) && many);
        const act = () => { if (!many) return details(g.procs[0]); open.has(g.key) ? open.delete(g.key) : open.add(g.key); draw(); };
        return [h('tr', { class: 'click', 'data-g': g.key, onclick: act },
          h('td', null, h('button', { class: 'link', 'aria-expanded': many ? String(!!isOpen) : undefined }, many ? pic(isOpen ? 'Down' : 'Right') : '', g.label), many ? h('span', { class: 'dim' }, ` ${g.procs.length}`) : '', g.dir ? h('div', { class: 'dim small' }, g.dir) : ''),
          COLS.slice(1).map(([k]) => h('td', { class: 'num' }, val(g, k))), h('td', null, spark(g.spark)), h('td', null, verdict(g.verdict))),
        isOpen && many ? g.procs.map(p => h('tr', { class: 'click sub', onclick: () => details(p) }, h('td', null, h('button', { class: 'link' }, `${p.name} ${p.pid}`), p.task ? h('div', { class: 'small' }, p.task) : ''), COLS.slice(1).map(([k]) => h('td', { class: 'num' }, val(p, k))), h('td'), h('td', null, verdict(p.verdict)))) : ''];
      })))) : h('p', { class: 'empty' }, `No program matches “${query}”.`)];
}
const verdict = v => v === 'likely' || v === 'suspected' ? h('span', { class: 'sev ' + (v === 'likely' ? 'critical' : 'warning') }, VERDICT[v]) : v === 'watching' ? VERDICT[v] : '';
function spark(v) {
  if (v.length < 2) return '';
  const lo = Math.min(...v), r = Math.max(...v) - lo || 1, flat = r < lo * 0.02;
  return h('svg', { class: 'spark', viewBox: '0 0 80 20', 'aria-hidden': 'true' }, h('path', { d: v.map((x, i) => `${i ? 'L' : 'M'}${(i / (v.length - 1) * 80).toFixed(1)} ${flat ? 10 : (18 - (x - lo) / r * 16).toFixed(1)}`).join('') }));
}

// ---- findings
function findings() {
  return [h('h1', null, live.findings.length ? live.findings.length === 1 ? 'One finding' : `${live.findings.length} findings, most serious first` : 'Nothing suspicious so far'),
    h('p', { class: 'lead' }, 'WhoAteMyRAM calls something a leak only when its lowest point keeps rising for at least 5 minutes. Slow leaks need hours: turn on background watching in Settings.'),
    live.findings.map(f => h('article', { class: 'finding' }, h('span', { class: 'sev ' + f.severity }, SEV[f.severity]),
      h('div', null, h('h3', null, f.title), h('ul', null, f.evidence.map(e => h('li', null, e))), h('p', null, h('b', null, 'What to do: '), f.advice)),
      f.pid ? h('button', { class: 'act', onclick: () => details(f) }, 'Look inside') : h('span'))),
    h('p', { style: 'margin-top:24px' }, h('button', { class: 'act', onclick: saveReport }, 'Save report'))];
}
async function saveReport() {
  try {
    const r = await call('report'), a = h('a', { download: r.name, href: URL.createObjectURL(new Blob([r.text], { type: 'text/markdown' })) });
    a.click(); setTimeout(() => URL.revokeObjectURL(a.href), 1e4); toast('Report saved to your downloads. It contains program names and folders.');
  } catch (e) { toast(e.message); }
}

// ---- update watch
const date = d => new Date(d + 'T12:00').toLocaleDateString('en-GB', { day: 'numeric', month: 'long' });
function updates() {
  if (!watch) return h('h1', null, 'Reading the record…');
  const heavy = c => /heavier$/.test(c.effect), sure = c => !c.effect.startsWith('maybe'), l = watch.changes.filter(heavy), firm = l.filter(sure);
  const known = watch.changes.filter(c => c.effect !== 'learning'), young = watch.changes.filter(c => c.effect === 'learning'), plural = (n, t) => `${n} ${t}${n === 1 ? '' : 's'}`;
  const title = firm.length ? `${firm.length === 1 ? firm[0].label : firm.length + ' programs'} got heavier with an update` : l.length ? `${l.length === 1 ? l[0].label : l.length + ' programs'} may have got heavier with an update` : known.length ? 'No update made a program heavier' : 'Watching for updates';
  const otherWork = c => Math.abs(c.procsBefore - c.procsAfter) >= 2 && Math.max(c.procsBefore, c.procsAfter) > 1.25 * Math.min(c.procsBefore, c.procsAfter);
  const why = c => c.effect === 'same' ? 'Too small or too mixed' : sure(c) ? 'A clear step' : otherWork(c) ? 'Can be different work' : c.daysBefore < 7 || c.daysAfter < 7 ? 'More days will tell' : 'Some days differ';
  const verdict = c => c.effect === 'same' ? 'No clear change' : `${sure(c) ? '' : 'Maybe '}${c.percent}% ${heavy(c) ? 'heavier' : 'lighter'}`;
  const two = (a, b) => [h('div', null, a), h('div', { class: 'dim small' }, b)], name = c => two(c.label, `${c.from} to ${c.to}, ${date(c.day)}`);
  const bars = c => h('div', { class: 'days', role: 'img', 'aria-label': `Typical memory for each day, ${c.daysBefore} before and ${c.daysAfter} since the update` }, c.bars.map((b, i) => h('i', { class: i < c.split ? '' : i === c.split ? 'new first' : 'new', style: `height:${Math.max(5, b / Math.max(...c.bars) * 100)}%`, onmousemove: e => tip(e, `${i < c.split ? 'Before' : 'Since'} the update: ${size(b)}`), onmouseleave: () => tip() })));
  return [h('h1', null, title), h('p', { class: 'lead' }, 'Update Watch compares what each program holds before and after an update. The record stays on this computer.'),
    known.length ? h('section', null, table(['Program', 'One bar for each day', '#Before', '#Since', 'Result'], known.map(c => [name(c), bars(c), two(size(c.before), plural(c.daysBefore, 'day')), two(size(c.after), plural(c.daysAfter, 'day')), two(verdict(c), why(c))]))) : '',
    young.length ? h('section', null, h('h2', null, 'Still learning'), table(['Program', '#Days before', '#Days since', 'What is missing'], young.map(c => [name(c), c.daysBefore, c.daysAfter, c.daysBefore < 4 ? 'Too few days before this update' : plural(4 - c.daysAfter, 'more day') + ' of use']))) : '',
    watch.changes.length ? '' : h('p', null, watch.programs ? `Watching ${plural(watch.programs, 'program')} since ${date(watch.since)}. When one of them is updated, it appears here.` : 'The first programs are noted once they have been open for ten minutes.'),
    h('section', null, h('h2', null, 'How sure is it?'), h('p', { class: 'dim' }, 'A first answer needs 4 days of use before the update and 4 after it, and says “maybe”. A firm answer needs 7 and 7, nearly every day on the same side, and about as many processes as before.'),
      h('p', { class: 'dim' }, 'Only days on which WhoAteMyRAM is running are noted, and a day counts after half an hour of use. Steps under 50 MB or 15% are left out, and so is growth that began before the update. Snaps, Flatpaks and installed packages are watched.'))];
}

// ---- deep scan views
const needScan = what => [h('h1', null, what), h('p', { class: 'lead' }, 'Press Deep scan. It takes up to 20 seconds, only reads, and changes nothing.')];
const table = (heads, rows) => h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, heads.map(t => h('th', { class: t[0] === '#' ? 'num' : '' }, t.replace('#', ''))))), h('tbody', null, rows.map(r => h('tr', null, r.map((c, i) => h('td', { class: heads[i][0] === '#' ? 'num' : '' }, c)))))));
function kernel() {
  const s = live.sys, by = new Map();
  for (const z of deep?.zombies ?? []) { const k = z.name + '|' + (z.parentName ?? ''); by.set(k, { name: z.name, parent: z.parentName, n: (by.get(k)?.n ?? 0) + 1 }); }
  return [h('h1', null, `The kernel and drivers hold ${size(s.nonpaged + s.paged)}, which no program list shows`),
    h('section', null, chart('Kernel memory that can never leave RAM', size(s.nonpaged), hist?.nonpaged, { fmt: size })),
    h('section', null, h('h2', null, 'Who asked for it'), h('p', { class: 'dim' }, deep?.deep ? 'Drivers are matched by finding the tag inside their files, so several can match one tag.' : 'Every kernel allocation carries a four-letter tag. Run Deep scan to match tags to drivers.'),
      deep?.tags.length ? table(['Tag', '#Locked in RAM', '#Can be paged out', '#Open allocations', 'What it is', 'Found in'], deep.tags.map(t => [h('code', null, t.tag), t.nonpaged ? size(t.nonpaged) : '', t.paged ? size(t.paged) : '', num(t.live), t.owner ?? '', h('span', { class: 'small' }, t.drivers.slice(0, 3).join(', ') + (t.drivers.length > 3 ? ` and ${t.drivers.length - 3} more` : ''))])) : h('p', { class: 'empty' }, 'This system does not let normal users read kernel tags.')),
    h('section', null, h('h2', null, 'Exited, but not released'), h('p', { class: 'dim' }, 'These processes have finished. Another program still holds a handle to them, so the kernel must keep part of them.'),
      by.size ? table(['Process', '#Copies', 'Started by'], [...by.values()].sort((a, b) => b.n - a.n).map(z => [z.name, num(z.n), z.parent ?? 'a program that has closed'])) : h('p', null, 'None.'))];
}
function startup() {
  const d = deep?.deep; if (!d) return needScan('What starts with your computer, and what it costs');
  const on = d.startup.filter(i => i.enabled), cost = on.reduce((a, i) => a + i.private, 0);
  return [h('h1', null, `${on.length} programs start with your computer and hold ${size(cost)} now`),
    table(['Program', 'State', '#Memory now', '#CPU time used', 'Set in'], d.startup.map(i => [[h('div', null, i.name), h('div', { class: 'dim small' }, i.exe)], !i.enabled ? 'Turned off' : i.running ? 'On, running' : 'On, not running', i.running ? size(i.private) : '', i.running ? span(i.cpuSeconds) : '', i.source])),
    h('p', { class: 'dim', style: 'margin-top:14px' }, 'Turn a program off in Task Manager, Startup apps.')];
}
function storage() {
  const d = deep?.deep; if (!d) return needScan('Where disk space piles up');
  return [h('h1', null, `The usual places hold ${size(d.space.reduce((a, s) => a + s.bytes, 0))}`),
    h('section', null, h('h2', null, 'Drives'), table(['Drive', 'Used', '#Free', '#Size'], d.drives.map(v => [v.name, h('div', { class: 'track', role: 'img', 'aria-label': pct((1 - v.free / v.total) * 100) + ' used' }, h('i', { style: `width:${(1 - v.free / v.total) * 100}%` })), size(v.free), size(v.total)]))),
    h('section', null, h('h2', null, 'Where it piles up'), h('p', { class: 'dim' }, 'WhoAteMyRAM only measures. “At least” means some folders could not be read, or time ran out.'),
      table(['What', '#Size', '#Files', 'How to clear it'], d.space.map(s => [[h('div', null, s.label), h('div', { class: 'dim small' }, s.path)], (s.partial ? 'at least ' : '') + size(s.bytes), num(s.files), s.explain])))];
}
function settings() {
  const box = (k, t, d) => h('label', { class: 'set' }, h('span', null, t, h('div', { class: 'dim small' }, d)), h('input', { type: 'checkbox', ...(prefs?.[k] ? { checked: true } : {}), onchange: async e => { try { prefs = await call('settings', { [k]: e.target.checked }); } catch (x) { toast(x.message); } draw(); } }));
  const me = live.groups.flatMap(g => g.procs).filter(p => p.pid === live.self)[0];
  return [h('h1', null, 'Settings'),
    box('background', 'Keep watching after the window is closed', 'Stays as an icon in the top bar and takes one sample every 10 seconds. Turn this off and closing the window ends the app.'),
    box('autostart', 'Start watching when you log in', 'Adds WhoAteMyRAM to your startup programs, without a window.'),
    h('section', { style: 'margin-top:24px' }, h('h2', null, 'What WhoAteMyRAM itself uses'), h('p', { class: 'dim' }, me ? `The engine holds ${size(me.private)} and uses ${pct(me.cpu)} CPU. The window and the kernel reader come on top; find them under Programs.` : ''), h('p', { class: 'dim' }, 'Nothing leaves this computer. History is stored in your user folder.'))];
}

// ---- one process
async function details(p) {
  shown = p.pid + ':' + p.start;
  const d = $('#drawer'), mine = shown, close = () => { d.hidden = true; shown = null; };
  d.hidden = false; d.replaceChildren(h('p', { class: 'empty' }, 'Looking inside…'));
  let x; try { x = await call(`process?pid=${p.pid}&start=${p.start}`); } catch (e) { if (shown === mine) { close(); toast(e.message); } return; }
  if (shown !== mine) return;
  const m = x.trend.private, i = x.inside;
  const list = (t, note, rows, f) => rows?.length ? h('section', null, h('h2', null, t), note ? h('p', { class: 'dim small' }, note) : '', h('table', null, h('tbody', null, rows.map(r => h('tr', null, f(r).map((c, n) => h('td', { class: n ? 'num' : '' }, c))))))) : '';
  d.replaceChildren(
    h('div', { class: 'row' }, h('h2', { class: 'big' }, x.owner.label), h('button', { class: 'act end', onclick: close }, 'Close')),
    h('p', { class: 'dim' }, [x.name, 'PID ' + x.pid, x.task].filter(Boolean).join(', ')),
    h('div', { class: 'row' }, h('button', { class: 'act danger', disabled: x.system, title: x.system ? 'Part of the operating system' : undefined, onclick: () => end(x) }, 'End process'),
      x.path ? h('button', { class: 'act', onclick: () => call('reveal', { pid: x.pid, start: x.start }).catch(e => toast(e.message)) }, 'Show file') : ''),
    h('dl', null, [['Reserved', size(x.private)], ['In RAM', `${size(x.privWs)} own, ${size(Math.max(0, x.ws - x.privWs))} shared`], ['Graphics RAM', x.gpu ? size(x.gpu) : ''], ['Started', `${new Date(x.start).toLocaleString()}${x.parent ? ` by ${x.parent.name} (${x.parent.pid})` : ', by a program that has closed'}`], ['CPU time used', span(x.cpuSeconds)], ['Folder', x.cwd], ['File', x.path], ['Command', x.cmd]].filter(r => r[1]).map(([a, b]) => [h('dt', null, a), h('dd', a === 'Command' ? { class: 'long', tabindex: 0 } : null, b)])),
    h('section', null, chart('Reserved memory over time', size(x.private), x.series.private, { fmt: size }), h('p', { style: 'margin-top:10px' }, h('b', null, m.verdict === 'learning' ? '' : VERDICT[m.verdict] + '. '), m.reason + (m.growth >= MB ? `, ${size(m.growth)} more in ${span(m.span)}.` : '.'))),
    x.handles && x.series.handles.length > 2 ? h('section', null, chart('Open handles over time', num(x.handles), x.series.handles, { fmt: num }), h('p', { style: 'margin-top:10px' }, x.trend.handles.reason + '.')) : '',
    i.note ? h('p', { class: 'dim' }, i.note) : '',
    list('What its memory is made of', 'Address space in use. Not all of it is in RAM.', [...i.kinds].sort((a, b) => a.label.startsWith('Reserved') - b.label.startsWith('Reserved')), r => [r.label, size(r.bytes)]),
    list('Busiest threads', 'Measured for 0.6 seconds, in percent of one core.', i.threads?.filter(t => t.cpu > 0.05), t => [`${t.module || 'unknown'} (thread ${t.tid})`, pct(t.cpu)]),
    list('Open handles by type', '', i.handles, r => [r.label, num(r.count)]),
    list('Largest blocks', '', i.largest, r => [r.label, size(r.bytes)]),
    list('Largest files in memory', '', i.files, r => [r.label, size(r.bytes)]));
}
function end(x) {
  const d = $('#confirm');
  d.replaceChildren(h('h2', null, `End ${x.name}?`), h('p', null, `${x.owner.label}, PID ${x.pid}. It closes immediately and unsaved work in it is lost.`),
    h('div', { class: 'row' }, h('button', { class: 'act end', autofocus: true, onclick: () => d.close() }, 'Keep it running'), h('button', { class: 'act danger', onclick: async () => {
      d.close();
      try { await call('kill', { pid: x.pid, start: x.start }); $('#drawer').hidden = true; shown = null; toast(`Ended ${x.name}, which held ${size(x.private)}.`); await poll(); } catch (e) { toast(e.message); }
    } }, 'End process')));
  d.showModal();
}

// ---- rhythm
function fail(t) { $('#alert').hidden = !t; $('#alert').textContent = t ?? ''; }
async function poll() {
  try {
    const slow = !hist || tab === 'Overview' || tab === 'Kernel';
    const [l, st, hs, dp, up] = await Promise.all([call('live'), tab === 'Overview' ? call('layers') : past, slow ? call('history') : hist, tab === 'Kernel' || !deep ? call('scan') : deep, tab === 'Updates' ? call('updates') : watch]);
    live = l; past = st; hist = hs; deep = dp; watch = up;
    fail(l.error && 'Reading the system failed: ' + l.error);
    if (!pressed && !$('#confirm').open && !(getSelection()?.toString())) draw();
  } catch (e) { fail(e.message); }
}
$('#scan').addEventListener('click', async e => {
  const b = e.currentTarget; b.disabled = true; b.textContent = 'Scanning…'; scanning = Date.now(); $('#scanned').textContent = 'Takes up to 20 seconds'; draw();
  try { deep = await call('scan', {}); scanning = 0; await poll(); toast(`Scan finished in ${span(deep.deep.took / 1000)}.`); } catch (x) { toast(x.message); }
  scanning = 0; b.disabled = false; b.textContent = 'Deep scan'; draw();
});
addEventListener('keydown', e => { if (e.key === 'Escape' && !$('#confirm').open) { $('#drawer').hidden = true; shown = null; } });
addEventListener('pointerdown', () => (pressed = true), true); // a redraw in the middle of a click would swallow it
for (const e of ['pointerup', 'pointercancel']) addEventListener(e, () => (pressed = false), true);
addEventListener('blur', () => (pressed = false)); // the window lost focus; blur of single elements does not arrive here
addEventListener('resize', () => { clearTimeout(draw.t); draw.t = setTimeout(draw, 80); });
new EventSource('/api/stream'); // tells the engine that this window is open
call('settings').then(p => (prefs = p));
(async function loop() { if (!document.hidden || !live) await poll(); setTimeout(loop, live?.ready ? 2000 : 400); })();
if (location.hash === '#optimize') { history.replaceState(null, '', '/'); tab = 'Optimize'; look().then(askOptimize); }
else if (Object.hasOwn(TABS, location.hash.slice(1))) { tab = location.hash.slice(1); history.replaceState(null, '', '/'); if (tab === 'Optimize') look(); } // opened from a notification
