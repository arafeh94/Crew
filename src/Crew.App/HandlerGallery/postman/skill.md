# Postman collections (.postman, .postman_collection.json)

Crew opens Postman collections in its Postman viewer: the developer sends each request, runs a folder or the whole
collection, and reads the response, the tests and the console there, as in the Postman app. The file is a Postman
**Collection v2.1** JSON document (`info.schema`:
`https://schema.getpostman.com/json/collection/v2.1.0/collection.json`), whatever its extension. Edit it as JSON and
keep it valid: the viewer reads it again on every change.

## The shape

- `info` (`name`, `schema`), `item` (the tree), `variable` (`[{key, value}]`), `auth`, `event` (scripts).
- A folder is `{name, item: [...], auth?, event?}`; a request is `{name, request: {...}, event?}`.
- `request`: `method`, `header` (`[{key, value, disabled?}]`), `url`, `body`, `auth`.
- `url`: write both `raw` and its parts, as Postman does:
  `{"raw": "{{baseUrl}}/users/:id?page=1", "host": ["{{baseUrl}}"], "path": ["users", ":id"], "query": [{"key": "page", "value": "1"}], "variable": [{"key": "id", "value": "42"}]}`.
  A disabled query parameter is only in `query` (`"disabled": true`), not in `raw`.
- `body.mode`: `raw` (with `options.raw.language`: `json`, `text`, `xml`, `html`, `javascript`), `urlencoded`,
  `formdata` (text fields only: Crew doesn't send files) or `graphql` (`{query, variables}` with `variables` a JSON
  string).
- `auth.type`: `bearer` (`token`), `basic` (`username`, `password`), `apikey` (`key`, `value`, `in`: header or query),
  `noauth`, or no `auth` to inherit it from the folder, then the collection. Each setting is `{key, value, type: "string"}`.
- Scripts: `event: [{listen: "prerequest" | "test", script: {type: "text/javascript", exec: ["line", "line"]}}]` on the
  collection, a folder or a request. They run collection first, then folders, then the request.

## Variables

`{{name}}` anywhere in the URL, headers, body and auth. Looked up nearest first: what a script set with
`pm.variables`, the environment the developer picked, the collection's `variable`, then globals. Dynamic ones:
`{{$guid}}`, `{{$timestamp}}`, `{{$isoTimestamp}}`, `{{$randomInt}}`, `{{$randomEmail}}`… Environments are separate
files the viewer finds beside the collection and in the folders above it: `<name>.postman_environment.json`
(`{"name": "Dev", "values": [{"key": "baseUrl", "value": "…", "enabled": true}]}`). Never put real secrets
(tokens, passwords) in a collection or an environment in the repository: use a variable and say which one to set.

## Scripts Crew runs

`pm.test(name, fn)`, `pm.expect(x)` (chai: `to.equal`, `eql`, `include`, `property`, `be.a("array")`, `above`,
`below`, `match`, `oneOf`, `.not`…), `pm.response.to.have.status(200)`, `pm.response.code`, `.status`, `.json()`,
`.text()`, `.headers.get(name)`, `.responseTime`; `pm.environment`, `pm.collectionVariables`, `pm.globals`,
`pm.variables` (`get`, `set`, `unset`, `has`); `pm.request` (`url`, `method`, `headers.upsert/remove`) in pre-request
scripts; `pm.execution.setNextRequest(name)` in the runner; `console.log`. There is no `pm.sendRequest` and no
`require` other than `chai`: don't use them.

## Requests go out from Crew

Crew sends them, not a browser, so CORS doesn't apply; redirects are followed and cookies kept while Crew runs. When the
developer asks you why a request failed, the prompt carries what they saw (status, body, failed tests); change the
collection, not the API, unless they ask for that.
