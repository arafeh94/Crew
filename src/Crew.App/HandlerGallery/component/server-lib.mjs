// The component viewer's server, its parts without Vite (tests/handlers/component.test.js).
import path from "node:path";

/** Where a component's example is kept, and its name to Vite: beside the component, "src/Form.tsx.example.tsx". */
export const exampleOf = (file) => `${file}.example.tsx`;

const LOCAL_SCRIPT = /<script\b[^>]*\bsrc=["'](?!https?:|\/\/)\/?(?:\.\/)?([^"']+\.(?:[cm]?[jt]sx?))["'][^>]*>\s*<\/script>/gi;

/** The app's own entry (src/main.tsx), from its index.html; null when it has none. */
export function entryOf(root, read) {
  const html = read(path.join(root, "index.html"));
  return html ? [...html.matchAll(LOCAL_SCRIPT)][0]?.[1] ?? null : null;
}

/** The style sheets the app loads for every page: those its entry imports, then its App's. From the root. */
export function stylesOf(root, read) {
  const entry = entryOf(root, read);
  if (!entry) return [];
  const found = [];
  const take = (file, deep) => {
    const code = read(path.join(root, file));
    if (code === null) return false;
    const dir = path.posix.dirname(file);
    const at = (spec) => spec.startsWith("@/") ? `src/${spec.slice(2)}` : spec.startsWith(".") ? path.posix.normalize(`${dir}/${spec}`) : null;
    for (const [, spec] of code.matchAll(/^\s*import\s+["']([^"']+\.(?:css|scss|sass|less|styl))["']/gm)) {
      // A package's sheet ("katex/dist/katex.min.css") goes by its own name.
      const file = at(spec);
      if (file === null || read(path.join(root, file)) !== null) found.push(file ?? `@id/${spec}`);
    }
    if (!deep) return true;
    for (const [, spec] of code.matchAll(/^\s*import\s+(?:\w+|\{\s*App\s*\})\s+from\s+["']([^"']*\/App(?:\.[jt]sx?)?)["']/gm)) {
      const base = at(spec);
      if (base) for (const ext of ["", ".tsx", ".jsx", ".ts", ".js"]) if (/\.\w+$/.test(base + ext) && take(base + ext, false)) break;
    }
    return true;
  };
  take(entry, true);
  return [...new Set(found)];
}

const attr = (s) => String(s).replace(/&/g, "&amp;").replace(/"/g, "&quot;").replace(/</g, "&lt;");

/**
 * The page a component is drawn in: the app's own index.html (its fonts, its <html> attributes) with every script file
 * taken out and Crew's entry in their place. `theme` ("light" | "dark") is set the ways apps keep it: localStorage's
 * "theme", data-theme, a class, color-scheme.
 */
export function pageOf(index, file, theme) {
  let html = index && /<body[\s>]/i.test(index) && /<\/head>/i.test(index) ? index
    : `<!doctype html><html lang="en"><head><meta charset="utf-8"></head><body></body></html>`;
  html = html.replace(/<script\b[^>]*\bsrc=[^>]*>\s*<\/script>/gi, "").replace(/<noscript\b[\s\S]*?<\/noscript>/gi, "")
    .replace(/<link\b[^>]*\brel=["'](?:manifest|modulepreload)["'][^>]*>/gi, "");
  if (theme === "dark" || theme === "light") {
    const other = theme === "dark" ? "light" : "dark";
    html = html.replace(/<head(\s[^>]*)?>/i, (h) => `${h}<script>try{localStorage.setItem("theme","${theme}")}catch{}</script>`)
      .replace(/<\/head>/i, (h) => `<script>(function(e){e.setAttribute("data-theme","${theme}");e.classList.remove("${other}");e.classList.add("${theme}");e.style.colorScheme="${theme}"})(document.documentElement)</script>${h}`);
  }
  const root = /<[a-z]+\b[^>]*\bid=["']root["']/i.test(html) ? "" : `<div id="root"></div>`;
  // (A function: "$&" in a file's name isn't a pattern.)
  return html.replace(/<\/body>/i, (b) => `${root}<script type="module" src="/__crew/entry.js?file=${attr(encodeURIComponent(file))}"></script>${b}`);
}
