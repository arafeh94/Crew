// The component viewer's server: runs the project's OWN Vite (its config, plugins, aliases, Tailwind…) so a .tsx / .jsx
// is built as the app builds it. Crew starts one per project (PreviewServer) and stops it by closing its stdin, so it
// never outlives Crew, even when Crew crashes. Nothing is written in the project: Vite's cache and the examples are in
// Crew's folder.
//
//   node server.mjs <project root> <examples folder> <cache folder>
//   stdout, a JSON line each: {"ready": "http://127.0.0.1:PORT"} or {"error": "why"}
//
//   /__crew/page?file=src/Form.tsx&state=Filled+in&theme=dark   the page the viewer frames
//   /__crew/where?url=…&line=…&column=…                         a served file's line → the source's line
//
// The page can't reach the app's backend: its Content-Security-Policy connects to this server only, and the project's
// dev proxy is off. The runtime answers fetch from the example's `responses`.
import { createRequire } from "node:module";
import { SourceMap } from "node:module";
import { pathToFileURL, fileURLToPath } from "node:url";
import { createServer as createTcp } from "node:net";
import fs from "node:fs";
import path from "node:path";
import { exampleOf, stylesOf, entryOf, pageOf } from "./server-lib.mjs";

const HERE = path.dirname(fileURLToPath(import.meta.url));
const IDLE_MS = 5 * 60 * 1000; // no page open for this long: stop (Crew starts it again when needed)
const say = (m) => process.stdout.write(JSON.stringify(m) + "\n");
const slash = (p) => p.replaceAll("\\", "/");

const freePort = () => new Promise((resolve, reject) => {
  const s = createTcp();
  s.once("error", reject);
  s.listen(0, "127.0.0.1", () => { const { port } = s.address(); s.close(() => resolve(port)); });
});

async function main() {
  const [root, examples, cacheDir] = process.argv.slice(2).map((p) => slash(path.resolve(p)));
  process.chdir(root); // configs read process.cwd()
  process.env.NODE_ENV = "development";
  const need = createRequire(path.join(root, "package.json"));
  const vite = await import(pathToFileURL(path.join(path.dirname(need.resolve("vite/package.json")), "dist/node/index.js")));
  const port = await freePort();
  const origin = `http://127.0.0.1:${port}`;
  const csp = `default-src * data: blob: 'unsafe-inline'; script-src 'self' blob: 'unsafe-inline' 'unsafe-eval'; `
    + `connect-src 'self' ws://127.0.0.1:${port} data: blob:; form-action 'none'; object-src 'none'; frame-src 'self' data: blob:; `
    + "frame-ancestors https://handlers.crew https://diff.crew";

  const read = (p) => { try { return fs.readFileSync(p, "utf8"); } catch { return null; } };
  const inRoot = (file) => {
    const full = slash(path.resolve(root, file));
    return full.startsWith(root + "/") && fs.existsSync(full) ? full : null;
  };

  /** Crew's modules: the page's entry, the runtime, and each component's example, beside the component. */
  const plugin = {
    name: "crew-component-preview",
    enforce: "pre",
    configResolved(config) { config.server.proxy = undefined; }, // the project's dev proxy leads to its backend
    resolveId(id) {
      if (id.startsWith("/__crew/")) return id;
      const file = id.split("?")[0];
      if (!file.endsWith(exampleOf(""))) return null;
      const rel = file.startsWith(root + "/") ? file.slice(root.length + 1) : file.replace(/^\/+/, "");
      return fs.existsSync(path.join(examples, rel)) ? `${root}/${rel}` : null;
    },
    load(id) {
      if (id.startsWith("/__crew/runtime.js")) return read(path.join(HERE, "runtime.js"));
      if (id.startsWith("/__crew/entry.js")) {
        const file = new URL(id, origin).searchParams.get("file") ?? "";
        const styles = stylesOf(root, read);
        return [
          `import { start } from "/__crew/runtime.js";`,
          `start(async () => {`,
          ...styles.map((s) => `  await import(${JSON.stringify("/" + s)});`),
          `  return import(${JSON.stringify("/" + exampleOf(file))});`,
          `});`,
        ].join("\n");
      }
      const file = id.split("?")[0];
      if (file.endsWith(exampleOf("")) && file.startsWith(root + "/")) return read(path.join(examples, file.slice(root.length + 1)));
      return null;
    },
    configureServer(server) {
      server.watcher.add(examples);
      server.watcher.on("all", (_, changed) => {
        const file = slash(path.resolve(changed));
        if (!file.startsWith(examples + "/")) return;
        for (const m of server.moduleGraph.getModulesByFile(`${root}/${file.slice(examples.length + 1)}`) ?? []) server.moduleGraph.invalidateModule(m);
        server.ws.send({ type: "full-reload", path: "*" });
      });
      server.middlewares.use(async (req, res, next) => {
        res.setHeader("Content-Security-Policy", csp); // every document: a link in a component may load the app itself
        const url = new URL(req.url, origin);
        try {
          if (url.pathname === "/__crew/page") {
            const file = url.searchParams.get("file") ?? "";
            if (!inRoot(file)) { res.statusCode = 404; res.end("Not a file of this project."); return; }
            const html = pageOf(read(path.join(root, "index.html")), file, url.searchParams.get("theme"));
            res.setHeader("Content-Type", "text/html; charset=utf-8");
            res.setHeader("Cache-Control", "no-store");
            res.end(await server.transformIndexHtml("/index.html", html));
            return;
          }
          if (url.pathname === "/__crew/where") {
            const at = await where(server, url.searchParams);
            res.setHeader("Content-Type", "application/json");
            res.end(JSON.stringify(at));
            return;
          }
        } catch (e) { next(e); return; }
        next();
      });
    },
  };

  /** The source line behind a line of a served module (its source map), as {file (from the root), line, example}. */
  async function where(server, q) {
    const target = new URL(q.get("url") ?? "", origin);
    const mod = await server.moduleGraph.getModuleByUrl(target.pathname + target.search.replace(/[?&]t=\d+/, ""));
    if (!mod?.file) return null;
    let line = Number(q.get("line")) || 1;
    const map = mod.transformResult?.map;
    if (map?.mappings) {
      const found = new SourceMap(map).findEntry(line - 1, Math.max(0, (Number(q.get("column")) || 1) - 1));
      if (found.originalLine !== undefined) line = found.originalLine + 1;
    }
    const file = slash(mod.file);
    if (!file.startsWith(root + "/")) return null;
    return { file: file.slice(root.length + 1), line, example: file.endsWith(exampleOf("")) };
  }

  const server = await vite.createServer({
    root, cacheDir, mode: "development", logLevel: "error", clearScreen: false,
    server: {
      host: "127.0.0.1", port, strictPort: true, open: false,
      hmr: { protocol: "ws", host: "127.0.0.1", port, clientPort: port, overlay: false },
    },
    plugins: [plugin],
  });
  await server.listen();
  say({ ready: origin, entry: entryOf(root, read) });

  let last = Date.now();
  setInterval(() => {
    if (server.ws.clients.size > 0) last = Date.now();
    else if (Date.now() - last > IDLE_MS) process.exit(0);
  }, 30_000).unref();
}

process.stdin.on("end", () => process.exit(0)).on("error", () => process.exit(0)).resume();
main().catch((e) => {
  say({ error: String(e?.message ?? e).split("\n")[0].slice(0, 400) });
  process.exitCode = 1;
  setTimeout(() => process.exit(1), 100);
});
