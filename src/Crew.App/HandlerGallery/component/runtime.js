// Runs in the component's page (served by server.mjs through the project's Vite, so React is the project's own): draws
// one state of the example and tells the viewer around it (index.html) what came of it. An example is a module:
//
//   export const wrap = (state) => <Providers>{state}</Providers>;       what the app puts around every component
//   export const states = { "Filled in": () => <Form … />, … };          each a component that draws one state
//   export const responses = { "GET /api/courses": [ … ] };              what fetch answers (its backend is never asked)
//
// Out, to the viewer: {type: "crew-preview", kind}: states {names, state} · drawn · empty · error {message, at}
// In: {type: "crew-preview:state", name}
import { Component, createElement } from "react";
import { createRoot } from "react-dom/client";

const query = new URLSearchParams(location.search);
const post = (m) => { if (parent !== window) parent.postMessage({ type: "crew-preview", ...m }, "*"); };
const realFetch = window.fetch.bind(window);
let responses = {};
let said = "";
let failed = false;

/** A served file, or Vite's own request: goes through. Anything else is the app asking its backend. */
const isFile = (url) => url.origin === location.origin && (url.pathname === "/" || url.pathname.startsWith("/@") || /\.\w+$/.test(url.pathname));

window.fetch = async (input, init) => {
  const url = new URL(typeof input === "string" || input instanceof URL ? input : input.url, location.href);
  const method = (init?.method ?? (input instanceof Request ? input.method : "GET")).toUpperCase();
  if (url.protocol === "data:" || url.protocol === "blob:" || (method === "GET" && isFile(url))) return realFetch(input, init);
  for (const [key, value] of Object.entries(responses)) {
    const [, verb, path] = /^(?:([A-Z]+)\s+)?(.*)$/.exec(key);
    if ((verb && verb !== method) || !path || !(url.pathname + url.search).includes(path)) continue;
    const body = typeof value === "function" ? await value({ method, url }) : value;
    return body instanceof Response ? body : new Response(JSON.stringify(body), { status: 200, headers: { "Content-Type": "application/json" } });
  }
  console.info(`Crew preview: ${method} ${url.pathname} has no answer in the example`);
  return new Response("null", { status: 503, statusText: "Preview", headers: { "Content-Type": "application/json" } });
};

function tell(m) {
  const key = JSON.stringify(m);
  if (key === said) return;
  said = key;
  post(m);
}

/** Where an error came from: its stack's first line in the project's own code. */
async function placeOf(stack) {
  for (const [, url, line, column] of String(stack ?? "").matchAll(/(https?:\/\/[^\s()]+?):(\d+):(\d+)/g)) {
    if (!url.startsWith(location.origin) || /\/(?:node_modules|@vite|@react-refresh|@id|__crew)\b|\/deps\/|\/cache\//.test(url)) continue;
    try {
      const at = await (await realFetch(`/__crew/where?${new URLSearchParams({ url, line, column })}`)).json();
      if (at) return at;
    } catch { /* the server is restarting */ }
  }
  return null;
}

async function fail(error, at) {
  failed = true;
  // The first line that says something: a bundler starts with "Transform failed with 1 error:" and a code frame's edge.
  const lines = String(error?.message ?? error).replace(/\u001b\[[\d;]*m/g, "").split("\n").map((l) => l.trim()).filter(Boolean);
  const message = (lines.find((l) => !/^(?:Transform|Build) failed\b.*:$/.test(l) && /[a-z]{3}/i.test(l)) ?? lines[0] ?? "").slice(0, 500);
  tell({ kind: "error", message, at: at ?? await placeOf(error?.stack) });
}

class Boundary extends Component {
  state = { error: null };
  static getDerivedStateFromError(error) { return { error }; }
  componentDidCatch(error) { fail(error); }
  render() { return this.state.error ? null : this.props.children; }
}

/** Something to see: text, a picture or a control, or a box with a colour or an edge of its own. */
function seen(el) {
  const r = el.getBoundingClientRect();
  if (r.width < 1 || r.height < 1) return false;
  const css = getComputedStyle(el);
  if (css.visibility === "hidden") return false;
  if (/^(?:IMG|SVG|CANVAS|VIDEO|INPUT|TEXTAREA|SELECT|BUTTON|IFRAME)$/i.test(el.tagName)) return true;
  if ([...el.childNodes].some((n) => n.nodeType === 3 && n.data.trim())) return true;
  return css.backgroundImage !== "none" || !/^(?:transparent|rgba\(.*, 0\))$/.test(css.backgroundColor)
    || ["Top", "Right", "Bottom", "Left"].some((side) => css[`border${side}Style`] !== "none" && parseFloat(css[`border${side}Width`]) > 0);
}

/** Whether the state drew anything: inside its mark (not the wrap around it), or beside the page (a dialog's portal). */
function drew() {
  const mark = document.querySelector("[data-crew-state]");
  const outside = [...document.body.children].filter((e) => e.id !== "root" && !/^(?:SCRIPT|STYLE|LINK)$/.test(e.tagName));
  return [...(mark?.querySelectorAll("*") ?? []), ...outside, ...outside.flatMap((e) => [...e.querySelectorAll("*")])].some(seen);
}

let since = Date.now(), timer = 0;
function check() {
  clearTimeout(timer);
  timer = setTimeout(() => {
    if (failed) return;
    if (drew()) tell({ kind: "drawn" });
    else if (Date.now() - since > 1500) tell({ kind: "empty" }); // lazy parts had their time
    else check();
  }, 80);
}

export async function start(load) {
  // Vite's own words for a file that doesn't compile (the import's error only says it failed).
  let compile = null;
  import.meta.hot?.on("vite:error", ({ err }) => {
    compile = err;
    fail(err.message.replace(/^.*?\[plugin:[^\]]*\]\s*/, ""), err.loc ? { path: err.loc.file ?? err.id, line: err.loc.line } : err.id ? { path: err.id, line: 1 } : null);
  });
  import.meta.hot?.on("vite:afterUpdate", () => {
    if (failed) location.reload(); // it was broken, and an edit came: from the start
    else { since = Date.now(); check(); }
  });
  // A link leads out of the preview: the click counts, the page stays.
  document.addEventListener("click", (e) => { if (e.target instanceof Element && e.target.closest("a[href]")) e.preventDefault(); });
  // Crew's keys (Ctrl+S, Ctrl+W…) pressed here belong to Crew.
  addEventListener("keydown", (e) => {
    if (!e.defaultPrevented && (e.ctrlKey || e.altKey) && !/^(?:Control|Alt|Shift|Meta|AltGraph)$/.test(e.key))
      post({ kind: "key", key: e.key, code: e.code, ctrlKey: e.ctrlKey, shiftKey: e.shiftKey, altKey: e.altKey });
  });

  let example;
  try { example = await load(); }
  catch (e) {
    await new Promise((r) => setTimeout(r, 600)); // Vite's error comes on its socket
    if (!compile) fail(e);
    return;
  }
  const states = example.states ?? {};
  const names = Object.keys(states).filter((n) => typeof states[n] === "function");
  if (!names.length) { fail("The example has no states."); return; }
  responses = example.responses ?? {};
  const wrap = typeof example.wrap === "function" ? example.wrap : (x) => x;

  let host = document.getElementById("root");
  let root = createRoot(host);
  function show(name) {
    const state = names.includes(name) ? name : names[0];
    failed = false;
    said = "";
    since = Date.now();
    post({ kind: "states", names, state });
    root.render(createElement(Boundary, { key: state },
      createElement(() => wrap(createElement("div", { "data-crew-state": state, style: { display: "contents" } }, createElement(states[state]))))));
    check();
  }
  addEventListener("message", (e) => {
    if (e.source === parent && e.data?.type === "crew-preview:state" && typeof e.data.name === "string") show(e.data.name);
  });
  addEventListener("unhandledrejection", (e) => { if (!drew()) fail(e.reason); });
  new MutationObserver(check).observe(document.body, { childList: true, subtree: true, attributes: true, characterData: true });
  show(query.get("state"));
}
