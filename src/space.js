// Measures the usual places where disk space piles up. Reads only; never deletes.
import fsp from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';

/** Adds up a folder. Links are not followed; stops at the deadline and says so. */
export async function measure(dir, deadline = Infinity) {
  const r = { bytes: 0, files: 0, partial: false }, todo = [dir];
  while (todo.length) {
    if (Date.now() > deadline) { r.partial = true; break; }
    const d = todo.pop();
    let list;
    try { list = await fsp.readdir(d, { withFileTypes: true }); } catch { r.partial = true; continue; }
    const files = list.filter(e => e.isFile());
    for (const e of list) if (e.isDirectory()) todo.push(path.join(d, e.name));
    for (let i = 0; i < files.length; i += 64)
      for (const s of await Promise.all(files.slice(i, i + 64).map(e => fsp.lstat(path.join(d, e.name)).catch(() => null))))
        if (s) { r.bytes += s.size; r.files++; }
  }
  return r;
}

function places() {
  const home = os.homedir(), H = (...a) => path.join(home, ...a);
  return [
    ['npx packages', H('.npm/_npx'), 'Tools downloaded by npx. They download again when needed.'],
    ['npm cache', H('.npm/_cacache'), 'Clear it with: npm cache clean --force'],
    ['Gradle cache', H('.gradle/caches'), 'Build files for Android and Java projects.'],
    ['Maven repository', H('.m2/repository'), 'Java libraries. They download again when needed.'],
    ['NuGet packages', H('.nuget/packages'), 'Clear it with: dotnet nuget locals all --clear'],
    ['Hugging Face models', H('.cache/huggingface'), 'Downloaded AI models.'],
    ['Ollama models', H('.ollama/models'), 'Remove single models with: ollama rm <name>'],
    ['Your cache folder', H('.cache'), 'Program caches. Includes any Hugging Face models above.'], ['Your Trash', H('.local/share/Trash'), 'Empty it from the file manager.'],
    ['System logs', '/var/log', 'Shrink with: sudo journalctl --vacuum-size=200M'], ['Downloaded packages', '/var/cache/apt/archives', 'Clear it with: sudo apt clean'],
    ['Snap packages', '/var/lib/snapd/snaps', 'Old versions are kept here too.'], ['Docker data', '/var/lib/docker', 'Check with: docker system df'], ['Crash reports', '/var/crash', 'Safe to delete after reading.']];
}

export async function scanSpace(budget = 20000) {
  const deadline = Date.now() + budget, todo = places(), out = [];
  const worker = async () => {
    for (let p; (p = todo.shift());) {
      const [label, where, explain] = p;
      const s = await fsp.stat(where).catch(() => null) ?? await sizeInParent(where);
      if (!s) continue;
      const m = s.isDirectory() ? await measure(where, deadline) : { bytes: s.size, files: 1, partial: false };
      if (m.bytes > 1e6) out.push({ label, path: where, explain, ...m });
    }
  };
  await Promise.all([worker(), worker(), worker(), worker()]);
  return out.sort((a, b) => b.bytes - a.bytes);
}
const sizeInParent = f => fsp.lstat(f).catch(() => null); // locked system files answer lstat, not stat

export async function drives() {
  const names = ['/', '/home', '/boot'];
  const seen = new Set();
  return (await Promise.all(names.map(async name => {
    const [s, id] = await Promise.all([fsp.statfs(name).catch(() => null), fsp.stat(name).catch(() => null)]);
    return s && s.blocks ? { name, dev: id?.dev, total: s.blocks * s.bsize, free: s.bavail * s.bsize } : null;
  }))).filter(d => d && !seen.has(d.dev) && seen.add(d.dev));
}
