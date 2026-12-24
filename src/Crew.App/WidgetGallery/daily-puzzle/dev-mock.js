// Preview helper: only runs when the page is opened outside Crew (no window.crew). Crew ignores it.
// ?light for the light theme, ?empty for a first run, ?offline for a Jira that fails.
(() => {
  if (window.crew) return;
  const q = new URLSearchParams(location.search);
  const vars = q.has("light")
    ? { strip: "#E9EBEF", page: "#F5F6F8", card: "#FFFFFF", card2: "#F2F4F7", border: "#DDE1E7", text1: "#1B2230", text2: "#4C5566", text3: "#7B8494", accent: "#C2410C", "accent-text": "#C2410C", "on-accent": "#FFFFFF", success: "#1E8E57", warning: "#A86A00", critical: "#C92A2A", info: "#2563EB", review: "#7C4DDB" }
    : { strip: "#141414", page: "#1A1A1A", card: "#222222", card2: "#2B2B2B", border: "#343434", text1: "#EDEDED", text2: "#A3A3A3", text3: "#6E6E6E", accent: "#C2410C", "accent-text": "#FF9A66", "on-accent": "#FFFFFF", success: "#3CC47C", warning: "#E8B931", critical: "#F05252", info: "#5EA2FF", review: "#A78BFA" };
  for (const [k, v] of Object.entries(vars)) document.documentElement.style.setProperty("--crew-" + k, v);
  const day = n => { const d = new Date(Date.now() - n * 864e5); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`; };
  const store = {}, props = {}, handlers = {};
  const player = (id, name, rows) => { props["dailypuzzle.p." + id] = { v: 1, id, name, days: { [day(0)]: rows } }; };
  if (!q.has("empty")) {
    player("a", "Lina", "00100.10200.02220.22222"); player("b", "Rami", "01000.00120.10220.02222.22222"); player("c", "Dana", "10010.02020");
    Object.defineProperty(store, "games", { configurable: true, get() { const G = window.PuzzleGame, g = {}; for (let i = 1; i < 6; i++) if (i !== 4) g[day(i)] = { g: ["crane", "moist", G.answerFor(day(i))] }; return g; }, set(v) { Object.defineProperty(store, "games", { value: v, writable: true }); } });
  }
  const calls = window.mockCalls = [];
  window.mockProps = props;
  window.crew = {
    storage: { get: async k => store[k] ?? null, set: async (k, v) => { store[k] = JSON.parse(JSON.stringify(v)); } },
    context: async () => ({ user: { accountId: "me", name: "Sam" }, team: [{ accountId: "a", name: "Lina" }, { accountId: "d", name: "Nour" }] }),
    jira: async (method, path, body) => {
      calls.push([method, path]); await new Promise(r => setTimeout(r, 60));
      if (q.has("offline")) return { status: 503, body: null };
      const key = decodeURIComponent(path.split("/properties/")[1] || "");
      if (method === "PUT") { props[key] = body; return { status: 201, body: null }; }
      return key ? { status: props[key] ? 200 : 404, body: { key, value: props[key] } } : { status: 200, body: { keys: Object.keys(props).map(key => ({ key })) } };
    },
    on: (n, f) => { handlers[n] = f; }, openIssue: () => {}, ready: () => { window.mockReady = true; },
  };
})();
