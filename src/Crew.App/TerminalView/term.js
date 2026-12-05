// Crew's Terminal tab. Crew sends: theme, output (text), reset, focus, paste (clipboard text). The page sends: ready, input (typed or pasted
// text), resize (cols, rows), copy (selected text), paste (asks for the clipboard), open (a link's URL). Crew owns the program; this only draws it.
(() => {
  const post = (m) => window.chrome.webview.postMessage(m);
  const term = new Terminal({
    fontFamily: "'Cascadia Mono', 'Cascadia Code', Consolas, monospace",
    fontSize: 13,
    lineHeight: 1.15,
    cursorBlink: true,
    scrollback: 10000,
    allowProposedApi: true,
    macOptionIsMeta: false,
    rightClickSelectsWord: false,
  });
  const fit = new FitAddon.FitAddon();
  term.loadAddon(fit);
  term.loadAddon(new WebLinksAddon.WebLinksAddon((_, uri) => post({ type: "open", url: uri })));
  term.open(document.getElementById("term"));

  // Ctrl+C copies when text is selected (else it reaches the program); Ctrl+V pastes; Ctrl+Shift+C/V always copy/paste.
  term.attachCustomKeyEventHandler((e) => {
    if (e.type !== "keydown" || !e.ctrlKey || e.altKey) return true;
    const k = e.key.toLowerCase();
    if (k === "c" && (e.shiftKey || term.hasSelection())) {
      post({ type: "copy", text: term.getSelection() });
      term.clearSelection();
      e.preventDefault();
      return false;
    }
    if (k === "v") { post({ type: "paste" }); e.preventDefault(); return false; } // Crew reads the clipboard
    return true;
  });
  // Right-click: copy the selection, or paste when nothing is selected (as in Windows Terminal).
  document.addEventListener("contextmenu", (e) => {
    e.preventDefault();
    if (term.hasSelection()) { post({ type: "copy", text: term.getSelection() }); term.clearSelection(); }
    else post({ type: "paste" });
  });

  term.onData((data) => post({ type: "input", data }));
  term.onBinary((data) => post({ type: "input", data }));

  let last = "";
  const resize = () => {
    try { fit.fit(); } catch { return; }
    const size = term.cols + "x" + term.rows;
    if (size !== last && term.cols > 1 && term.rows > 1) { last = size; post({ type: "resize", cols: term.cols, rows: term.rows }); }
  };
  new ResizeObserver(() => resize()).observe(document.getElementById("term"));

  window.chrome.webview.addEventListener("message", (e) => {
    const m = e.data;
    switch (m.type) {
      case "theme":
        document.documentElement.style.setProperty("--bg", m.theme.background);
        document.documentElement.style.setProperty("--thumb", m.theme.scrollbar);
        term.options.theme = m.theme;
        break;
      case "output": term.write(m.data); break;
      case "reset": term.reset(); break;
      case "focus": term.focus(); break;
      case "paste": term.paste(m.text); break; // bracketed when the program asked for it
    }
  });

  resize();
  post({ type: "ready", cols: term.cols, rows: term.rows });
  term.focus();
})();
