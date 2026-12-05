# In-app terminal

## Intent

Everything Crew runs in a terminal (agents started by Open with Claude and Run a command, merge commands, plain
cmd / PowerShell commands, runner functions from the PowerShell profile) opens as a tab inside Crew instead of a
separate console window, looking like part of Crew. A terminal never closes on its own.

## Goals, non-goals, anti-goals

- Goal: one Terminal tab per run, in Crew's tab bar, titled with the command; its icon says running / finished.
- Goal: a real terminal (Claude Code's full-screen UI works): Windows' pseudo-console (ConPTY) and xterm.js.
- Goal: Crew's palette (background, text, cursor, selection, the 16 ANSI colours), following theme changes.
- Non-goal: desktop apps (VS Code, Claude desktop): they stay separate windows. Free-form "new terminal" tabs.
- Anti-goal: a run cut off without warning: quitting asks first, an update waits for running terminals.

## Approaches

- **ConPTY + xterm.js in WebView2 (picked by the owner).** What Windows Terminal and VS Code use; xterm.js ships with
  Crew (no internet), served like the Diff view's Monaco at a virtual host.
- A plain text box reading stdout: no colours, no full-screen programs, Ctrl+C doesn't reach the program.
- Embedding a conhost / Windows Terminal window: not themable, fragile re-parenting.

## Design (as decided)

- **Tab:** "Title" header with a terminal glyph while running, a check (exit 0) or an error glyph after. When the
  program ends the tab stays, with a line "[exited with code N]" and a Run again button. Only the user closes it;
  closing a running one asks first.
- **Look:** palette colours mapped to xterm's theme (red Critical, green Success, yellow Warning, blue Info, magenta
  Review, bright variants the *Text colours), Cascadia Mono; re-sent when the theme changes.
- **Keys:** typing goes to the program; Ctrl+C copies when text is selected, otherwise reaches the program; Ctrl+V
  pastes; a click on a link opens it (http/https only).
- **Survives the window:** sessions live in a Crew service, not in the window. Closing the window hides Crew as today;
  a theme change rebuilds the window and its terminal tabs come back, with their output replayed (kept, capped).
- **Quit:** with terminals running, Quit (tray) shows Crew and asks "N terminals are running: quitting ends them".
- **Update:** with terminals running, Update doesn't start: it says it's waiting, and starts by itself when the last
  running terminal finishes.
- **Routing:** `ClaudeLauncher.Start`, `ClaudeLauncher.ThroughPowerShell` and `CommandRunner.Run` open a terminal
  tab instead of `Process.Start`. Run again rebuilds the launch (runner scripts are one-shot files).

## Left to the builder

- ConPTY P/Invoke in Crew.Core (`Terminal/PseudoConsole`), tested with a short cmd run.
- Output batching (~16 ms) from the read thread to the page; UTF-8 split across reads.
- Size of the kept output (about 2 MB per terminal).
