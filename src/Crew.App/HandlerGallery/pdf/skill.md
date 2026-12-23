# PDF documents (.pdf)

Crew shows a PDF in the browser's own PDF viewer: every page, its text, links, form fields and comments. Read and
change PDFs with **pypdf** (`pip install pypdf`); no PDF app needs to be installed. A PDF isn't a text format:
never write text or Markdown into a file named `.pdf`.

## Reading

```python
from pypdf import PdfReader

r = PdfReader("paper.pdf")
print(len(r.pages), r.metadata)                    # page count, title, author
print(r.pages[2].extract_text())                   # page 3's text, in reading order
fields = r.get_fields() or {}                      # form fields: name -> {"/V": value, ...}
print({k: v.get("/V") for k, v in fields.items()})
outline = r.outline                                # bookmarks
```

- Read only the pages you need; report a long PDF by its outline and the pages you looked at.
- Scanned pages have no text (`extract_text()` gives ""): say so instead of guessing what they show.
- Encrypted: `r.decrypt("password")` with the password the user gives; never guess one.

## Changing a PDF

Write the result to the same file only when asked to change it; otherwise to a new name beside it.

```python
from pypdf import PdfReader, PdfWriter

r = PdfReader("report.pdf")
w = PdfWriter()
for i, page in enumerate(r.pages):
    if i == 4:
        continue                                   # delete page 5
    if i == 0:
        page.rotate(90)                            # rotate page 1
    w.add_page(page)
w.add_metadata({"/Title": "Q3 report"})
w.add_outline_item(title="Summary", page_number=0) # a bookmark to page 1
with open("report-edited.pdf", "wb") as f:
    w.write(f)
```

- Combine: `w = PdfWriter(); w.append("a.pdf"); w.append("b.pdf", pages=(0, 3)); w.write("combined.pdf")`.
- Fill a form: `w = PdfWriter(clone_from="form.pdf")`, then
  `w.update_page_form_field_values(w.pages[0], {"Name": "Dana"}, auto_regenerate=False)`, then write.
- Passwords: `w.encrypt(user_password="...", owner_password="...")` only when asked.
- Add a comment: `from pypdf.annotations import FreeText` (or `Text` for a note), then
  `w.add_annotation(page_number=0, annotation=FreeText(text="Check this", rect=(50, 700, 250, 740)))`.
- Change the words on a page: pypdf can't reflow text. Make the PDF again from its source (a `.docx`, Markdown or
  HTML), or put a white box and the new text over the old with an overlay page (`page.merge_page(overlay)`, the
  overlay drawn with `reportlab`), and say which you did.
- Make a new PDF from scratch with `reportlab` (`pip install reportlab`) or from HTML with a headless browser's
  print to PDF.

## Checking your work

Open the result again with `PdfReader`: check the page count and `extract_text()` of the pages you changed. Crew shows
the new file in Files as soon as it is saved.

## With PdfCraft installed (optional)

PdfCraft (ArtCraft's PDF workbench) does all of this headlessly when `pdfcraft-cli` is on this PC:
`pdfcraft-cli info file.pdf`, `pdfcraft-cli text file.pdf --page 3`,
`pdfcraft-cli edit in.pdf --rotate 1,2:90 --delete 5 --out out.pdf`, `pdfcraft-cli combine a.pdf b.pdf --out c.pdf`,
and `pdfcraft-cli tools` lists every tool it can `run`. Nothing above needs it.
