# FigCraft designs (.figcraft, .fig, .figma, .xfig)

Crew opens every design file as a FigCraft design: `.figcraft`, `.fig`, `.figma` and `.xfig`. What's inside decides
how it reads, not the name: a FigCraft document (below), or a Figma file (Figma's "Save local copy": a ZIP holding
`canvas.fig`, or bytes starting `fig-kiwi`). A Figma file can't be written: its comments live beside it in
`<name>.comments.json`, and to change the design make a `.figcraft` from it (`figcraft-cli convert design.fig
design.figcraft`) and say so in one line. Read a Figma file with `figcraft-cli info design.fig` or `figcraft-cli
convert design.fig design.json` (outside the repository); never decode its bytes yourself. A text file starting
`#FIG 3.2` is an Xfig drawing, an unrelated old format: Crew can't show it.

A `.figcraft` file is a **ZIP archive** holding `document.json` (and, when FigCraft saves it, `thumbnail.png` and
`images/<hash>`). A plain JSON file named `.figcraft` doesn't open: neither in Crew nor in FigCraft. Never invent your
own layout (a `nodes` list, hex colours, a `palette` block): only the structure below opens.

## Best: FigCraft's own tool, when it's installed

`C:\Program Files\ArtCraft\FigCraft\figcraft-cli.exe` (check that it exists):

- `figcraft-cli convert design.json design.figcraft`: turns a `document.json` you wrote (below) into a real
  `.figcraft`, checking it. Delete `design.json` afterwards.
- `figcraft-cli run steps.json --out design.figcraft` (`--in design.figcraft --out design.figcraft --in-place` to change
  one): runs FigCraft's own commands; `figcraft-cli commands` lists them. It lays out auto layout for you.
- `figcraft-cli info design.figcraft`: what a file holds (pages, layers). Run it on your result: when a field is
  missing it says which. `figcraft-cli render design.figcraft --out design.png` draws it, to look at.

Without it, write `document.json` yourself and zip it (the Python at the end).

## document.json

```json
{
  "format": "figcraft", "version": 1, "name": "Dropdown",
  "pages": [1], "current_page": 1, "next_id": 6,
  "nodes": { "1": {…page…}, "2": {…}, … },
  "styles": [], "variables": {"collections": [], "variables": []},
  "comments": [], "imageIndex": []
}
```

- `version` is the number `1`, not `"1.0"`.
- `nodes` is an object keyed by id (as a string); every node's `id` is that number. `next_id` is one more than the
  highest id.
- A page: `{"id": 1, "type": "page", "name": "Page 1", "background": {"r": 0.96, "g": 0.96, "b": 0.96, "a": 1},
  "children": [2], "width": 0, "height": 0}` (FigCraft refuses a page without `width` and `height`).

### Every layer

| field | value |
|---|---|
| `id`, `name`, `type` | `frame`, `group`, `rectangle`, `ellipse`, `line`, `text`, `vector`, `component`, `instance` |
| `parent`, `children` | the parent's id (the page for a top-level frame); the children's ids in drawing order (last on top) |
| `transform` | `[1, 0, 0, 1, x, y]`: position **relative to the parent**, in pixels, y down |
| `width`, `height` | pixels |
| `fills`, `strokes` | lists of paints: `{"type": "solid", "color": {"r": 0.15, "g": 0.39, "b": 0.92, "a": 1}, "opacity": 1, "visible": true, "blend": "normal"}`. **Colours are 0–1 numbers, never hex** (#2563eb → r 0.145, g 0.388, b 0.922) |
| `stroke` | `{"weight": 1, "align": "inside", "join": "miter", "cap_start": "none", "cap_end": "none", "dashes": []}` (align: inside, center, outside; joins: miter, round, bevel; caps: none, round, square) |
| `corners` | `{"radii": [8, 8, 8, 8], "smoothing": 0}` (top-left, top-right, bottom-right, bottom-left) |
| `effects` | `[{"type": "dropShadow", "color": {"r": 0, "g": 0, "b": 0, "a": 0.16}, "offset": [0, 4], "radius": 12, "spread": 0, "blend": "normal", "visible": true}]` (also `innerShadow`, `layerBlur`) |
| `opacity`, `visible`, `clip` | 0–1; false hides it; `true` on a frame clips its children |

**Every layer needs its own `transform`, `width` and `height`, even inside an auto-layout frame**: Crew draws layers
where these put them. Work the positions out yourself (padding + earlier children + gaps).

### Text

```json
{"id": 4, "type": "text", "name": "Label", "parent": 3, "characters": "Select an option",
 "transform": [1, 0, 0, 1, 16, 12], "width": 140, "height": 20,
 "style": {"font_family": "Inter", "font_style": "Semi Bold", "font_size": 14,
           "line_height": {"unit": "auto"}, "letter_spacing": {"unit": "percent", "value": 0},
           "decoration": "none", "case": "original", "fills": null, "link": null},
 "fills": [{"type": "solid", "color": {"r": 0.06, "g": 0.09, "b": 0.16, "a": 1}, "opacity": 1, "visible": true, "blend": "normal"}]}
```

- The text's colour is its `fills`. `font_style` is the weight's name: Regular, Medium, Semi Bold, Bold.
- One line: width ≈ characters × font_size × 0.55, height ≈ font_size × 1.25. For wrapping text add
  `"auto_resize": "height"` and a fixed width. `"align_h"`: `"center"` or `"right"` (left when absent).
- Part of the text in another style: `"runs": [{"start": 0, "end": 6, "style": {…the whole style…}}]`.

### Shapes

- `ellipse`: add `"start": 0, "sweep": 6.283185307179586, "inner": 0`.
- `line`: `height` 0, drawn by its `strokes` and `stroke`.
- `vector` (a chevron, a check mark): `"network": {"vertices": [{"x": 0, "y": 0}, {"x": 5, "y": 5}, {"x": 10, "y": 0}],
  "segments": [{"a": 0, "b": 1}, {"a": 1, "b": 2}], "regions": []}` with `strokes` and a `stroke` (round caps and
  joins for icons). Points are in the layer's own box (0…width, 0…height).

### Auto layout (what FigCraft uses when someone edits the design)

On the frame: `"layout": {"mode": "vertical", "gap": 8, "padding": [12, 16, 12, 16], "main_align": "min",
"cross_align": "min"}` (mode horizontal or vertical; padding top, right, bottom, left; align min, center, max,
space_between). On each child: `"child_layout": {"sizing_h": "fill", "sizing_v": "hug", "absolute": false}` (fixed,
hug, fill). The positions you compute must match it.

### Components (repeated parts: a menu row, a button)

The main one is `"type": "component"` with `"props": {}` and `"prop_order": []`. A copy is an instance:
`{"id": 20, "mirror": true, "source": 10, "kind": {"type": "instance", "component": 10, "props": {}}, "parent": 3,
"children": [21, 22], "name": "Row 2", "transform": [1, 0, 0, 1, 0, 48]}`, and each layer inside it mirrors its source
layer: `{"id": 21, "mirror": true, "source": 11, "parent": 20, "children": []}`, adding only the fields that differ
(`"characters": "Option 2"`). Plain frames are fine for a small design.

## Zip it (without figcraft-cli)

```python
import json, zipfile
doc = {...}  # the document above
with zipfile.ZipFile("design.figcraft", "w", zipfile.ZIP_DEFLATED) as z:
    z.writestr("document.json", json.dumps(doc))
```

Write it with a script like this; don't leave a `document.json` or the script behind in the repository.

## Changing one

Read it with `zipfile` (`json.loads(z.read("document.json"))`), change the nodes, and write a new archive with
every other entry copied as it was (images, thumbnail). Keep `comments` as they are. Give new layers ids from
`next_id` and raise it.
