// Preview helper: only runs when the page is opened outside Crew (no window.crew). Crew ignores it.
(() => {
  if (window.crew) return;
  const dark = new URLSearchParams(location.search).has("dark");
  const vars = dark
    ? { page: "#202020", card: "#2b2b2b", card2: "#323232", border: "#3d3d3d", text1: "#f3f3f3", text2: "#c5c5c5", text3: "#8f8f8f", accent: "#4cc2ff", "on-accent": "#000000", success: "#6ccb5f", warning: "#fce100", critical: "#ff99a4", info: "#60cdff", review: "#d7a6ff" }
    : { page: "#f3f3f3", card: "#ffffff", card2: "#f7f7f7", border: "#e3e3e3", text1: "#1b1b1b", text2: "#5d5d5d", text3: "#8a8a8a", accent: "#0067c0", "on-accent": "#ffffff", success: "#0f7b0f", warning: "#9d5d00", critical: "#c42b1c", info: "#0067c0", review: "#8764b8" };
  for (const [k, v] of Object.entries(vars)) document.documentElement.style.setProperty("--crew-" + k, v);
  const store = {};
  window.crew = {
    context: async () => ({ user: { name: "Aya Example" }, team: [{ name: "Aya Example" }, { name: "Sam Sample" }] }),
    storage: { get: async k => store[k] ?? null, set: async (k, v) => { store[k] = v; }, remove: async k => { delete store[k]; } },
    microsoft: async (method, path) => {
      if (path.startsWith("/v1.0/me")) return { status: 200, body: { id: "me", displayName: "Aya Example" } };
      if (path.startsWith("/v1.0/users")) return { status: 200, body: { value: [{ id: "u1", displayName: "Mohamad Arafeh", givenName: "Mohamad", surname: "Arafeh" }, { id: "u2", displayName: "Ahmad Hammoud", givenName: "Ahmad", surname: "Hammoud" }] } };
      if (path === "/v1.0/chats") return { status: 201, body: { id: "chat" } };
      return { status: 201, body: {} };
    },
    shareFile: async (name, text) => { window.sharedFile = { name, text }; return { id: "file", url: "https://example.com/" + name, name }; },
    ready: () => {},
  };
})();
