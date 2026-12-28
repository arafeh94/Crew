# Bottom panel, current_tab and diffs over a terminal

## Intent

Work beside a terminal the way an IDE allows: a terminal (or any tab) sits in a panel under the page, and the agent in
it can see what the user has open above it. A diff the agent shows appears over its own terminal instead of taking the
user to another tab.

## Goals, non-goals, anti-goals

- Goal: any tab but Crew, Inbox and Settings moves to a bottom panel and back: right-click (Move to bottom panel / Move
  back to tabs) or drag between the strips (decided by the owner).
- Goal: terminals still open as normal tabs; only the panel's own + and ⌄ open them there (decided by the owner).
- Goal: `current_tab`, read only (decided by the owner): the tab area's tab and what it shows.
- Goal: `open_diff` from a Crew terminal's agent shows the diff as a layer over that terminal ("terminal level 0, diff
  level 1", the owner's words); its close goes back to the terminal, Open in tab makes it a tab.
- Non-goal: side panels (bottom only, decided by the owner); restoring docked non-terminal tabs after a restart.
- Anti-goal: Settings read out to an agent.

## Design (as built)

- **Panel** (`MainWindow.Dock.cs`): a second TabView under the pages with its own pages grid, a drag handle
  (`DockHandle`, height kept in `BottomPanelHeight`) and a – that hides it whole.
  The sidebar's panel button (`MainWindow.PanelButton.cs`) brings it back and says what runs or failed meanwhile. A docked tab stays in the main strip,
  hidden, with a stand-in tab in the panel (title and icon follow it). Everything that opens or finds a tab works
  unchanged: selecting a docked tab shows it in the panel and the tab area keeps its tab (`TrackMainSelection`).
  Its page moves between the two grids; widgets there hear shown/hidden from the panel.
- **Other panels** (`MainWindow.Panels.cs`): Agents and Database take the same place, one at a time (`_panelKind`, kept as
  `_dockHidden` is). Its list is `AgentsFeed`: `GitPage.LiveAgents` (events) and Relay's other tasks (polled, often only
  while it's open). `AgentQuestion` and `AgentDetail` are shared with the agents of an answer (`AgentsBlock`).
  `DatabasePanel` runs queries as a .sql file does (`SqlJob`, `SqlResultsView` with `inPanel`), in a Monaco box
  (`DocTools` "query"); its form is a run configuration's (`SqlConnectionForm`).
- **Dragging:** `CanDragTabs` on both strips; the tab rides in the drag data's properties. A drop zone shows at the
  bottom while a main tab is dragged; a panel tab dropped on the main strip goes back at that place, dropped off the
  panel (`TabDroppedOutside`) goes back at the end.
- **Which terminal asks:** each Crew terminal that gets Crew's tools has its own `--mcp-config`
  (`LocalState\crew-mcp-<id>.json`) adding `X-Crew-Terminal: <id>`; deleted with the terminal, leftovers on start.
  `/mcp` hands the header to `CrewMcp`, whose tools see it (`AsyncLocal`, set before each request's server starts).
- **Diff over a terminal:** `DiffPage.OverTerminal(…)` (the Pull Requests side panel's mode: Open in tab and close, at
  the tab's size) as a layer in `TerminalView`. Without the header, or when that terminal's tab is gone: a Diff tab.
- **current_tab:** the tab area's selected tab; when that is a terminal, the last other tab shown there. Issue: its key,
  and CrewMcp adds the issue and comments from Jira. Diff: the changed lines as Review with Claude reads them. Terminal:
  xterm.js's buffer (last 400 lines, wrapped lines joined), else the kept output without escape codes. Anything else:
  the page's text (text blocks, rich text, boxes, web pages' innerText; no password boxes), 60,000 characters at most.
