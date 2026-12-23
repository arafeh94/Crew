# Graphviz graphs (.dot, .gv)

Crew draws DOT files with Graphviz itself (viz.js, offline): the file opens as its graph (Preview), with zoom and
**Save SVG** / **Save PNG**. Nobody edits the drawing: to change a graph, change its text.

## Making one

- One graph per file: `digraph Name { ... }` (arrows, `->`) or `graph Name { ... }` (lines, `--`). `strict` before
  either drops repeated edges.
- Layout: `dot` (layered, the default) unless the graph says `layout=neato` (or `fdp`, `sfdp`, `circo`, `twopi`,
  `osage`, `patchwork`). Direction: `rankdir=LR` for left to right.
- Crew fills in the theme for what the graph doesn't set: a transparent background, the theme's text and line
  colours, Helvetica (drawn as Arial). Set `color`, `fillcolor` (with `style=filled`) or `fontname` only where they mean
  something; a graph that sets a white `bgcolor` keeps it.
- Ids with spaces or punctuation are quoted (`"API gateway"`); `label="..."` sets the text shown. `\n` breaks a
  label's line. HTML-like labels (`label=<<b>bold</b>>`) work.
- Group with `subgraph cluster_name { label="..."; ... }` (the `cluster` prefix draws the box).
- Images (`image=`) and external files don't load: the graph is drawn from its own text.

```dot
digraph flow {
  rankdir=LR;
  node [shape=box, style=rounded];
  board -> issue -> branch -> pr -> merged;
  issue -> comment [label="adds"];
}
```

## When it doesn't draw

The Preview shows Graphviz's error with its line (`syntax error in line 3 near '}'`). Usual causes: a missing `;` or
`]`, `->` in a `graph` (use `--`) or `--` in a `digraph`, an unquoted id holding `-` or a space.
