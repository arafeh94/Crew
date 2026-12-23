# Browser links (.browser)

A `.browser` file is a link that opens in Crew's browser, with what the page needs: headers on its requests, cookies,
local and session storage. Clicking it in the Git tab's Files opens the page in a tab beside the files; its menu has
**Open in browser** (again, with the file as it is now) and **Edit**. Keep it in the repository, where the team can
open it too (a `browser/` or `docs/` folder, or beside the app it opens).

It's JSON; `//` comments and trailing commas are allowed. Only `url` is required.

```json
{
  // The page to open. "localhost:5173" works too (http for local addresses, https otherwise).
  "url": "http://localhost:5173/admin",
  "title": "Admin, tenant acme",               // the tab's name (default: the file's name)

  // Sent with every request to the page's own origin, and to the origins in headerOrigins (an API beside the
  // front end). Never to the other sites the page loads from.
  "headers": { "X-Tenant": "acme", "Authorization": "Bearer <token>" },
  "headerOrigins": ["http://localhost:8000"],

  // Set before the page opens. domain defaults to the url's host, path to "/"; expires is seconds since 1970.
  "cookies": [
    { "name": "session", "value": "<value>", "httpOnly": true, "secure": false, "path": "/" }
  ],
  // or the short form: "cookies": { "session": "<value>", "locale": "en" }

  // Put in on the page's origin before its scripts run, on the first load.
  "localStorage": { "token": "<token>", "theme": "dark" },
  "sessionStorage": {}
}
```

## Making one

- Write it with your file tools into the repository, never through the browser.
- A token, password or session in it is committed with it: use a test account's, and say so in one line. Ask before
  putting a real person's credentials in a file others can read.
- To fill one from the developer's own session (they asked for it): read the page's cookies and storage with Crew's
  browser tool (`cookies`, `eval` of `localStorage`), then write the values here.
- Check it: the file must be valid JSON (comments aside), `url` http or https, header names without spaces or `:`,
  values on one line.
