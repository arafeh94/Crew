---
name: crew-ui
description: Rules for changing anything people see in Crew - WinUI pages, controls, toasts, widget pages (WidgetGallery HTML/CSS). Use before modifying or adding UI in Crew, however small (a button, an icon, a message, a layout tweak).
---

# Changing Crew's UI

1. **Load a design skill first.** Use `frontend-design` (from the `claude-plugins-official` marketplace). If it isn't
   installed, read its `SKILL.md` from the marketplace folder
   (`~/.claude/plugins/marketplaces/claude-plugins-official/plugins/frontend-design/skills/frontend-design/SKILL.md`)
   and follow it. Crew's own look and the rules below win wherever they differ.
2. **Follow the UI rules and shared components in [`AGENTS.md`](../../../AGENTS.md)**: one palette from the theme,
   short buttons, skeletons while loading, the shared pickers and cards.
3. **Messages are toasts** (`WindowHelpers.Toast`; errors with `error: true`). No status or "✓ done" line left on the
   page after a click.
4. **Align and size on purpose.** An inline icon button sits on the text's line, centred on it, smaller than the text
   it edits.
5. **Look at it before calling it done.** Widget pages: render them headless (Playwright, `channel="msedge"`) and check
   a screenshot. WinUI: build it, and say plainly that it wasn't seen in the running app. Agents never drive the mouse
   or keyboard on someone's PC to test.
