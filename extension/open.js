// The page a Jira issue link lands on: hands it to Crew, or loads it in the browser when Crew doesn't know the site.
const target = location.hash.slice(1);
const key = (target.match(/\/browse\/([A-Za-z][A-Za-z0-9_]*-\d+)/) || [])[1];
const browserUrl = target + (target.includes("?") ? "&" : "?") + "crew=no";
const text = document.getElementById("text");
document.getElementById("browser").href = browserUrl;

function leave() {
  // A link opened into a new tab: close it. A link opened over a page: go back to it.
  chrome.tabs.getCurrent(tab => {
    if (history.length > 1) history.back();
    else if (tab) chrome.tabs.remove(tab.id);
  });
}

if (!key) location.replace(browserUrl);
else chrome.runtime.sendMessage({ open: { url: target } }, result => {
  if (result === "opened") { text.textContent = `Opened ${key} in Crew`; leave(); }
  else if (result === "other") location.replace(browserUrl);
  else { text.textContent = `Starting Crew for ${key}…`; location.href = `crew://open/${key}`; }
});
