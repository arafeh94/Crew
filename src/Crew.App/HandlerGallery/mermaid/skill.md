# Mermaid diagrams (.mmd, .mermaid, and mermaid blocks in Markdown)

Crew draws Mermaid diagrams from their text: a `.mmd` / `.mermaid` file opens as its diagram (Preview), and a fenced
code block whose language is `mermaid` in a Markdown file is drawn in place. Nobody edits the drawing: to change a
diagram, change its text. Crew bundles Mermaid 13 and draws offline, in Crew's theme (dark or light), so leave colours
out unless they carry meaning.

## Making one

- One diagram per `.mmd` file; the first line names its type: `flowchart LR`, `sequenceDiagram`, `classDiagram`,
  `stateDiagram-v2`, `erDiagram`, `gantt`, `pie`, `journey`, `gitGraph`, `mindmap`, `timeline`, `quadrantChart`,
  `xychart-beta`, `sankey-beta`, `block-beta`, `architecture-beta`.
- In Markdown, put the same text in a fenced block whose language is `mermaid`.
- Comments are lines starting with `%%`.
- Crew draws with `securityLevel: "strict"`: HTML in labels, `click` callbacks and links don't work. Use plain text
  labels; quote a label holding punctuation: `A["Save (Ctrl+S)"]`.
- Don't add `%%{init: {"theme": ...}}%%` to match Crew; it already does. Use `classDef` / `style` only for colours
  that mean something (a failed step in red).

```mermaid
flowchart LR
  open[Open issue] --> branch{Has a branch?}
  branch -- yes --> diff[Show diff]
  branch -- no --> create[Create branch] --> diff
```

## When it doesn't draw

The Preview shows Mermaid's reason with its line and column (in Markdown, under the block). Usual causes: a bracket
or quote left open, a reserved word as a node id (`end` in a flowchart: write `End` or `done`), a missing type line,
`-->` written as `->` in a flowchart (that arrow is for sequence diagrams).

## Saving a picture

The Preview's **Save SVG** / **Save PNG** save the drawing where the developer picks. You can't run them; when a
picture file is wanted in the repository, say so and let the developer save it.
