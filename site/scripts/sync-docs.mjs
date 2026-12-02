// Copies the repository's docs/ into the Starlight content folder, so docs/ stays the only
// source: the same files render on GitHub and on the site. Runs before `astro dev` and `astro build`.
//
// For each page it:
// - takes the first "# Heading" as the frontmatter title and removes it (Starlight prints the title);
// - turns links to other docs/*.md files into site routes, and links to other repository files
//   into GitHub links;
// - points images under public/ at the copies in site/public/media/;
// - turns ```mermaid blocks into <pre class="mermaid"> for the client-side renderer;
// - replaces emoji and symbol marks (outside code) with Font Awesome icons.
//
// It also copies the logo, social preview and screenshots from public/ to site/public/media/,
// and the logo to site/src/assets/ for the docs header.
import { cp, mkdir, readdir, readFile, rm, writeFile } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { faCheck, faLock } from "@fortawesome/free-solid-svg-icons";

const siteDir = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const repoDir = path.resolve(siteDir, "..");
const docsDir = path.join(repoDir, "docs");
const outDir = path.join(siteDir, "src", "content", "docs", "docs");
const mediaDir = path.join(siteDir, "public", "media");

const base = (process.env.SITE_BASE ?? "/").replace(/\/?$/, "/");
const repoUrl = "https://github.com/tavobarrientos/AcidBoy/blob/main/";

/** Inline SVG for a Font Awesome icon, labelled for screen readers. */
function faSvg(icon, label) {
  const [width, height, , , d] = icon.icon;
  const paths = (Array.isArray(d) ? d : [d]).map((p) => `<path fill="currentColor" d="${p}"/>`).join("");
  return `<svg class="fa-icon" viewBox="0 0 ${width} ${height}" role="img" aria-label="${label}">${paths}</svg>`;
}

// Marks used in docs/ (they read fine on GitHub) and the icon each becomes on the site.
const ICONS = new Map([
  ["\u{1F512}", faSvg(faLock, "Requires sign-in")], // lock
  ["✓", faSvg(faCheck, "Yes")], // check mark
]);
const iconPattern = new RegExp(`(${[...ICONS.keys()].join("|")})️?`, "gu");

function replaceIcons(text) {
  // Leave inline code alone.
  return text
    .split(/(`[^`\n]*`)/)
    .map((part, i) => (i % 2 ? part : part.replace(iconPattern, (_, mark) => ICONS.get(mark))))
    .join("");
}

async function* walk(dir) {
  for (const entry of await readdir(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) yield* walk(full);
    else if (entry.name.endsWith(".md")) yield full;
  }
}

/** The site route of a file in docs/: docs/README.md is /docs/, docs/server/api.md is /docs/server/api/. */
function routeFor(docFile) {
  const rel = path.relative(docsDir, docFile).replaceAll("\\", "/").replace(/\.md$/, "");
  const slug = rel === "README" ? "" : rel.replace(/\/README$/, "").toLowerCase() + "/";
  return `${base}docs/${slug}`;
}

/** Where a docs file is written in the content collection. */
function outputFor(docFile) {
  const rel = path.relative(docsDir, docFile).replace(/\.md$/, "");
  return path.join(outDir, (rel === "README" ? "index" : rel.toLowerCase()) + ".md");
}

function escapeHtml(text) {
  return text.replaceAll("&", "&amp;").replaceAll("<", "&lt;").replaceAll(">", "&gt;");
}

function rewriteTarget(target, fromFile) {
  if (/^(https?:|mailto:|#)/.test(target)) return target;
  const [file, hash = ""] = target.split("#");
  const anchor = hash ? `#${hash}` : "";
  const resolved = path.resolve(path.dirname(fromFile), file);
  const relToRepo = path.relative(repoDir, resolved).replaceAll("\\", "/");

  if (relToRepo.startsWith("public/")) return `${base}media/${relToRepo.slice("public/".length)}`;
  if (resolved.startsWith(docsDir + path.sep) && file.endsWith(".md")) return routeFor(resolved) + anchor;
  if (resolved === path.join(repoDir, "README.md")) return `https://github.com/tavobarrientos/AcidBoy${anchor}`;
  return repoUrl + relToRepo + anchor;
}

function convert(markdown, fromFile) {
  let text = markdown.replace(/\r\n/g, "\n");

  // Title: the first level-1 heading. Anything before it (like the logo on docs/README.md) is dropped.
  const heading = text.match(/^# (.+)$/m);
  if (!heading) throw new Error(`${fromFile} has no "# Title" heading`);
  const title = heading[1].replaceAll("`", "").trim();
  text = text.slice(heading.index + heading[0].length).replace(/^\n+/, "");

  // Mermaid diagrams render in the browser; keep them away from the code highlighter.
  text = text.replace(/^```mermaid\n([\s\S]*?)^```$/gm, (_, src) => `<pre class="mermaid">${escapeHtml(src.trimEnd())}</pre>`);

  // Links and images, outside fenced code blocks.
  const parts = text.split(/(^```[\s\S]*?^```$)/m);
  for (let i = 0; i < parts.length; i += 2) {
    parts[i] = parts[i]
      .replace(/(!?\[[^\]]*\]\()([^)\s]+)(\))/g, (_, open, target, close) => open + rewriteTarget(target, fromFile) + close)
      .replace(/(<img\b[^>]*\bsrc=")([^"]+)(")/g, (_, open, target, close) => open + rewriteTarget(target, fromFile) + close);
    parts[i] = replaceIcons(parts[i]);
  }
  text = parts.join("");

  const front = `---\ntitle: ${JSON.stringify(title)}\neditUrl: ${JSON.stringify(repoUrl + path.relative(repoDir, fromFile).replaceAll("\\", "/"))}\n---\n\n`;
  return front + text;
}

await rm(outDir, { recursive: true, force: true });
let count = 0;
for await (const file of walk(docsDir)) {
  const target = outputFor(file);
  await mkdir(path.dirname(target), { recursive: true });
  await writeFile(target, convert(await readFile(file, "utf8"), file));
  count++;
}

await rm(mediaDir, { recursive: true, force: true });
await mkdir(mediaDir, { recursive: true });
for (const name of ["logo.png", "social-preview.png", "screenshots"]) {
  await cp(path.join(repoDir, "public", name), path.join(mediaDir, name), { recursive: true });
}

// Starlight optimizes its header logo, so it must live under src/.
await mkdir(path.join(siteDir, "src", "assets"), { recursive: true });
await cp(path.join(repoDir, "public", "logo.png"), path.join(siteDir, "src", "assets", "logo.png"));

console.log(`sync-docs: ${count} pages from docs/, media from public/ (base ${base})`);
