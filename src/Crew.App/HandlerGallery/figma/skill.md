# Figma files (.fig)

A `.fig` is Figma's own binary format, saved by Figma's "Save local copy" (a ZIP, or bytes starting `fig-kiwi`).
**You can't write one**: there is no text form of it. Crew shows `.fig` files and keeps their comments beside them,
in `<name>.fig.comments.json`; the `.fig` itself is never changed.

## Asked to make or fix a design

Make a FigCraft design (`.figcraft`) instead and say so in one line: Crew shows it, FigCraft edits it, and it has
what Figma has (pages, frames, components, auto layout, styles, variables, comments). Read the FigCraft skill first
(get_file_skill "figcraft", or the FigCraft skill file in the list of file skills).

Never write a text file named `.fig`. A file starting `#FIG 3.2` is an **Xfig** drawing, an unrelated 1980s format
that Crew doesn't show.

## Reading one

With FigCraft installed (`C:\Program Files\ArtCraft\FigCraft\figcraft-cli.exe`):

- `figcraft-cli info design.fig`: its pages, frames and layer counts, and what wasn't imported.
- `figcraft-cli convert design.fig design.json`: the whole design as FigCraft JSON you can read (layers, text,
  colours as 0–1 numbers). Put it outside the repository, or delete it after.
- `figcraft-cli render design.fig --out design.png`: a picture of the current page.
- `figcraft-cli convert design.fig design.figcraft`: a FigCraft copy to edit, when asked to change the design.

Without it, don't try to decode the bytes yourself: say what you can't read and ask for the frame or a screenshot.
