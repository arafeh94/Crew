// Chrome/Edge run this as a service worker (config.js loaded here); Firefox loads config.js first itself.
if (typeof importScripts === "function" && !self.CREW_PORT) importScripts("config.js");

// Jira issue pages (https://<site>.atlassian.net/browse/KEY-1) go to open.html, which hands them to Crew.
// Links Crew itself sends to the browser carry "crew=no" and load normally.
const rules = () => [
  {
    id: 1, priority: 2,
    action: { type: "allow" },
    condition: { urlFilter: "crew=no", resourceTypes: ["main_frame"] },
  },
  {
    id: 2, priority: 1,
    action: { type: "redirect", redirect: { regexSubstitution: chrome.runtime.getURL("open.html") + "#\0" } },
    condition: {
      regexFilter: "^https://[^/]+\.atlassian\.net/browse/[A-Za-z][A-Za-z0-9_]*-[0-9]+([/?#].*)?$",
      resourceTypes: ["main_frame"],
    },
  },
];

async function install() {
  const old = await chrome.declarativeNetRequest.getDynamicRules();
  await chrome.declarativeNetRequest.updateDynamicRules({ removeRuleIds: old.map(r => r.id), addRules: rules() });
}

chrome.runtime.onInstalled.addListener(install);
chrome.runtime.onStartup.addListener(install);

// Asks Crew's Local API to open an issue. "opened" | "other" (not this Crew's Jira site) | "offline".
async function openInCrew(body) {
  try {
    const r = await fetch(`http://127.0.0.1:${self.CREW_PORT}/api/open`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    });
    return r.ok ? "opened" : "other";
  } catch {
    return "offline";
  }
}

chrome.runtime.onMessage.addListener((msg, sender, reply) => {
  if (!msg?.open) return;
  openInCrew(msg.open).then(async result => {
    // Crew not running: start it through crew://open/KEY (the browser asks first).
    if (result === "offline" && msg.key && sender.tab?.id != null && msg.launch)
      await chrome.tabs.update(sender.tab.id, { url: `crew://open/${msg.key}` });
    reply(result);
  });
  return true; // reply comes later
});
