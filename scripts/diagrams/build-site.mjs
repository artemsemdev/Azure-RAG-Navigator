#!/usr/bin/env node
// Builds the static GitHub Pages site for the diagrams.
//
//   node scripts/diagrams/build-site.mjs [outDir=_site]
//
// Expects scripts/diagrams/render.sh to have rendered docs/diagrams/html first.
// Output:
//   <outDir>/index.html              landing page listing every diagram
//   <outDir>/diagrams/<name>.html    interactive Archify viewer
//   <outDir>/svg/<name>.svg          static preview
import { readFileSync, readdirSync, mkdirSync, copyFileSync, writeFileSync, existsSync, rmSync } from 'node:fs';
import { join, resolve, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..');
const outDir = resolve(root, process.argv[2] ?? '_site');
const srcDir = join(root, 'docs/diagrams/src');
const htmlDir = join(root, 'docs/diagrams/html');
const comparison = 'v1-to-v2.html';
const pngDir = join(root, 'docs/diagrams/png');
const svgDir = join(root, 'docs/diagrams/svg');
const repoUrl = 'https://github.com/artemsemdev/Azure-RAG-Navigator';

const escape = (s) => String(s).replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]);

const diagrams = readdirSync(srcDir)
  .filter((f) => f.endsWith('.json'))
  .map((file) => {
    const [name, type] = file.replace(/\.json$/, '').split(/\.(?=[^.]+$)/);
    const spec = JSON.parse(readFileSync(join(srcDir, file), 'utf8'));
    return { file, name, type, title: spec.meta?.title ?? name };
  })
  .sort((a, b) => a.name.localeCompare(b.name));

const missing = diagrams.filter((d) => !existsSync(join(htmlDir, `${d.name}.html`)) || !existsSync(join(svgDir, `${d.name}.svg`)));
if (missing.length > 0) {
  console.error(`Missing rendered HTML or SVG for: ${missing.map((d) => d.name).join(', ')}. Run scripts/diagrams/render.sh first.`);
  process.exit(1);
}

rmSync(outDir, { recursive: true, force: true });
mkdirSync(join(outDir, 'diagrams'), { recursive: true });
mkdirSync(join(outDir, 'svg'), { recursive: true });
mkdirSync(join(outDir, 'png'), { recursive: true });
for (const d of diagrams) {
  copyFileSync(join(htmlDir, `${d.name}.html`), join(outDir, 'diagrams', `${d.name}.html`));
  copyFileSync(join(svgDir, `${d.name}.svg`), join(outDir, 'svg', `${d.name}.svg`));
  const png = `${d.name}.png`;
  if (existsSync(join(pngDir, png))) copyFileSync(join(pngDir, png), join(outDir, 'png', png));
}

copyFileSync(join(htmlDir, comparison), join(outDir, 'diagrams', comparison));

const cards = diagrams
  .map(
    (d) => `      <li class="card">
        <a href="diagrams/${escape(d.name)}.html" aria-label="Open ${escape(d.title)}">
          <img src="svg/${escape(d.name)}.svg" alt="${escape(d.title)}" loading="lazy">
        </a>
        <div class="meta">
          <h2><a href="diagrams/${escape(d.name)}.html">${escape(d.title)}</a></h2>
          <p><span class="type">${escape(d.type)}</span>
             <a href="${repoUrl}/blob/master/docs/diagrams/src/${escape(d.file)}">source</a>
             ${existsSync(join(pngDir, `${d.name}.png`)) ? `<a href="png/${escape(d.name)}.png">PNG</a>` : ''}</p>
        </div>
      </li>`,
  )
  .join('\n');

writeFileSync(
  join(outDir, 'index.html'),
  `<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <meta name="color-scheme" content="light dark">
  <title>RAG Navigator — Architecture Diagrams</title>
  <style>
    :root { --bg:#f6f7f9; --fg:#1b1f24; --muted:#5b6470; --card:#fff; --line:#d9dde3; --accent:#0e7c66; }
    @media (prefers-color-scheme: dark) { :root { --bg:#0d1117; --fg:#e6edf3; --muted:#9aa4b0; --card:#161b22; --line:#30363d; --accent:#3fb950; } }
    * { box-sizing: border-box; }
    body { margin:0; font:16px/1.5 system-ui, -apple-system, "Segoe UI", sans-serif; background:var(--bg); color:var(--fg); }
    header, main, footer { max-width:1200px; margin:0 auto; padding:0 24px; }
    header { padding-top:48px; }
    h1 { margin:0 0 8px; font-size:2rem; }
    header p { margin:0; color:var(--muted); max-width:760px; }
    a { color:var(--accent); }
    ul { list-style:none; padding:0; margin:32px 0; display:grid; gap:24px; grid-template-columns:repeat(auto-fill, minmax(340px, 1fr)); }
    .card { background:var(--card); border:1px solid var(--line); border-radius:12px; overflow:hidden; display:flex; flex-direction:column; }
    .card img { display:block; width:100%; aspect-ratio:16/10; object-fit:contain; background:var(--bg); padding:12px; border-bottom:1px solid var(--line); }
    .meta { padding:14px 16px; }
    .meta h2 { margin:0 0 6px; font-size:1.05rem; }
    .meta h2 a { color:var(--fg); text-decoration:none; }
    .meta p { margin:0; font-size:.9rem; color:var(--muted); display:flex; gap:12px; align-items:center; }
    .type { border:1px solid var(--line); border-radius:999px; padding:1px 10px; font-family:ui-monospace, monospace; font-size:.8rem; }
    footer { color:var(--muted); font-size:.85rem; padding-bottom:48px; }
  </style>
</head>
<body>
  <header>
    <h1>RAG Navigator — Architecture Diagrams</h1>
    <p>Interactive, validated diagrams-as-code for <a href="${repoUrl}">RAG Navigator</a>. Open a diagram to focus components, trace routes, switch themes and export. Every diagram is generated from a JSON source in the repository.</p>
  </header>
  <main>
    <p><a href="diagrams/${comparison}">Compare v1 and v2 architecture</a></p>
    <ul>
${cards}
    </ul>
  </main>
  <footer>
    ${diagrams.length} diagram(s) · Rendered with <a href="https://github.com/tt-a1i/archify">Archify</a> · <a href="${repoUrl}/tree/master/docs/diagrams">How diagrams are made</a>
  </footer>
</body>
</html>
`,
);

console.log(`Built ${diagrams.length} diagram page(s) into ${outDir}`);
