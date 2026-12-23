# Spreadsheets (.xlsx, .xlsm, .xls, .ods)

`.xlsx` is GridCraft's own format and Excel's: a ZIP of XML parts. Crew shows every sheet as a grid, one tab per sheet,
with each cell's value. Read and write workbooks with **openpyxl** (`pip install openpyxl`); no spreadsheet app needs
to be installed. Never write CSV text into a file named `.xlsx`: it doesn't open.

## Reading

```python
from openpyxl import load_workbook

wb = load_workbook("book.xlsx", data_only=True)    # data_only: the values the last save calculated
for ws in wb.worksheets:
    print(ws.title, ws.dimensions)                 # "Sales A1:F120"
    for row in ws.iter_rows(min_row=1, max_row=5, values_only=True):
        print(row)
```

- Without `data_only=True` a formula cell gives its formula (`"=SUM(B2:B9)"`); with it, the value saved with the file
  (`None` when no app calculated it yet). Read both when you need to explain a number.
- Big sheets: `load_workbook(path, read_only=True)` and stream rows; don't print the whole sheet into the conversation:
  report its size, its header row and what you looked for.
- `.xls` (Excel 97-2003) needs `xlrd`; `.ods` needs `pandas.read_excel(path, engine="odf")` (`pip install odfpy`).
  Write changes to a new `.xlsx` rather than back to those formats, and say so.

## Changing a workbook

```python
from openpyxl import load_workbook
from openpyxl.styles import Font, PatternFill, Alignment
from openpyxl.utils import get_column_letter

wb = load_workbook("book.xlsx")                    # NOT data_only: that would drop every formula on save
ws = wb["Sales"]
ws["F1"] = "Total"
ws["F1"].font = Font(bold=True)
for r in range(2, ws.max_row + 1):
    ws[f"F{r}"] = f"=SUM(B{r}:E{r})"
    ws[f"F{r}"].number_format = "#,##0.00"
ws.column_dimensions[get_column_letter(6)].width = 14
ws.freeze_panes = "A2"
wb.save("book.xlsx")
```

- Keep the user's formulas: load without `data_only` before saving.
- openpyxl doesn't calculate formulas. A new formula has no value until GridCraft or Excel opens and saves the book;
  Crew then shows the formula itself (`=SUM(B2:E2)`) in grey. When the user needs the numbers now, also write the
  value you computed in Python into a cell beside it, or compute it in Python and write values only, and say which.
- Keep styles, merged cells (`ws.merge_cells("A1:D1")`), number formats, column widths and frozen panes as they were;
  change only what was asked.
- `.xlsm` keeps its macros only with `load_workbook(path, keep_vba=True)`.
- New sheet: `wb.create_sheet("Summary")`; new book: `from openpyxl import Workbook; wb = Workbook()`.
- Charts: `openpyxl.chart` (`BarChart`, `LineChart`, `Reference`); Crew's grid doesn't draw charts, so describe
  what you added.

## Checking your work

Open the saved file again with `load_workbook(..., data_only=False)` and print the cells you changed. Crew shows the
new values in Files as soon as the file is saved.

## With GridCraft installed (optional)

GridCraft (ArtCraft's spreadsheet app) opens and saves the same `.xlsx` and calculates every formula. When
`gridcraft-cli` is on this PC its `commands` list shows what it can run headlessly (recalculating and saving a book).
Nothing above needs it.
