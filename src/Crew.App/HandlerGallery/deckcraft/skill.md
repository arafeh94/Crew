# Presentations: PowerPoint (.pptx) and DeckCraft (.deckcraft)

Crew's Files tab draws both itself (DeckCraft viewer, read-only): every slide is a frame named `1 · <title>` on one
page, with its layers, text, pictures and tables. Charts, SmartArt and media show as labelled boxes there; they are
still in the file. To change a deck, edit the file as below, save, and look at it in Crew again.

DeckCraft (ArtCraft's open-source PowerPoint-like app) is usually **not installed**: everything here works with
Python alone. If `deckcraft-cli` is on PATH it is optional extra help: `deckcraft-cli commands slide.` lists its
commands, `deckcraft-cli run --cmd 'slide.new={"layout":"titleOnly","title":"Hello"}' --save hello.deckcraft` runs
them, `deckcraft-cli render` draws slides to PNG.

## PowerPoint .pptx with python-pptx

`pip install python-pptx` (it brings `lxml` and Pillow). Units: `Inches(1)` = 914400 EMU, `Pt(1)` = 12700 EMU.

### Read the text out of a deck

```python
from pptx import Presentation
from pptx.enum.shapes import MSO_SHAPE_TYPE

prs = Presentation("deck.pptx")
print(prs.slide_width, prs.slide_height)          # EMU; 12192000 x 6858000 is 16:9

def walk(shapes):
    for s in shapes:
        if s.shape_type == MSO_SHAPE_TYPE.GROUP:
            yield from walk(s.shapes)
        else:
            yield s

for n, slide in enumerate(prs.slides, 1):
    print(f"--- slide {n} ({slide.slide_layout.name})")
    for s in walk(slide.shapes):
        if s.has_text_frame and s.text_frame.text.strip():
            print(s.shape_id, s.name, repr(s.text_frame.text))
        if getattr(s, "has_table", False) and s.has_table:
            for row in s.table.rows:
                print(" | ".join(c.text for c in row.cells))
    if slide.has_notes_slide:
        print("notes:", slide.notes_slide.notes_text_frame.text)
```

### Make or change a deck

```python
from pptx import Presentation
from pptx.util import Inches, Pt, Emu
from pptx.dml.color import RGBColor
from pptx.enum.shapes import MSO_SHAPE
from pptx.enum.text import PP_ALIGN

prs = Presentation()                    # a new deck (4:3); or Presentation("deck.pptx") to change one
prs.slide_width, prs.slide_height = Emu(12192000), Emu(6858000)   # 16:9, only for a new deck
for i, layout in enumerate(prs.slide_layouts):
    print(i, layout.name)               # 0 Title Slide, 1 Title and Content, 5 Title Only, 6 Blank …

slide = prs.slides.add_slide(prs.slide_layouts[0])
slide.shapes.title.text = "Quarterly review"
slide.placeholders[1].text = "March 2026"

slide = prs.slides.add_slide(prs.slide_layouts[1])
slide.shapes.title.text = "Agenda"
body = slide.placeholders[1].text_frame
body.text = "Results"                   # first bullet
p = body.add_paragraph(); p.text = "Revenue up 12%"; p.level = 1

slide = prs.slides.add_slide(prs.slide_layouts[5])
slide.shapes.title.text = "Numbers"
slide.shapes.add_picture("chart.png", Inches(0.5), Inches(1.5), width=Inches(6))
box = slide.shapes.add_shape(MSO_SHAPE.ROUNDED_RECTANGLE, Inches(7), Inches(1.5), Inches(3), Inches(1))
box.fill.solid(); box.fill.fore_color.rgb = RGBColor(0x2E, 0x6F, 0xD8)
box.line.fill.background()             # no outline
box.text_frame.text = "Label"
box.text_frame.paragraphs[0].alignment = PP_ALIGN.CENTER
run = box.text_frame.paragraphs[0].runs[0]
run.font.size, run.font.bold, run.font.color.rgb = Pt(20), True, RGBColor(255, 255, 255)
table = slide.shapes.add_table(3, 2, Inches(7), Inches(3), Inches(5), Inches(1.5)).table
for r, row in enumerate([["Team", "Q1"], ["North", "120"], ["South", "98"]]):
    for c, value in enumerate(row):
        table.cell(r, c).text = value
slide.notes_slide.notes_text_frame.text = "Speaker notes"

prs.save("deck.pptx")
```

- Use the layouts' placeholders for titles and bullets: they take their place, size and font from the layout and the
  master, so don't set a position on them.
- To change text but keep its formatting, change the runs (`para.runs[0].text = "New"`), not `text_frame.text`
  (that drops the runs' fonts and colours).
- Theme colours: `fill.fore_color.theme_color = MSO_THEME_COLOR.ACCENT_1` (`from pptx.enum.dml import MSO_THEME_COLOR`).
- Delete or move a slide (python-pptx has no call for it):

```python
ids = prs.slides._sldIdLst
victim = ids[2]                          # the third slide
prs.part.drop_rel(victim.rId); ids.remove(victim)
ids.insert(0, ids[1])                    # move the second slide first
```

Without python-pptx, a .pptx is a ZIP: slide order is `ppt/presentation.xml` `<p:sldIdLst>` through
`ppt/_rels/presentation.xml.rels`; each `ppt/slides/slideN.xml` holds its text in `<a:t>` elements and its pictures
through `ppt/slides/_rels/slideN.xml.rels` → `ppt/media/…`. Edit the XML only for small text changes.

## DeckCraft .deckcraft

A ZIP holding, in this order:

1. `mimetype`, **first and stored** (not compressed): `application/vnd.storyteller.deckcraft+zip`
2. `presentation.json`, deflated: `{"format": "deckcraft", "version": 1, "generator": "…", "presentation": {…}}`
3. `media/<id>` for each picture (its bytes), `chart-parts/<n>` for charts DeckCraft keeps.

A plain JSON file named `.deckcraft` doesn't open, and `format` must be `"deckcraft"`, `version` the number `1`.

### presentation.json essentials

- **Units are points** (1/72 in; Crew shows px = pt × 4/3). `slideSize` 960 × 540 is 16:9, 720 × 540 is 4:3.
- `masters[]`: `{id, name, theme, shapes, background, titleStyle, bodyStyle, otherStyle, layouts[], colorMap}`.
  `theme.colors.colors` is 12 `{r, g, b, a}` (0–255) in this order: dk1, lt1, dk2, lt2, accent1–6, hlink, folHlink.
  `theme.fonts.major/minor.latin` are the heading and body fonts.
- `layouts[]`: `{id, name, kind, shapes}`; `kind` is `title`, `titleAndContent`, `titleOnly`, `blank`, ….
- `slides[]`: `{id, layout (a layout's id), shapes[], background, hidden, notes}`.
- A shape: `{id, name, xfrm: {x, y, w, h, rot?, flipH?, flipV?}, kind, geom, ph, fill, line, text, textBox}`.
  - `kind.type`: `shape`, `picture` (`kind.fill: {media: <id>, crop: [l, t, r, b], mode: {kind: "stretch"}}`),
    `group` (`kind.children: [shapes]`, `kind.child: {x, y, w, h}` the children's space), `connector`,
    `table` (`cols: [pt]`, `rows: [{height, cells: [{text, fill}]}]`, `firstRow`, `bandRow`), `chart`.
  - `geom`: `{kind: "preset", name: "rect" | "roundRect" | "ellipse" | "triangle" | "line" | …, adj?: [n]}`.
  - `ph` (a placeholder): `{kind: "title" | "ctrTitle" | "subTitle" | "body" | …, idx}`; with `xfrm: null` it takes
    the layout's position.
  - Colours: `{"base": {"kind": "rgb", "rgb": {"r": 46, "g": 111, "b": 216, "a": 255}}}` or
    `{"base": {"kind": "scheme", "slot": "accent1"}, "mods": [{"op": "lumMod", "val": 75000}]}`.
  - `fill`: `{kind: "solid", color}`, `{kind: "gradient", stops: [{pos: 0–1, color}], shape: {kind: "linear",
    angle: 90}}`, `{kind: "none"}`. `line`: `{fill, width (pt), dash?: {kind: "preset", name: "dash"}}`.
  - `text`: `{body: {anchor?: "top" | "middle" | "bottom", wrap?}, paragraphs: [{level, props: {align?,
    bullet?: {kind: "char", char: "•"}}, runs: [{text, props: {size (pt), bold, italic, font, fill}}]}]}`.
- `media[]`: `{id, name, contentType}`; the bytes are the member `media/<id>`.
- `nextId`: one more than the highest id. Ids are unique across slides, layouts, masters and shapes.

### A minimal deck (Crew opens it; DeckCraft repairs and opens it too)

```json
{
  "format": "deckcraft",
  "version": 1,
  "generator": "hand-written",
  "presentation": {
    "slideSize": {"width": 960.0, "height": 540.0},
    "masters": [{
      "id": 1, "name": "Deck",
      "theme": {
        "name": "Deck",
        "colors": {"name": "Deck", "colors": [
          {"r": 0, "g": 0, "b": 0, "a": 255}, {"r": 255, "g": 255, "b": 255, "a": 255},
          {"r": 30, "g": 43, "b": 60, "a": 255}, {"r": 237, "g": 235, "b": 231, "a": 255},
          {"r": 46, "g": 111, "b": 216, "a": 255}, {"r": 242, "g": 107, "b": 29, "a": 255},
          {"r": 46, "g": 163, "b": 111, "a": 255}, {"r": 138, "g": 92, "b": 216, "a": 255},
          {"r": 216, "g": 63, "b": 107, "a": 255}, {"r": 227, "g": 178, "b": 28, "a": 255},
          {"r": 46, "g": 111, "b": 216, "a": 255}, {"r": 122, "g": 91, "b": 166, "a": 255}]},
        "fonts": {"name": "Deck", "major": {"latin": "Inter", "ea": "", "cs": ""}, "minor": {"latin": "Inter", "ea": "", "cs": ""}}
      },
      "layouts": [{"id": 2, "name": "Blank", "kind": "blank", "shapes": []}]
    }],
    "slides": [{
      "id": 3, "layout": 2,
      "shapes": [
        {"id": 4, "name": "Title", "textBox": true,
         "xfrm": {"x": 60.0, "y": 40.0, "w": 840.0, "h": 80.0},
         "kind": {"type": "shape"}, "geom": {"kind": "preset", "name": "rect"},
         "text": {"body": {}, "paragraphs": [{"level": 0, "runs": [{"text": "Hello from Crew", "props": {"size": 40.0, "bold": true}}]}]}},
        {"id": 5, "name": "Accent bar",
         "xfrm": {"x": 60.0, "y": 140.0, "w": 320.0, "h": 12.0},
         "kind": {"type": "shape"}, "geom": {"kind": "preset", "name": "roundRect"},
         "fill": {"kind": "solid", "color": {"base": {"kind": "scheme", "slot": "accent2"}}}}
      ],
      "notes": {"body": {}, "paragraphs": [{"level": 0, "runs": [{"text": "Say hello."}]}]}
    }],
    "media": [],
    "nextId": 6
  }
}
```

### Write, read and change one with Python

```python
import json, zipfile

def save_deck(path, deck, media=None):           # media: {id: bytes}
    with zipfile.ZipFile(path, "w") as z:
        z.writestr(zipfile.ZipInfo("mimetype"), "application/vnd.storyteller.deckcraft+zip",
                   compress_type=zipfile.ZIP_STORED)                 # first, stored
        z.writestr("presentation.json", json.dumps(deck, separators=(",", ":")),
                   compress_type=zipfile.ZIP_DEFLATED)
        for mid, data in (media or {}).items():
            z.writestr(f"media/{mid}", data, compress_type=zipfile.ZIP_STORED)

def load_deck(path):
    with zipfile.ZipFile(path) as z:
        deck = json.loads(z.read("presentation.json"))
        media = {n.split("/", 1)[1]: z.read(n) for n in z.namelist() if n.startswith("media/")}
    return deck, media

deck, media = load_deck("deck.deckcraft")
p = deck["presentation"]

def shapes(list_):                                # every shape, groups opened
    for s in list_:
        yield s
        if s.get("kind", {}).get("type") == "group":
            yield from shapes(s["kind"].get("children", []))

for n, slide in enumerate(p["slides"], 1):
    for s in shapes(slide.get("shapes", [])):
        text = "\n".join("".join(r.get("text", "") for r in para.get("runs", []))
                         for para in (s.get("text") or {}).get("paragraphs", []))
        if text.strip():
            print(n, s["id"], s.get("name"), repr(text))

# Change a title and add a picture.
p["slides"][0]["shapes"][0]["text"]["paragraphs"][0]["runs"][0]["text"] = "New title"
mid = p["nextId"]; sid = mid + 1; p["nextId"] = mid + 2
p.setdefault("media", []).append({"id": mid, "name": "photo.png", "contentType": "image/png"})
media[str(mid)] = open("photo.png", "rb").read()
p["slides"][0]["shapes"].append({"id": sid, "name": "Photo", "xfrm": {"x": 520.0, "y": 180.0, "w": 360.0, "h": 240.0},
    "kind": {"type": "picture", "fill": {"media": mid, "crop": [0, 0, 0, 0], "mode": {"kind": "stretch"}}},
    "geom": {"kind": "preset", "name": "rect"}})
save_deck("deck.deckcraft", deck, media)
```

Keep every field you don't change as it was (DeckCraft keeps animations, transitions and chart data there), and keep
`mimetype` the first member, stored.
