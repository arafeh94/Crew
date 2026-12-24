// Preview helper: only runs when the page is opened outside Crew (no window.crew). Crew ignores it.
// ?light for the light theme, ?as=<name> for another player of the same browser.
(() => {
  if (window.crew) return;
  const q = new URLSearchParams(location.search);
  const vars = q.has("light")
    ? { strip: "#E9EBEF", page: "#F5F6F8", card: "#FFFFFF", card2: "#F2F4F7", border: "#DDE1E7", text1: "#1B2230", text2: "#4C5566", text3: "#7B8494", accent: "#C2410C", "accent-text": "#C2410C", "on-accent": "#FFFFFF", success: "#1E8E57", warning: "#A86A00", critical: "#C92A2A", info: "#2563EB", review: "#7C4DDB" }
    : { strip: "#141414", page: "#1A1A1A", card: "#222222", card2: "#2B2B2B", border: "#343434", text1: "#EDEDED", text2: "#A3A3A3", text3: "#6E6E6E", accent: "#C2410C", "accent-text": "#FF9A66", "on-accent": "#FFFFFF", success: "#3CC47C", warning: "#E8B931", critical: "#F05252", info: "#5EA2FF", review: "#A78BFA" };
  for (const [k, v] of Object.entries(vars)) document.documentElement.style.setProperty("--crew-" + k, v);
  const store = window.mockStore = {}, who = q.get("as") || "Sam", people = ["Sam", "Rami", "Lina", "Dana"].map(n => ({ accountId: n.toLowerCase(), name: n })), K = "mock-prop:";
  const calls = window.mockCalls = [], enc = k => K + k;
  window.crew = {
    storage: { get: async k => store[k] ?? null, set: async (k, v) => { store[k] = JSON.parse(JSON.stringify(v)); } },
    context: async () => ({ user: people.find(p => p.name === who), team: people }),
    jira: async (m, p, body) => {
      calls.push([m, p]); await new Promise(r => setTimeout(r, 40));
      if (p.includes("mypermissions")) return { status: 200, body: { permissions: {} } };
      if (p.endsWith("/comment")) { window.mockComment = body; return { status: 201, body: {} }; }
      const x = /\/properties(?:\/(.+))?$/.exec(p); if (!x) return { status: 404, body: null };
      if (!x[1]) return { status: 200, body: { keys: Object.keys(localStorage).filter(k => k.startsWith(K)).map(k => ({ key: k.slice(K.length) })) } };
      const k = enc(decodeURIComponent(x[1]));
      if (m === "PUT") { localStorage.setItem(k, JSON.stringify(body)); return { status: 201, body: null }; }
      if (m === "DELETE") { localStorage.removeItem(k); return { status: 204, body: null }; }
      const v = localStorage.getItem(k); return v ? { status: 200, body: { value: JSON.parse(v) } } : { status: 404, body: null };
    },
    on: () => {}, openIssue: () => {}, ready: () => { window.mockReady = true; },
  };
})();
