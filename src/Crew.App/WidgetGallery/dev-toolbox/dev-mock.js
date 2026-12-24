// Preview helper: only runs when the page is opened outside Crew (no window.crew). Crew ignores it. ?light for light.
(() => {
  if (window.crew) return;
  const vars = new URLSearchParams(location.search).has("light")
    ? { page: "#F5F6F8", card: "#FFFFFF", card2: "#F2F4F7", border: "#DDE1E7", text1: "#1B2230", text2: "#4C5566", accent: "#C2410C", "accent-text": "#C2410C", "on-accent": "#FFFFFF", success: "#1E8E57", warning: "#A86A00", critical: "#C92A2A", info: "#2563EB", review: "#7C4DDB" }
    : { page: "#1A1A1A", card: "#222222", card2: "#2B2B2B", border: "#343434", text1: "#EDEDED", text2: "#A3A3A3", accent: "#C2410C", "accent-text": "#FF9A66", "on-accent": "#FFFFFF", success: "#3CC47C", warning: "#E8B931", critical: "#F05252", info: "#5EA2FF", review: "#A78BFA" };
  for (const [k, v] of Object.entries(vars)) document.documentElement.style.setProperty("--crew-" + k, v);
  const store = window.mockStore = {};
  window.crew = { storage: { get: async k => store[k] ?? null, set: async (k, v) => { store[k] = v; } }, on: () => {}, ready: () => { window.mockReady = true; } };
})();
