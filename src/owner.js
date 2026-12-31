// Works out who is really behind a process.
const RUNTIMES = /^(node|python|pythonw|java|javaw|deno|bun|ruby|php|esbuild|dotnet|perl)[\d.]*$/i;
const SYSTEM_DIR = /^([a-z]:\\windows(\\|$)|[a-z]:\\program files|\/(usr|bin|sbin|lib|opt|proc)(\/|$))/i;

export const base = p => (p || '').replace(/[\\/]+$/, '').split(/[\\/]/).pop();
export const stem = name => (name || '').replace(/\.exe$/i, '');
export function runtimeOf(p) {
  const m = RUNTIMES.exec(stem(p.name));
  return m ? m[1].toLowerCase() : '';
}

/** The project folder a runtime process works for: its working folder, or else
 *  the folder of the script on its command line. */
export function projectDir(p) {
  const cwd = (p.cwd || '').replace(/[\\/]+$/, '');
  if (cwd && !/^[a-z]:$/i.test(cwd) && !SYSTEM_DIR.test(cwd)) return cwd;
  for (const m of (p.cmd || '').matchAll(/"([^"]+)"|(\S+)/g)) {
    const a = m[1] || m[2];
    if (!/^([a-z]:\\|\/)/i.test(a) || SYSTEM_DIR.test(a)) continue;
    const parts = a.split(/[\\/]/), nm = parts.indexOf('node_modules');
    const dir = parts.slice(0, nm > 0 ? nm : -1).join(a.includes('\\') ? '\\' : '/');
    if (dir) return dir;
  }
  return '';
}

// WhoAteMyRAM's engine, its kernel reader and its window.
const SELF = /[\\/]main\.js"?\s+--(engine|print-url)|[\\/]src[\\/]probe\.ps1|[\\/]whoatemyram[\\/]+window\b/i;
const FRAMEWORK = /^(electron|nw\.?js|chromium|application|setup)$/i;

export function owner(p) {
  if (SELF.test(p.cmd || '')) return { key: 'app:self', label: 'WhoAteMyRAM' };
  if (p.services?.length) {
    const label = 'Service: ' + p.services.slice(0, 2).join(', ') + (p.services.length > 2 ? ` +${p.services.length - 2}` : '');
    return { key: 'svc:' + p.services.join(), label };
  }
  const host = /--webview-exe-name=("?)([^"]+?)\1(\s|$)/i.exec(p.cmd || '');
  if (host) return { key: 'app:' + stem(host[2]).toLowerCase(), label: stem(host[2]) };
  const rt = runtimeOf(p);
  if (rt) {
    const dir = projectDir(p);
    return dir ? { key: `${rt}:${dir.toLowerCase()}`, label: `${rt}: ${base(dir)}`, dir } : { key: rt + ':', label: rt };
  }
  const name = stem(p.name);
  return { key: 'app:' + name.toLowerCase(), label: p.desc && !FRAMEWORK.test(p.desc) ? p.desc : name };
}

/** A short name for what a process was asked to do, from its command line. */
export function task(p) {
  const args = [...(p.cmd || '').matchAll(/"([^"]*)"|(\S+)/g)].map(m => m[1] ?? m[2]).slice(1);
  const type = args.find(a => a.startsWith('--type='));
  if (type) return type.slice(7);
  const i = args.findIndex(a => !a.startsWith('-'));
  if (i < 0) return '';
  const script = args[i].replaceAll('\\', '/'), next = args.slice(i + 1).find(a => !a.startsWith('-'));
  if (/\/npx-cli\.js$/.test(script)) return next ? 'npx ' + next : 'npx';
  const pkg = /.*node_modules\/(?:\.bin\/+\.\.\/)?((?:@[^/]+\/)?[^/]+)/.exec(script);
  if (pkg) return pkg[1] + (next && /^[\w:-]+$/.test(next) ? ' ' + next : '');
  return runtimeOf({ name: base(/^\s*(?:"([^"]*)"|(\S+))/.exec(p.cmd)?.slice(1).find(Boolean)) }) ? base(script) : '';
}
