# draw.io diagrams (.drawio, .dio)

Crew shows draw.io (diagrams.net) files with draw.io's own viewer: every page, on white paper as draw.io shows it,
with ‹ › between pages, zoom and **Save SVG** / **Save PNG**. Nobody edits the drawing in Crew: to change a diagram,
change the file's XML (or the developer opens it in draw.io).

## The file

A `.drawio` is XML: `<mxfile>` holding one `<diagram name="...">` per page, each holding an `<mxGraphModel>`. Write
it **uncompressed** (the model as XML inside `<diagram>`, as below) so it can be read and diffed; Crew also reads
pages draw.io packed (deflated and base64), but don't write those. Read such a page by inflating it: base64, raw
deflate, then URL-decode.

```xml
<mxfile>
  <diagram id="flow" name="Flow">
    <mxGraphModel>
      <root>
        <mxCell id="0"/>
        <mxCell id="1" parent="0"/>
        <mxCell id="open" value="Open issue" style="rounded=1;whiteSpace=wrap;html=1;fillColor=#dae8fc;strokeColor=#6c8ebf;" vertex="1" parent="1">
          <mxGeometry x="40" y="40" width="120" height="50" as="geometry"/>
        </mxCell>
        <mxCell id="ask" value="Has a branch?" style="rhombus;whiteSpace=wrap;html=1;" vertex="1" parent="1">
          <mxGeometry x="220" y="25" width="130" height="80" as="geometry"/>
        </mxCell>
        <mxCell id="e1" style="edgeStyle=orthogonalEdgeStyle;html=1;" edge="1" parent="1" source="open" target="ask">
          <mxGeometry relative="1" as="geometry"/>
        </mxCell>
      </root>
    </mxGraphModel>
  </diagram>
</mxfile>
```

## Rules that keep it drawing

- Cells `0` (root) and `1` (layer, `parent="0"`) come first; every shape and edge has `parent="1"` (or a group's or
  container's id). Ids are unique on their page.
- A shape: `vertex="1"` and `<mxGeometry x y width height as="geometry"/>`, in pixels, y down. **draw.io doesn't lay
  anything out**: give every shape its own position, leaving room between them (about 40 px).
- An edge: `edge="1"`, `source` and `target` ids, and `<mxGeometry relative="1" as="geometry"/>`. Its label is its
  `value`.
- `value` is text in an attribute: escape `&` `<` `>` `"` (`&amp;` `&lt;` `&gt;` `&quot;`). With `html=1` in the
  style it may hold escaped HTML (`&lt;b&gt;Title&lt;/b&gt;&lt;br&gt;detail`).
- Styles are `key=value;` pairs: shapes (`rounded=1`, `ellipse`, `rhombus`, `shape=cylinder3`, `swimlane`),
  `fillColor`, `strokeColor`, `fontColor`, `fontSize`, `dashed=1`, edges (`edgeStyle=orthogonalEdgeStyle`,
  `endArrow=block`). Colours are for a **white page**.
- Vendor icons (`shape=mxgraph.aws4.*`, `mxgraph.azure.*`, `mxgraph.cisco.*` …) draw, but Crew's viewer fetches their
  icon sets from diagrams.net the first time; basic shapes need nothing.
- Several pages: one `<diagram>` each, with a `name`.

## When it doesn't draw

The Preview says why: XML that doesn't parse (a tag left open, an unescaped `&` or `<` in a `value`), a root that isn't
`<mxfile>` or `<mxGraphModel>`, a page that can't be read, or a page with nothing on it.
