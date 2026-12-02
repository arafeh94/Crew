// Adds a "Crew" button next to the status button of Jira's issue view (full page and the board's side view).
const KEY = /^[A-Za-z][A-Za-z0-9_]*-\d+$/;
const STATUS = '[data-testid="issue-field-status.ui.status-view.status-button.status-button"]';
const WRAPPER = '[data-testid="issue.views.issue-base.foundation.status.status-field-wrapper"]';
const BREADCRUMB = '[data-testid="issue.views.issue-base.foundation.breadcrumbs.current-issue.item"]';

function issueKey(view) {
  const crumb = view?.querySelector(BREADCRUMB)?.textContent?.trim();
  if (crumb && KEY.test(crumb)) return crumb.toUpperCase();
  const u = new URL(location.href);
  const selected = u.searchParams.get("selectedIssue");
  if (selected && KEY.test(selected)) return selected.toUpperCase();
  const browse = u.pathname.match(/\/browse\/([A-Za-z][A-Za-z0-9_]*-\d+)/);
  return browse ? browse[1].toUpperCase() : null;
}

function button() {
  const b = document.createElement("button");
  b.type = "button";
  b.dataset.crew = "open";
  b.style.cssText = [
    "display:inline-flex", "align-items:center", "gap:6px", "height:32px", "padding:0 10px", "margin-left:8px",
    "border:1px solid var(--ds-border, #dfe1e6)", "border-radius:var(--ds-border-radius-100, 4px)",
    "background:var(--ds-background-neutral-subtle, transparent)", "color:var(--ds-text, #172b4d)",
    "font:inherit", "font-weight:500", "cursor:pointer", "vertical-align:middle",
  ].join(";");
  const img = document.createElement("img");
  img.src = chrome.runtime.getURL("icon.png");
  img.width = img.height = 16;
  const label = document.createElement("span");
  label.textContent = "Crew";
  b.append(img, label);
  b.addEventListener("mouseenter", () => b.style.background = "var(--ds-background-neutral-subtle-hovered, #091e420f)");
  b.addEventListener("mouseleave", () => b.style.background = "var(--ds-background-neutral-subtle, transparent)");
  b.addEventListener("click", e => {
    e.preventDefault();
    e.stopPropagation();
    const view = b.closest('[data-testid*="issue-view"], [role="dialog"], main') || document;
    const key = issueKey(view);
    if (!key) return;
    label.textContent = "Opening…";
    chrome.runtime.sendMessage({ open: { key }, key, launch: true }, result => {
      label.textContent = result === "other" ? "Not in Crew" : "Crew";
      if (result === "other") setTimeout(() => label.textContent = "Crew", 1500);
    });
  });
  return b;
}

function addButtons() {
  for (const status of document.querySelectorAll(STATUS)) {
    const anchor = status.closest(WRAPPER) || status;
    if (anchor.nextElementSibling?.dataset?.crew) continue;
    anchor.after(button());
  }
}

let queued = false;
new MutationObserver(() => {
  if (queued) return;
  queued = true;
  requestAnimationFrame(() => { queued = false; addButtons(); });
}).observe(document.body, { childList: true, subtree: true });
addButtons();
