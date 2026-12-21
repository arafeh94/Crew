// Tests for the React preview's logic: reading imports and exports, sample props, versions from package.json, the
// module graph (with the vendored Sucrase), providers, the frame's stubs and page, and the messages for errors.
// Run: node --test tests/handlers
const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const DIR = path.join(__dirname, "..", "..", "src", "Crew.App", "HandlerGallery", "react");
const R = require(path.join(DIR, "react.js"));

const sucrase = (() => {
  const ctx = {};
  vm.createContext(ctx);
  vm.runInContext(`${fs.readFileSync(path.join(DIR, "vendor", "sucrase.js"), "utf8")};this.out = sucrase;`, ctx);
  return ctx.out;
})();
const compile = (code, url, p) => sucrase.transform(code, { transforms: R.transformsFor(url), jsxRuntime: "automatic", production: true, disableESTransforms: true, filePath: p }).code;

// ---- reading code

test("imports: static, side effect, re-export and dynamic; comments, strings, templates and regexes don't count", () => {
  const code = [
    `import React, { useState } from "react";`,
    `import './styles.css';`,
    `export { Button } from "./Button";`,
    `export * from '../lib/util';`,
    `const Lazy = import("./Lazy");`,
    `// import nope from "commented";`,
    `/* import nope from "block"; */`,
    `const s = "import x from 'in-a-string'";`,
    "const t = `import y from \"${dir}/in-a-template\"`;",
    `const re = /from "x"/;`,
    `obj.import("not-a-module");`,
  ].join("\n");
  assert.deepEqual(R.findImports(code).map((i) => [i.spec, i.kind]), [
    ["react", "static"], ["./styles.css", "static"], ["./Button", "static"], ["../lib/util", "static"], ["./Lazy", "dynamic"],
  ]);
});

test("imports: a clause over several lines, and Sucrase's own output", () => {
  const js = compile(`import {\n  a,\n  b as c,\n} from "./x";\nimport type { T } from "./types";\nexport default function A(p: T) { return <div>{a}{c}</div>; }`, "/A.tsx", "A.tsx");
  assert.deepEqual(R.findImports(js).map((i) => i.spec), ["react/jsx-runtime", "./x"]);
});

test("imports are rewritten in place, keeping the quotes", () => {
  const code = `import a from "./a";\nimport b from './b';\nimport("./c");`;
  const out = R.rewriteImports(code, R.findImports(code), (s) => (s === "./b" ? "https://repo.crew/src/b.tsx" : s === "./c" ? "x'y" : null));
  assert.equal(out, `import a from "./a";\nimport b from 'https://repo.crew/src/b.tsx';\nimport("x%27y");`);
});

test("import.meta and process.env become values the frame defines", () => {
  const out = R.rewriteMeta(`const u = import.meta.env.VITE_API ?? process.env.REACT_APP_API;\nconst k = "import.meta";`, "https://repo.crew/src/a.ts");
  assert.match(out, /^const __crewEnv = globalThis\.__crewEnv \|\| \{\}, __crewMeta = \{ url: "https:\/\/repo\.crew\/src\/a\.ts"/);
  assert.match(out, /const u = __crewMeta\.env\.VITE_API \?\? __crewEnv\.REACT_APP_API;/);
  assert.match(out, /const k = "import\.meta";/);
  assert.equal(R.rewriteMeta("const a = 1;", "x"), "const a = 1;");
});

test("exports in the order they're written; the default export's name", () => {
  const js = `export const Small = () => null;\nexport function Card() {}\nexport { Big as Large, helper };\nexport default Card;\nexport class Panel {}`;
  assert.deepEqual(R.exportNames(js), ["Small", "Card", "Large", "helper", "default", "Panel"]);
  assert.equal(R.defaultExportName("export default function Card() {}"), "Card");
  assert.equal(R.defaultExportName("const Card = () => null;\nexport default React.memo(Card);"), "Card");
  assert.equal(R.defaultExportName("export default connect(mapState)(Card);"), "Card");
  assert.equal(R.defaultExportName("function App() {}\nexport { App as default };"), "App");
  assert.equal(R.defaultExportName("export default () => <div />;"), null);
});

// ---- sample props

test("props: from an interface, a type alias, an inline type, with unions, arrays, callbacks and nested types", () => {
  const src = `
    interface User { name: string; age: number }
    type Size = "sm" | "md";
    interface CardProps {
      title: string;            // a comment
      count: number;
      open: boolean;
      size: Size;
      variant: 'primary' | 'secondary';
      items: Item[];
      tags: Array<string>;
      user: User;
      onClose: () => void;
      onPick(id: string): void;
      when: Date;
      maybe?: string;
      children?: React.ReactNode;
      extra: ImportedType;
      anything: unknown;
    }
    export function Card({ title, children }: CardProps) { return null; }`;
  assert.deepEqual(R.sampleProps(src, "Card"), {
    title: "title", count: 1, open: false, size: "sm", variant: "primary", items: [], tags: [], user: { name: "name", age: 1 },
    onClose: { $crew: "fn" }, onPick: { $crew: "fn" }, when: { $crew: "date" }, children: "Card", extra: {},
  });
});

test("props: FC<…>, forwardRef<Ref, Props>, memo, classes, intersections, PropsWithChildren and Omit", () => {
  assert.deepEqual(R.sampleProps(`type P = { label: string };\nconst Chip: React.FC<P> = ({ label }) => null;`, "Chip"), { label: "label" });
  assert.deepEqual(R.sampleProps(`interface P { value: number }\nexport const Input = forwardRef<HTMLInputElement, P>((props, ref) => null);`, "Input"), { value: 1 });
  assert.deepEqual(R.sampleProps(`const Row = memo(function Row({ id }: { id: string }) { return null; });`, "Row"), { id: "id" });
  assert.deepEqual(R.sampleProps(`interface S {}\ninterface P { n: number }\nclass Old extends React.Component<P, S> {}`, "Old"), { n: 1 });
  assert.deepEqual(R.sampleProps(`interface A { a: string }\ntype P = A & { b: boolean };\nfunction X(p: P) {}`, "X"), { a: "a", b: false });
  assert.deepEqual(R.sampleProps(`type P = PropsWithChildren<{ a: string }>;\nfunction X({ a, children }: P) {}`, "X"), { a: "a", children: "X" });
  assert.deepEqual(R.sampleProps(`interface Base { a: string; b: string }\nfunction X(p: Omit<Base, "b">) {}`, "X"), { a: "a" });
  assert.deepEqual(R.sampleProps(`interface Base { a: string }\ninterface P extends Base { c: number[] }\nfunction X(p: P) {}`, "X"), { a: "a", c: [] });
});

test("props: an anonymous default export, plain JS names, and a type from another file", () => {
  assert.deepEqual(R.sampleProps(`export default function ({ title }: { title: string }) {}`, null, "Page"), { title: "title" });
  assert.deepEqual(R.sampleProps(`export default function Modal({ isOpen, onClose, title, children, size = "md" }) {}`, "Modal"),
    { isOpen: false, onClose: { $crew: "fn" }, children: "Modal" });
  assert.deepEqual(R.sampleProps(`import { Props } from "./types";\nexport function Box({ onToggle }: Props) {}`, "Box"), { onToggle: { $crew: "fn" } });
  assert.deepEqual(R.sampleProps(`export function Nope() {}`, "Missing"), {});
  // A tree's own "children" is its type's value, not the component's name.
  assert.deepEqual(R.sampleProps(`interface Node { id: string; children: Node[] }\nfunction Tree({ root }: { root: Node }) {}`, "Tree"), { root: { id: "id", children: [] } });
});

// ---- files, packages and versions

test("files: kinds, extensions, Sucrase's transforms, package names and the addresses to try", () => {
  assert.equal(R.kindOf("https://r/x/A.tsx"), "script");
  assert.equal(R.kindOf("https://r/x/a.module.css"), "css");
  assert.equal(R.kindOf("https://r/x/a.scss"), "style");
  assert.equal(R.kindOf("https://r/x/a.json"), "json");
  assert.equal(R.kindOf("https://r/x/logo.svg"), "asset");
  assert.equal(R.kindOf("https://r/x/logo.svg", "raw"), "text");
  assert.equal(R.kindOf("https://r/x/q.graphql"), "text");
  assert.deepEqual(R.transformsFor("a.ts"), ["typescript"]);
  assert.deepEqual(R.transformsFor("a.tsx"), ["typescript", "jsx"]);
  assert.deepEqual(R.transformsFor("a.js"), ["jsx"]);
  assert.equal(R.packageName("@mui/material/Button"), "@mui/material");
  assert.equal(R.packageName("lodash/fp?x"), "lodash");
  assert.deepEqual(R.candidates("https://r/src/Button").slice(0, 3), ["https://r/src/Button.tsx", "https://r/src/Button.ts", "https://r/src/Button.jsx"]);
  assert.ok(R.candidates("https://r/src/ui").includes("https://r/src/ui/index.tsx"));
  assert.deepEqual(R.candidates("https://r/src/a.js"), ["https://r/src/a.js", "https://r/src/a.ts", "https://r/src/a.tsx"]);
  assert.deepEqual(R.candidates("https://r/src/a.css"), ["https://r/src/a.css"]);
  assert.equal(R.candidates("https://r/src/Button.styles")[0], "https://r/src/Button.styles.tsx");
});

test("tsconfig's JSON: comments and trailing commas", () => {
  assert.deepEqual(R.parseJsonc(`{\n  // paths\n  "a": "http://x", /* b */ "c": [1, 2,],\n}`), { a: "http://x", c: [1, 2] });
  assert.equal(R.parseJsonc("{ nope"), null);
});

test("versions as esm.sh takes them", () => {
  assert.equal(R.pinVersion("^18.2.0"), "^18.2.0");
  assert.equal(R.pinVersion("~5.1"), "~5.1");
  assert.equal(R.pinVersion("18.x"), "18.x");
  assert.equal(R.pinVersion("v1.2.3"), "1.2.3");
  assert.equal(R.pinVersion("^17.0.0 || ^18.0.0"), "^18.0.0");
  assert.equal(R.pinVersion(">=16.8.0 <19"), "^16.8.0");
  assert.equal(R.pinVersion("npm:@scope/other@^2.1.0"), "^2.1.0");
  for (const none of ["", "*", "latest", "workspace:*", "file:../ui", "github:me/repo", "git+https://x/y.git", "me/repo"]) assert.equal(R.pinVersion(none), "", none);
  assert.equal(R.versionOf("react", {}), "19");
  assert.equal(R.versionOf("react-dom", { react: "^18.2.0" }), "^18.2.0");
  assert.equal(R.versionOf("axios", {}), "");
});

test("the import map: React and react-dom one copy, packages pinned, a family shares its member", () => {
  const deps = { react: "^18.2.0", "react-dom": "^18.2.0", "react-router-dom": "^6.22.0", "react-router": "^6.22.0", axios: "1.6.0" };
  const map = R.packageMap(new Set(["react", "react-dom", "react-router-dom", "react-router", "axios"]), deps);
  assert.equal(map.react, "https://esm.sh/react@^18.2.0&dev");
  assert.equal(map["react/"], "https://esm.sh/react@^18.2.0&dev/");
  assert.equal(map["react-dom"], "https://esm.sh/react-dom@^18.2.0&external=react&dev");
  assert.equal(map["react-router-dom"], "https://esm.sh/react-router-dom@^6.22.0&external=react,react-dom,react-router&dev");
  assert.equal(map["react-router"], "https://esm.sh/react-router@^6.22.0&external=react,react-dom&dev");
  assert.equal(map.axios, "https://esm.sh/axios@1.6.0&external=react,react-dom&dev");
  assert.equal(R.esmFile("bootstrap/dist/css/bootstrap.css", { bootstrap: "^5.3.0" }), "https://esm.sh/bootstrap@^5.3.0/dist/css/bootstrap.css");
  assert.equal(R.esmUrl("x", "", ["react"], "sub/path"), "https://esm.sh/x@latest&external=react&dev/sub/path");
});

// ---- styles and assets

test("stylesheets: url() and @import made absolute; CSS modules export their class names", () => {
  const css = `@import "./base.css";\n.card{background:url(img/bg.png)}\n.card-title{mask:url('data:image/png;base64,x')}\n.a{b:url(https://cdn/x.png)}`;
  const out = R.cssAbsolute(css, "https://repo.crew/src/Card.module.css");
  assert.match(out, /@import "https:\/\/repo\.crew\/src\/base\.css"/);
  assert.match(out, /url\(https:\/\/repo\.crew\/src\/img\/bg\.png\)/);
  assert.match(out, /url\('data:image\/png;base64,x'\)/);
  assert.match(out, /url\(https:\/\/cdn\/x\.png\)/);
  assert.deepEqual(R.cssClasses(css), ["card", "card-title", "a"]);
  const mod = R.styleModule(".card-title{color:red}\n.default{x:y}", { module: true, path: "src/a.module.css" });
  assert.match(mod, /document\.head\.appendChild/);
  assert.match(mod, /"cardTitle":"card-title"/);
  assert.match(mod, /export const cardTitle = "card-title";/);
  assert.doesNotMatch(mod, /export const default/);
  assert.match(R.assetModule("https://repo.crew/logo.svg", { svgComponent: "named" }), /export const ReactComponent = function SvgFile/);
  assert.equal(R.assetModule("https://repo.crew/a.png"), 'export default "https://repo.crew/a.png";');
});

// ---- the project and its graph

const memoryRepo = (files) => {
  const loads = [];
  const load = async (url) => {
    loads.push(url);
    const p = url.replace(/^https:\/\/repo\.crew\//, "");
    return Object.prototype.hasOwnProperty.call(files, p) ? files[p] : null;
  };
  return { load, loads };
};

test("the project: nearest package.json walking up, tsconfig paths (with extends) and baseUrl", async () => {
  const { load } = memoryRepo({
    "web/package.json": JSON.stringify({ dependencies: { react: "^18.2.0" } }),
    "web/tsconfig.json": `{ "files": [], "references": [{ "path": "./tsconfig.app.json" }] }`,
    "web/tsconfig.app.json": `{ "extends": "./tsconfig.base", "compilerOptions": { "paths": { "@/*": ["./src/*"], "@ui": ["./src/ui/index.ts"] } } }`,
    "web/tsconfig.base.json": `{ "compilerOptions": { "baseUrl": "." } }`,
  });
  const p = await R.findProject("https://repo.crew/web/src/components/", load);
  assert.equal(p.root, "https://repo.crew/web/");
  assert.equal(p.deps.react, "^18.2.0");
  assert.equal(p.baseUrl, "https://repo.crew/web/");
  assert.deepEqual(R.aliasTargets("@/components/Button", p), ["https://repo.crew/web/src/components/Button"]);
  assert.deepEqual(R.aliasTargets("@ui", p), ["https://repo.crew/web/src/ui/index.ts"]);
  const bare = await R.findProject("https://repo.crew/x/", memoryRepo({}).load);
  assert.equal(bare.root, "https://repo.crew/");
  assert.deepEqual(R.aliasTargets("@/x", bare), ["https://repo.crew/src/x"]);
});

test("the graph: local files compiled and keyed by address, CSS, JSON and images as modules, packages for esm.sh", async () => {
  const files = {
    "package.json": JSON.stringify({ dependencies: { react: "^18.2.0", "react-dom": "^18.2.0", "react-router-dom": "^6.22.0", "@tanstack/react-query": "^5.0.0", bootstrap: "5.3.0" } }),
    "src/Button.tsx": `import s from "./Button.module.css";\nexport function Button({ label }: { label: string }) { return <button className={s.btn}>{label}</button>; }`,
    "src/Button.module.css": ".btn{color:red}",
    "src/data.json": `{"a":1}`,
    "src/logo.svg": "<svg/>",
    "src/hooks/index.ts": `import { useQuery } from "@tanstack/react-query";\nexport const useThing = () => useQuery({ queryKey: ["x"], queryFn: () => fetch("/api/x").then((r) => r.json()) });`,
  };
  const entry = `import { Link } from "react-router-dom";\nimport { Button } from "./Button";\nimport data from "./data.json";\nimport logo from "./logo.svg";\nimport { useThing } from "./hooks";\nimport "bootstrap/dist/css/bootstrap.css";\nimport Gone from "./Gone";\n\ninterface Props { title: string }\nexport default function Page({ title }: Props) { const q = useThing(); return <div><img src={logo} /><Link to="/">{title}</Link><Button label={String(data.a)} /><Gone /></div>; }`;
  const { load, loads } = memoryRepo(files);
  const project = await R.findProject("https://repo.crew/src/", load);
  const graph = await R.buildGraph({ entryUrl: "https://repo.crew/src/Page.tsx", entryText: entry, load, compile, project });
  const keys = [...graph.modules.keys()];
  for (const k of ["https://repo.crew/src/Page.tsx", "https://repo.crew/src/Button.tsx", "https://repo.crew/src/Button.module.css",
    "https://repo.crew/src/data.json", "https://repo.crew/src/logo.svg", "https://repo.crew/src/hooks/index.ts"]) assert.ok(keys.includes(k), k);
  assert.ok(!loads.includes("https://repo.crew/src/Page.tsx"), "the entry's text is the one given (unsaved edits)");
  const page = graph.modules.get(graph.entryKey).code;
  assert.match(page, /from "https:\/\/repo\.crew\/src\/Button\.tsx"/);
  assert.match(page, /from "https:\/\/repo\.crew\/src\/hooks\/index\.ts"/);
  assert.match(page, /from "react-router-dom"/);
  const gone = "crew:missing/1?spec=.%2FGone&from=src%2FPage.tsx";
  assert.ok(page.includes(`from "${gone}"`));
  assert.match(graph.modules.get(gone).code, /Can't find \\"\.\/Gone\\" \(imported by src\/Page\.tsx\)/);
  assert.match(graph.modules.get("https://repo.crew/src/data.json").code, /export default \{"a":1\};/);
  assert.deepEqual([...graph.packages].sort(), ["@tanstack/react-query", "bootstrap", "react", "react-dom", "react-router-dom"]);
  assert.equal(graph.modules.get(graph.entryKey).exports.join(), "default");

  const p = R.plan(graph);
  assert.deepEqual(p.providers, [{ kind: "query", from: "@tanstack/react-query" }, { kind: "router", from: "react-router-dom" }]);
  assert.deepEqual(p.props.default, { title: "title" });
  assert.equal(p.component, "Page");
  assert.equal(p.imports.react, "https://esm.sh/react@^18.2.0&dev");
  assert.match(p.imports["bootstrap/dist/css/bootstrap.css"], /^data:text\/javascript/);
  assert.match(decodeURIComponent(p.imports["bootstrap/dist/css/bootstrap.css"]), /https:\/\/esm\.sh\/bootstrap@5\.3\.0\/dist\/css\/bootstrap\.css/);
  assert.match(p.imports["https://repo.crew/src/Button.tsx"], /^data:text\/javascript;charset=utf-8,/);
  assert.equal(p.base, "https://repo.crew/src/");
  assert.equal(JSON.parse(p.mapKey)[p.entryKey], undefined, "the entry isn't part of the map's key: an edit to it alone swaps");
  assert.equal(p.imports[p.entryKey], p.entry, "other modules importing the entry find it");
});

test("the graph: a syntax error becomes a module that says where; an edit that adds no import keeps the map", async () => {
  const { load } = memoryRepo({ "package.json": "{}", "src/B.tsx": "export const B = () => <b>b</b>;" });
  const project = await R.findProject("https://repo.crew/src/", load);
  const build = (text) => R.buildGraph({ entryUrl: "https://repo.crew/src/A.tsx", entryText: text, load, compile, project }).then(R.plan);
  const one = await build(`import { B } from "./B";\nexport const A = () => <B />;`);
  const two = await build(`import { B } from "./B";\nexport const A = () => <div><B /></div>;`);
  const three = await build(`import { B } from "./B";\nimport { useState } from "react";\nexport const A = () => <B />;`);
  assert.equal(one.mapKey, two.mapKey);
  assert.notEqual(one.entry, two.entry);
  assert.equal(one.mapKey, three.mapKey, "react is always in the map");
  const broken = await R.buildGraph({ entryUrl: "https://repo.crew/src/A.tsx", entryText: "export const A = () => <div>;", load, compile, project });
  assert.match(broken.modules.get(broken.entryKey).code, /throw new Error\("Error transforming src\/A\.tsx: /);
  assert.equal(broken.problems.length, 1);
});

test("providers: from the packages the graph imports, not again when the file makes its own", () => {
  const P = (list, src) => R.detectProviders(new Set(list), src).map((p) => `${p.kind}:${p.from}`);
  assert.deepEqual(P(["react", "@mui/material", "@tanstack/react-query", "react-router"], ""), ["mui:@mui/material", "query:@tanstack/react-query", "router:react-router"]);
  assert.deepEqual(P(["react-router-dom", "react-router"], ""), ["router:react-router-dom"]);
  assert.deepEqual(P(["react-router-dom"], "return <BrowserRouter><App /></BrowserRouter>"), []);
  assert.deepEqual(P(["react-router-dom"], "const router = createBrowserRouter(routes)"), []);
  assert.deepEqual(P(["react-query"], "<QueryClientProvider client={c}>"), []);
  assert.deepEqual(P(["@mui/material"], "<ThemeProvider theme={t}>"), []);
  assert.deepEqual(P(["react"], ""), []);
});

// ---- the frame

test("API calls answer an empty list or object", () => {
  assert.equal(R.emptyAnswer("GET", "/api/users"), "[]");
  assert.equal(R.emptyAnswer("GET", "https://api.x.com/v1/todos?page=2"), "[]");
  assert.equal(R.emptyAnswer("GET", "/api/search"), "[]");
  assert.equal(R.emptyAnswer("GET", "/api/users/42"), "{}");
  assert.equal(R.emptyAnswer("GET", "/api/me"), "{}");
  assert.equal(R.emptyAnswer("GET", "/api/status"), "{}");
  assert.equal(R.emptyAnswer("POST", "/api/users"), "{}");
});

test("storage in the sandbox: localStorage, sessionStorage and cookies work in memory where the browser refuses them", () => {
  const doc = {};
  Object.defineProperty(doc, "cookie", { configurable: true, get() { throw new Error("sandboxed"); }, set() { throw new Error("sandboxed"); } });
  const win = { document: doc };
  for (const name of ["localStorage", "sessionStorage"])
    Object.defineProperty(win, name, { configurable: true, get() { throw new Error("The document is sandboxed and lacks the 'allow-same-origin' flag"); } });
  R.installStorage(win);
  win.localStorage.setItem("lang", "ar");
  assert.equal(win.localStorage.getItem("lang"), "ar");
  assert.equal(win.localStorage.length, 1);
  assert.equal(win.sessionStorage.getItem("lang"), null); // each its own
  win.localStorage.removeItem("lang");
  assert.equal(win.localStorage.getItem("lang"), null);
  doc.cookie = "token=abc; path=/";
  doc.cookie = "theme=dark";
  assert.equal(doc.cookie, "token=abc; theme=dark");
  doc.cookie = "token=; max-age=0";
  assert.equal(doc.cookie, "theme=dark");
});

test("storage that works is left alone", () => {
  const real = { getItem: () => "real" };
  const win = { localStorage: real, sessionStorage: real, document: { cookie: "a=1" } };
  R.installStorage(win);
  assert.equal(win.localStorage, real);
  assert.equal(win.document.cookie, "a=1");
});

test("the frame installs the storage before anything else runs", () => {
  const html = R.frameHtml({ imports: {}, entry: "", providers: [] }, {});
  assert.ok(html.indexOf("installStorage") < html.indexOf("installStubs"));
});

test("the stubs: fetch and XHR answer empty without the network, sockets never connect, each call is told", async () => {
  const calls = [];
  const real = [];
  const clicks = [];
  const win = { fetch: async (u) => { real.push(u); return "real"; }, Response, navigator: {}, addEventListener: (type, fn) => { if (type === "click") clicks.push(fn); } };
  R.installStubs(win, R.emptyAnswer, (m, u) => calls.push(`${m} ${u}`));
  const r = await win.fetch("https://api.prod.example/users", { method: "get" });
  assert.deepEqual(await r.json(), []);
  assert.equal(r.status, 200);
  assert.deepEqual(await (await win.fetch(new Request("https://api.prod.example/users/1", { method: "PUT" }))).json(), {});
  assert.equal(await win.fetch("blob:null/123"), "real");
  assert.deepEqual(real, ["blob:null/123"]);

  const x = new win.XMLHttpRequest();
  const events = [];
  x.onreadystatechange = () => events.push(`rs${x.readyState}`);
  x.addEventListener("load", () => events.push("load"));
  x.onloadend = () => events.push("loadend");
  x.responseType = "json";
  x.open("GET", "/api/items");
  x.setRequestHeader("Authorization", "secret");
  x.send();
  await new Promise((res) => setTimeout(res, 5));
  assert.deepEqual(events, ["rs1", "rs4", "load", "loadend"]);
  assert.deepEqual(x.response, []);
  assert.equal(x.status, 200);
  assert.equal(x.getResponseHeader("Content-Type"), "application/json");

  const ws = new win.WebSocket("wss://live.example/socket");
  assert.equal(ws.readyState, 0);
  ws.send("x");
  ws.close();
  assert.equal(ws.readyState, 3);
  assert.equal(win.navigator.sendBeacon("/track"), true);
  assert.equal(clicks.length, 1, "link clicks are watched");
  const click = (href, handled) => { let held = false; clicks[0]({ defaultPrevented: handled, target: { closest: () => ({ getAttribute: () => href }) }, preventDefault() { held = true; } }); return held; };
  assert.equal(click("https://example.com/away", false), true);
  assert.equal(click("/about", false), true);
  assert.equal(click("#section", false), false);
  assert.equal(click("/routed", true), false, "a router's Link handles its own");
  assert.deepEqual(calls, ["GET https://api.prod.example/users", "PUT https://api.prod.example/users/1", "GET /api/items",
    "SOCKET wss://live.example/socket", "BEACON /track"]);
});

test("what to draw: the default export, a Storybook file's component, else the first capitalised export", () => {
  const isComp = (v) => typeof v === "function" || (!!v && typeof v === "object" && typeof v.$$typeof === "symbol");
  const A = () => null, B = () => null, memo = { $$typeof: Symbol.for("react.memo") };
  assert.equal(R.pickComponent({ default: A, B }, ["B", "default"], isComp).component, A);
  assert.equal(R.pickComponent({ helper: () => 1, B, A }, ["helper", "B", "A"], isComp).name, "B");
  assert.equal(R.pickComponent({ Z: memo }, ["Z"], isComp).component, memo);
  assert.equal(R.pickComponent({ default: function useThing() {}, A }, ["default", "A"], isComp).name, "A");
  assert.equal(R.pickComponent({ helper: () => 1, CONSTANT: 3 }, ["helper", "CONSTANT"], isComp), null);
  const story = R.pickComponent({ default: { title: "Button", component: B, args: { size: "md" } }, Primary: { args: { label: "Go" } } }, ["default", "Primary"], isComp);
  assert.equal(story.component, B);
  assert.deepEqual(story.args, { size: "md", label: "Go" });
});

test("the frame's page: stubs before the import map, one shared script, nothing that closes a <script> early", () => {
  const html = R.frameHtml({
    imports: { react: "https://esm.sh/react@18&dev", "https://repo.crew/x.tsx": R.dataUrl("export default '</script>'") },
    entry: R.dataUrl("export default 1"), order: ["default"], props: { default: { t: "</script><b>" } }, providers: [], base: "https://repo.crew/src/", component: "X",
  }, { dark: true, page: "#1e1e1e", text: "#eee" });
  const stubs = html.indexOf("installStubs"), map = html.indexOf('type="importmap"'), main = html.indexOf("frameMain");
  assert.ok(stubs > 0 && stubs < map && map < main, "stubs, then the map, then the script");
  assert.equal(html.match(/<\/script>/g).length, 3);
  assert.match(html, /<base href="https:\/\/repo\.crew\/src\/">/);
  assert.match(html, /background:#1e1e1e;color:#eee/);
  assert.match(html, /color-scheme:dark/);
  // Every inline script parses.
  for (const [, body] of html.matchAll(/<script>([\s\S]*?)<\/script>/g)) assert.doesNotThrow(() => new vm.Script(body), body.slice(0, 60));
  const map2 = JSON.parse(/<script type="importmap">([\s\S]*?)<\/script>/.exec(html)[1]);
  assert.equal(map2.imports.react, "https://esm.sh/react@18&dev");
  assert.match(R.frameHtml({ imports: {}, entry: "", order: [], props: {}, providers: [] }, { dark: true, page: "red;}</style><script>" }), /background:#1a1a1a/);
});

test("errors for people: the missing import or provider, the file and line, short addresses", () => {
  const ctx = { top: "https://repo.crew/" };
  assert.deepEqual(R.explain({ message: "Error transforming src/A.tsx: Unexpected token (3:14)" }, ctx),
    { title: "src/A.tsx doesn't compile", detail: "Unexpected token", where: "src/A.tsx, line 3" });
  assert.equal(R.explain({ message: `Can't find "./Gone" (imported by src/Page.tsx)` }, ctx).title, `Can't find "./Gone"`);
  assert.deepEqual(R.explain({ message: "The requested module 'crew:missing/1?spec=.%2FMissing&from=src%2FBroken.tsx' does not provide an export named 'Thing'" }, ctx),
    { title: `Can't find "./Missing"`, detail: "Imported by src/Broken.tsx: no such file, with or without .tsx, .ts, .jsx or .js, nor an index file in that folder.", where: "" });
  assert.equal(R.explain({ message: "The requested module 'https://repo.crew/src/Button.tsx' does not provide an export named 'Buton'" }, ctx).title,
    `"Buton" isn't exported by src/Button.tsx`);
  assert.equal(R.explain({ message: "Failed to fetch dynamically imported module: https://esm.sh/@mui/material@^5.0.0&external=react,react-dom&dev" }, ctx).title,
    "Couldn't load @mui/material");
  assert.equal(R.explain({ message: "useNavigate() may be used only in the context of a <Router> component." }, ctx).title, "It needs a router");
  assert.equal(R.explain({ message: "No QueryClient set, use QueryClientProvider to set one" }, ctx).title, "It needs a QueryClientProvider");
  assert.equal(R.explain({ message: "could not find react-redux context value; please ensure the component is wrapped in a <Provider>" }, ctx).title, "It needs a Redux store");
  const thrown = R.explain({ message: "Cannot read properties of undefined (reading 'map')\n    at x", stack: "TypeError: …\n    at List (https://repo.crew/src/List.tsx:14:22)" }, { ...ctx, component: "List" });
  assert.deepEqual(thrown, { title: "List threw an error", detail: "Cannot read properties of undefined (reading 'map')", where: "src/List.tsx, line 14" });
  assert.equal(R.shorten("in data:text/javascript;charset=utf-8,abc%20d and https://repo.crew/src/A.tsx", "https://repo.crew/"), "in a module and src/A.tsx");
});
