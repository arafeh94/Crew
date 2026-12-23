# VectorCraft illustrations (.vectorcraft)

A `.vectorcraft` file is **UTF-8 JSON** (or that same JSON gzip-compressed). You can read, write and change one with
any JSON library: VectorCraft doesn't have to be installed. Crew's viewer opens what the structure below describes.
Don't invent your own layout (an `objects` list, hex colours, SVG path strings): only this structure opens.

## VectorCraft's own tool, when it's installed

`C:\Program Files\ArtCraft\VectorCraft\vectorcraft-cli.exe` (check that it exists; most machines don't have it):

- `vectorcraft-cli info art.vectorcraft`: what the file holds (artboards, object kinds, fonts) and, when it can't
  read it, the exact field it choked on. Run it on anything you wrote.
- `vectorcraft-cli convert art.vectorcraft art.png` (or `.svg`, `.pdf`): draws it, to look at.
- `vectorcraft-cli run --in art.vectorcraft --cmd ID --params JSON --export art.vectorcraft`: runs VectorCraft's own
  commands (`vectorcraft-cli commands` lists them).

Without it, edit the JSON yourself (the Python at the end).

## The top level

```json
{
  "format": "vectorcraft", "version": 5, "generator": "hand-written",
  "preview": {"mime": "image/png", "data": "<base64>"},
  "pdf": {"mime": "application/pdf", "data": "<base64>"},
  "document": { ... },
  "images": {"<key>": {"mime": "image/png", "data": "<base64>"}}
}
```

- `format` is `"vectorcraft"` (old files say `"drawcraft"`). `version` is a number: write `5` (or keep the file's
  own; `6` is only for an infinite canvas).
- `preview` (a PNG) and `pdf` (a PDF copy for other apps) are optional. **After you change the document, delete both**:
  they still show the old art, and VectorCraft makes new ones the next time it saves.
- `images` holds the bytes of placed pictures, base64 in `data`, keyed by the `key` an image object names.
- **Compressed files** start with the bytes `1F 8B` (gzip). Unpack, edit, and write it back uncompressed: both open.
- **Blobs** (version 4 and later): big entries (`images`, `pdf`, `preview` of 8 KB or more) may say
  `"blob": [offset, length]` instead of `"data"`. Their bytes follow the JSON after the marker `\n\0VCBLOBS\0`, the
  offset counting from the end of the marker. When you rewrite the file, turn each blob into `"data"` (base64) and
  drop everything after the JSON: the simplest file has no blobs at all.

## document

```json
{
  "version": 5, "title": "Badge", "units": "Points", "color_mode": "Rgb",
  "artboards": [{"id": 1, "name": "Badge", "rect": {"x0": 0, "y0": 0, "x1": 400, "y1": 300}}],
  "layers": [ ...layer objects, bottom first... ],
  "swatches": [], "symbols": [], "images": {},
  "next_id": 6
}
```

- Coordinates are points in one document space, **y down**. An artboard is a rectangle in that space; art belongs to
  whichever artboard it sits over (art outside every artboard is still in the file, just not exported).
- Every object has a numeric `id`, unique in the file. `next_id` is one more than the highest id. Artboard ids are
  their own count (1, 2, ...).
- Lists are bottom-most first: the last child draws on top.
- `document.images` stays `{}`: picture bytes live in the top-level `images`.

## Objects

Every object: `{"id": 7, "name": "Sun", "visible": true, "locked": false, "opacity": 1, "blend": "Normal",
"appearance": {...}, "kind": {"type": ...}}`. Only `id` and `kind` are required; `name` is what the Layers panel shows
(VectorCraft shows `<Path>` etc. when there's none). `blend` is `Normal`, `Multiply`, `Screen`, `Overlay`, `Darken`,
`Lighten`, `ColorDodge`, `ColorBurn`, `HardLight`, `SoftLight`, `Difference`, `Exclusion`, `Hue`, `Saturation`,
`Color` or `Luminosity`.

| `kind.type` | fields |
|---|---|
| `layer` | `color` (`{"Preset": 0}`), `template` false, `printable` true, `children` |
| `group` | `children`; `clip: true` makes the first (bottom) child clip the others |
| `path` | `path: {"subpaths": [{"closed": true, "anchors": [{"p": [x, y], "in": [x, y], "out": [x, y]}]}]}`, optional `rule` (`NonZero` / `EvenOdd`) |
| `compound` | `children` (paths drawn as one shape, holes by `rule`) |
| `text` | below |
| `image` | `key` (in the top-level `images`), `width`, `height` (pixels), `xf` (a 6-number matrix: pixels to the page) |
| `symbolinstance` | `symbol` (a name in `document.symbols`), `xf` |

- An anchor's `in` and `out` are **absolute** handle positions. Leave them out for a corner (a straight segment);
  a circle of radius r uses handles 0.5523 r away along the tangent.
- Live shapes (`"live": {"shape": "rectangle", ...}` on a path) and blends, repeats, meshes and envelopes are made by
  VectorCraft: keep them as they are when you edit around them, and draw new art as plain paths.

### Appearance: fills and strokes

```json
"appearance": {"items": [
  {"kind": "fill", "paint": {"type": "solid", "color": {"model": "rgb", "r": 1, "g": 0.75, "b": 0.3}}},
  {"kind": "stroke", "paint": {"type": "none"}, "width": 1, "cap": "Butt", "join": "Miter", "align": "Center"}
]}
```

- Items draw in order (the usual fill, then stroke on top). A stroke's `width` is in points; `cap` is
  `Butt|Round|Square`, `join` `Miter|Round|Bevel`, `align` `Center|Inside|Outside`, `dash: {"pattern": [6, 4]}`.
- **Colours are 0 to 1**, never 0 to 255 or hex: `{"model": "rgb", "r", "g", "b"}`, `{"model": "cmyk", "c", "m", "y",
  "k"}`, `{"model": "gray", "k"}` (k = 1 is black).
- A paint is `{"type": "none"}`, `{"type": "solid", "color": ...}` or a gradient:
  `{"type": "gradient", "angle": -90, "gradient": {"kind": "Linear", "stops": [{"offset": 0, "color": ..., "opacity":
  1, "midpoint": 0.5}, ...]}}`. `kind` is `Linear`, `Radial`, `Conic` or `Diamond`; it fits the object's bounds, and
  `angle` is in degrees, counter-clockwise from pointing right (`-90` runs top to bottom).
- Effects (`"effects": [{"id": "stylize.dropShadow", "params": {"x": 4, "y": 4, "blur": 6, "opacity": 60, "color":
  "#000000"}, "visible": true}]` beside `items`): `stylize.outerGlow`, `stylize.innerGlow`, `blur.gaussian`
  `{"radius"}` too.

### Text

```json
{"id": 5, "kind": {"type": "text", "kind": {"kind": "point"}, "xf": [1, 0, 0, 1, 200, 60],
  "para": {"justify": "Center"},
  "runs": [{"text": "Hello", "style": {"font_family": "Segoe UI", "font_style": "Bold", "size": 36, "tracking": 50,
    "fill": {"type": "solid", "color": {"model": "rgb", "r": 1, "g": 1, "b": 1}}}}]}}
```

- Point type: `xf`'s last two numbers are where the **first baseline** starts (its middle for `Center`, its end for
  `Right`). Area type: `"kind": {"kind": "area", "frame": <a path like a path object's>}`, the text wrapping inside.
- `runs` split the text into styled pieces; `\n` starts a new line. `tracking` is in thousandths of an em; `leading`
  (points) defaults to 1.2 x `size`. `justify`: `Left`, `Center`, `Right`, `JustifyLeft`, `JustifyAll`.
- Use fonts installed on the machine (`vectorcraft-cli info` reports missing ones).

## A whole file that opens

```json
{
  "format": "vectorcraft", "version": 5, "generator": "hand-written",
  "document": {
    "version": 5, "title": "Badge", "units": "Points", "color_mode": "Rgb",
    "artboards": [{"id": 1, "name": "Badge", "rect": {"x0": 0, "y0": 0, "x1": 400, "y1": 300}}],
    "layers": [
      {"id": 2, "name": "Layer 1", "kind": {"type": "layer", "color": {"Preset": 0}, "template": false, "printable": true, "children": [
        {"id": 3, "name": "Background", "appearance": {"items": [
            {"kind": "fill", "paint": {"type": "gradient", "angle": -90, "gradient": {"kind": "Linear", "stops": [
              {"offset": 0, "color": {"model": "rgb", "r": 0.11, "g": 0.1, "b": 0.3}, "opacity": 1, "midpoint": 0.5},
              {"offset": 1, "color": {"model": "rgb", "r": 0.42, "g": 0.16, "b": 0.6}, "opacity": 1, "midpoint": 0.5}]}}},
            {"kind": "stroke", "paint": {"type": "none"}, "width": 1}]},
          "kind": {"type": "path", "path": {"subpaths": [{"closed": true, "anchors": [
            {"p": [0, 0]}, {"p": [400, 0]}, {"p": [400, 300]}, {"p": [0, 300]}]}]}}},
        {"id": 4, "name": "Sun", "opacity": 0.9, "appearance": {"items": [
            {"kind": "fill", "paint": {"type": "solid", "color": {"model": "rgb", "r": 1, "g": 0.75, "b": 0.3}}},
            {"kind": "stroke", "paint": {"type": "solid", "color": {"model": "rgb", "r": 1, "g": 1, "b": 1}}, "width": 4, "cap": "Round", "join": "Round"}]},
          "kind": {"type": "path", "path": {"subpaths": [{"closed": true, "anchors": [
            {"p": [200, 90], "in": [155.8, 90], "out": [244.2, 90]},
            {"p": [280, 170], "in": [280, 125.8], "out": [280, 214.2]},
            {"p": [200, 250], "in": [244.2, 250], "out": [155.8, 250]},
            {"p": [120, 170], "in": [120, 214.2], "out": [120, 125.8]}]}]}}},
        {"id": 5, "kind": {"type": "text", "kind": {"kind": "point"}, "xf": [1, 0, 0, 1, 200, 60],
          "para": {"justify": "Center"},
          "runs": [{"text": "Hello", "style": {"font_family": "Segoe UI", "font_style": "Bold", "size": 36, "tracking": 50,
            "fill": {"type": "solid", "color": {"model": "rgb", "r": 1, "g": 1, "b": 1}}}}]}}
      ]}}
    ],
    "swatches": [], "symbols": [], "images": {},
    "next_id": 6
  },
  "images": {}
}
```

## Load, change, save (Python)

```python
import base64, gzip, json

MARK = b"\n\0VCBLOBS\0"

def load(path):
    raw = open(path, "rb").read()
    if raw[:2] == b"\x1f\x8b":
        raw = gzip.decompress(raw)
    tail = b""
    at = raw.find(MARK)
    if at >= 0:
        raw, tail = raw[:at], raw[at + len(MARK):]
    vc = json.loads(raw.decode("utf-8"))
    # Blobs back to inline data, so the file can be written as plain JSON.
    entries = list(vc.get("images", {}).values()) + [vc[k] for k in ("preview", "pdf") if isinstance(vc.get(k), dict)]
    for e in entries:
        if "blob" in e:
            off, n = e.pop("blob")
            e["data"] = base64.b64encode(tail[off:off + n]).decode("ascii")
    return vc

def save(vc, path):
    vc.pop("preview", None)   # stale after an edit: VectorCraft redraws them when it saves
    vc.pop("pdf", None)
    vc["version"] = max(5, vc.get("version", 5))
    doc = vc["document"]
    doc["next_id"] = max(doc.get("next_id", 1), max_id(doc["layers"]) + 1)
    with open(path, "w", encoding="utf-8") as f:
        json.dump(vc, f, ensure_ascii=False)

def max_id(objs):
    best = 0
    for o in objs:
        best = max(best, o.get("id", 0))
        k = o.get("kind", {})
        for key in ("children", "content", "source"):
            if isinstance(k.get(key), list):
                best = max(best, max_id(k[key]))
    return best

vc = load("art.vectorcraft")
layer = vc["document"]["layers"][-1]["kind"]["children"]
new_id = vc["document"]["next_id"]
layer.append({"id": new_id, "name": "Dot", "appearance": {"items": [
    {"kind": "fill", "paint": {"type": "solid", "color": {"model": "rgb", "r": 0.9, "g": 0.2, "b": 0.3}}}]},
    "kind": {"type": "path", "path": {"subpaths": [{"closed": True, "anchors": [
        {"p": [10, 10]}, {"p": [30, 10]}, {"p": [30, 30]}, {"p": [10, 30]}]}]}}})
save(vc, "art.vectorcraft")
```

Then run `vectorcraft-cli info` on it when the tool is there, or open it in Crew to look.
