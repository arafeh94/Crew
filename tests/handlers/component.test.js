// The component viewer (React component): its page's helpers and its server's parts without Vite.
const test = require("node:test");
const assert = require("node:assert/strict");
const path = require("node:path");

const DIR = path.join(__dirname, "..", "..", "src", "Crew.App", "HandlerGallery", "component");
const C = require(path.join(DIR, "component.js"));
const lib = import(require("node:url").pathToFileURL(path.join(DIR, "server-lib.mjs")));

const SOURCE = `import x from 'y';
function Other() { return null; }
export function Form({ a }) {
  useEffect(() => {
    if (!a) return;
  }, []);
  if (!a || !b) return null;
  return <div />;
}
function Fields() {
  return null;
}`;

test("where a component returns nothing: its own lines, not an effect's or another component's", () => {
  assert.deepEqual(C.nothingAt(SOURCE, "Form"), [{ line: 7, text: "if (!a || !b) return null;" }]);
  assert.deepEqual(C.nothingAt("export default () => {\n  return null;\n}", "default"), [{ line: 2, text: "return null;" }]);
  assert.deepEqual(C.nothingAt("export function A() { return <p/>; }", "A"), []);
});

test("a message says what happened, and points into the repository's file", () => {
  const info = { component: "Form", file: "src/Form.tsx", prefix: "web/", root: "C:/repo/web", source: SOURCE };
  const empty = C.explain({ kind: "empty" }, info);
  assert.equal(empty.title, "Form drew nothing");
  assert.deepEqual(empty.at, { path: "web/src/Form.tsx", line: 7 });
  assert.match(empty.error, /return null/);
  const thrown = C.explain({ kind: "error", message: "x is not a function", at: { file: "src/rows.ts", line: 3 } }, info);
  assert.deepEqual(thrown.at, { path: "web/src/rows.ts", line: 3 });
  assert.deepEqual(C.explain({ kind: "error", message: "m", at: { path: "C:\\repo\\web\\src\\Form.tsx?t=1", line: 9 } }, info).at, { path: "web/src/Form.tsx", line: 9 });
  const example = C.explain({ kind: "error", message: "m", at: { file: "src/Form.tsx.example.tsx", line: 3, example: true } }, info);
  assert.equal(example.title, "The example has a mistake");
  assert.equal(example.at, null, "the example isn't a file of the repository");
  assert.equal(C.explain({ kind: "error", message: "m", at: { path: "D:/elsewhere/a.js", line: 1 } }, info).at, null);
});

test("the states menu ticks the picked state", () => {
  const items = C.menu(["Filled in", "Sent"], "Sent");
  assert.deepEqual(items.filter((i) => i.on).map((i) => i.label), ["Sent"]);
  assert.deepEqual(items.slice(-2).map((i) => i.id), ["new", "edit"]);
  assert.equal(C.pageUrl("http://127.0.0.1:1", "src/A b.tsx", "Filled in", "dark"), "http://127.0.0.1:1/__crew/page?file=src%2FA+b.tsx&state=Filled+in&theme=dark");
});

test("the app's style sheets come from its entry and its App", async () => {
  const { stylesOf, entryOf } = await lib;
  const files = {
    "index.html": `<html><body><script src="https://a.b/c.js"></script><script type="module" src="/src/main.tsx"></script></body></html>`,
    "src/main.tsx": `import './index.css';\nimport 'katex/dist/katex.min.css';\nimport App from './App';`,
    "src/App.tsx": `import "@/theme/app.css";\nimport './gone.css';`, "src/index.css": "", "src/theme/app.css": "",
  };
  const read = (p) => files[path.relative("/r", p).replaceAll("\\", "/")] ?? null;
  assert.equal(entryOf("/r", read), "src/main.tsx");
  assert.deepEqual(stylesOf("/r", read), ["src/index.css", "@id/katex/dist/katex.min.css", "src/theme/app.css"]);
  assert.deepEqual(stylesOf("/none", () => null), []);
});

test("the page is the app's own, without its scripts", async () => {
  const { pageOf } = await lib;
  const html = pageOf(`<!doctype html><html data-theme="light"><head><link rel="stylesheet" href="https://fonts/x"><script src="https://analytics/a.js"></script></head><body><div id="root"></div><script type="module" src="/src/main.tsx"></script></body></html>`, `src/a"b.tsx`, "dark");
  assert.doesNotMatch(html, /main\.tsx|analytics/);
  assert.match(html, /https:\/\/fonts\/x/);
  assert.match(html, /entry\.js\?file=src%2Fa%22b\.tsx/);
  assert.match(html, /"data-theme","dark"/);
  assert.equal(html.match(/id="root"/g).length, 1);
  assert.match(pageOf(null, "a.tsx"), /<div id="root"><\/div><script type="module"/);
});
