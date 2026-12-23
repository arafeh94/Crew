// Mermaid's text → an SVG's text, in Crew's theme (dark or light, Crew's font). Shared by the Mermaid viewer and the
// Markdown viewer's ```mermaid blocks. securityLevel "strict": no HTML or scripts from the diagram's text.
(function (root) {
  "use strict";
  let n = 0, was = null;
  async function render(text, c) {
    const M = root.mermaid;
    const key = `${c.dark}|${c.font}`;
    if (key !== was) {
      was = key;
      M.initialize({
        startOnLoad: false,
        securityLevel: "strict",
        theme: c.dark ? "dark" : "default",
        fontFamily: c.font,
        themeVariables: { fontFamily: c.font },
      });
    }
    await M.parse(String(text)); // what's wrong, with its line, before drawing
    const { svg } = await M.render(`crew-mermaid-${++n}`, String(text));
    return svg;
  }
  root.CrewMermaid = { render };
})(self);
