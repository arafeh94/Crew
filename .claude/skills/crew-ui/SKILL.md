---
name: crew-ui
description: Rules for changing anything people see in Crew - WinUI pages, controls, toasts, widget pages (WidgetGallery HTML/CSS). Use before modifying or adding UI in Crew, however small (a button, an icon, a message, a layout tweak).
---

# Changing Crew's UI

1. **Load the design skill first: `ui-ux-pro-max`.** Install it once if it's missing:
   `npx skills add nextlevelbuilder/ui-ux-pro-max-skill@ui-ux-pro-max -g -a claude-code -y`. Search it for the change
   at hand, one concern per query: `--stack winui` for the app (`src/Crew.App`), `--domain ux` (or `icons`, `color`,
   `typography`) for widget pages, which are plain HTML/CSS. Read its `references/pro-rules.md` checklist before
   handing UI over. Its results are advice: Crew's own look, the user's words and the rules below win wherever they
   differ.
2. **Same job, same component. No exceptions.** Before building or changing any control, search the app for every
   other place that does the same thing (the same action, the same choice, the same kind of data). They must all be
   ONE shared component: same look, same options, same behaviour. If they aren't yet, merging them into one shared
   component is part of your change, not a follow-up. Never add a second version of something that exists, and never
   change one copy without changing all of them. The owner has had to repeat this many times: treat a duplicate as a
   bug.
3. **Follow the UI rules and shared components in [`AGENTS.md`](../../../AGENTS.md)**: one palette from the theme,
   short buttons, skeletons while loading, the shared pickers and cards.
4. **Messages are toasts** (`WindowHelpers.Toast`; errors with `error: true`). No status or "✓ done" line left on the
   page after a click.
5. **Align and size on purpose.** An inline icon button sits on the text's line, centred on it, smaller than the text
   it edits.
6. **Update in place; never redraw everything.** Before writing a `Render()` that clears a panel and builds every
   item again, stop: keep one element per item by id (built once), re-arrange the kept elements for a filter or tab
   switch, change one element's properties for a state change, and build only new items. Also: no reading the
   database or settings file again for a tab switch, and no rebuild when the result is the same. Log a `timing:` line
   (`Log.Write`) for heavy draws. The Inbox (`InboxPage._rows`) is the pattern.
7. **Look at it before calling it done.** Widget pages: render them headless (Playwright, `channel="msedge"`) and check
   a screenshot. WinUI: build it, and say plainly that it wasn't seen in the running app. Agents never drive the mouse
   or keyboard on someone's PC to test.
