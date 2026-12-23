# Word documents (.docx)

`.docx` is WordCraft's own format and Word's: a ZIP of XML parts (`word/document.xml` holds the body). Crew shows it as
a page of headings, paragraphs, lists, tables and pictures. Read and write documents with **python-docx**
(`pip install python-docx`); no word processor needs to be installed. Never write Markdown or HTML into a file named
`.docx`: it doesn't open.

## Reading

```python
from docx import Document

doc = Document("report.docx")
for p in doc.paragraphs:
    if p.text.strip():
        print(p.style.name, "|", p.text)           # "Heading 1 | Results"
for t in doc.tables:
    for row in t.rows:
        print([c.text for c in row.cells])
```

Headers and footers: `doc.sections[0].header.paragraphs`. Comments and tracked changes aren't in python-docx's
model: unzip and read `word/comments.xml`, or `w:ins` / `w:del` in `word/document.xml`, when asked about them.
Report long documents by their headings and the parts you looked for; don't paste the whole text back.

## Changing a document

```python
from docx import Document
from docx.shared import Pt, Inches, RGBColor
from docx.enum.text import WD_ALIGN_PARAGRAPH

doc = Document("report.docx")
doc.add_heading("Next steps", level=1)
p = doc.add_paragraph("Ship the beta by ")
run = p.add_run("Friday")
run.bold = True
doc.add_paragraph("Book the review", style="List Bullet")
table = doc.add_table(rows=1, cols=3)
table.style = "Table Grid"
for cell, text in zip(table.rows[0].cells, ["Task", "Owner", "Due"]):
    cell.text = text
doc.add_picture("chart.png", width=Inches(5))
doc.save("report.docx")
```

- Edit text in place by its runs, so formatting stays: `run.text = run.text.replace("2025", "2026")`. Setting
  `p.text` replaces every run of the paragraph with one plain run and loses bold, links and colours.
- A phrase split over several runs: join the runs' text, find it, then rewrite the first run and empty the others.
- Insert a paragraph after another: `new = p.insert_paragraph_before(...)` on the next paragraph, or build the XML
  (`p._p.addnext(...)`).
- Use the document's own styles (`doc.styles`) instead of direct formatting; "Heading 1-9", "List Bullet",
  "List Number", "Table Grid" exist in most documents.
- A new document: `Document()`, then save it under the name the user wants.
- Keep everything you weren't asked to change: sections, headers, footers, page size and margins.

## Checking your work

Open the saved file again and print the paragraphs you changed. Crew shows the new text in Files as soon as the file is
saved; it doesn't draw page breaks, headers or footers, so mention changes to those.

## With WordCraft installed (optional)

WordCraft (ArtCraft's word processor) reads and writes the same `.docx`. When `wordcraft-cli` is on this PC:
`wordcraft-cli text report.docx` prints the body, `wordcraft-cli inspect report.docx` its structure as JSON, and
`wordcraft-cli convert report.docx report.pdf` exports a PDF. Nothing above needs it.
