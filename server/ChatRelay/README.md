# Crew chat relay

A small server that brings Teams chat messages to Crew as they are sent. Microsoft Graph posts a change notification
here when a chat of a Crew user changes. Each Crew keeps a WebSocket open to the relay and hears only its own user's
notices. A notice holds no message text, only which chat changed; Crew then reads that chat from Graph itself.

Without a relay, Crew can only check Teams over and over (Settings → Microsoft → Teams chat → Delivery: **Checking**),
which Microsoft's rules for the Teams APIs discourage. One relay serves the whole organisation and costs nothing beyond
the machine it runs on.

## What it needs

- **A public HTTPS address with a publicly trusted certificate**, e.g. `https://chat-relay.example.com`. Graph won't
  post to plain HTTP, a self-signed certificate or a private address. Let's Encrypt is fine (Caddy or Cloudflare below).
- **Port 443 open from the internet**: Graph posts to it, and every Crew connects to the same address. Caddy also needs
  port 80 for its certificate. A Cloudflare Tunnel needs no open port at all.
- **A small machine**: one vCPU and 256 MB of memory (a local run used about 70 MB). Each open Crew is one idle
  WebSocket and each notice a few hundred bytes, so a few hundred users don't need more.
  Nothing is written to disk, so no volume, no database and no backup.
- **The company's tenant id and Crew's app registration id** (the Microsoft Entra IDs; see [IT setup](#it-setup)).

## Run it

With Docker, from the repository's root (the relay shares one file with Crew):

```sh
docker build -f server/ChatRelay/Dockerfile -t crew-chat-relay .
docker run -d --name crew-chat-relay --restart unless-stopped -p 127.0.0.1:8080:8080 \
  -e ChatRelay__TenantId=<tenant id> -e ChatRelay__ClientId=<Crew's application id> crew-chat-relay
```

Without Docker (.NET 8): `dotnet publish server/ChatRelay -c Release -o out`, then start `out/ChatRelay` with the same
two settings as environment variables and `ASPNETCORE_HTTP_PORTS=8080`.

It listens on plain HTTP; put HTTPS in front of it in one of these two ways.

**Caddy** (gets and renews a Let's Encrypt certificate by itself): point a DNS name at the machine, open ports 80
and 443, and use this `Caddyfile`:

```
chat-relay.example.com {
    reverse_proxy 127.0.0.1:8080
}
```

WebSockets go through `reverse_proxy` as they are.

**Cloudflare Tunnel** (no open port, for a domain on Cloudflare): `cloudflared tunnel create crew-chat-relay`, then
`cloudflared tunnel route dns crew-chat-relay chat-relay.example.com`, then run the tunnel with an ingress rule from
that hostname to `http://localhost:8080`. WebSockets work on every Cloudflare plan. (`cloudflared tunnel --url
http://localhost:8080` gives a random `trycloudflare.com` address that changes on every start: good for a test only.)

Check it: `https://chat-relay.example.com/health` answers `{"status":"ok","service":"crew-chat-relay",…}`.

**Give users the address.** In Crew: Settings → Microsoft → Teams chat → Delivery: **Relay**, paste the address, click
**Test**. The test signs in to the relay (Microsoft may show its window once) and toasts the result.

## IT setup

All in the Microsoft Entra admin center → **App registrations** → Crew's registration (the one Crew signs in with).

1. **Expose an API** → Application ID URI: **Add**, keep the default `api://<application id>` → **Save**.
2. **Add a scope**: name `ChatRelay.Listen`, who can consent **Admins and users**, a display name and description
   such as "Hear about your Teams chats through the Crew chat relay" → **Add scope**.
3. **Add a client application**: Crew's own application id, with `ChatRelay.Listen` ticked. Crew asks for this scope
   for itself, so no one is asked to consent to it.
4. **API permissions**: the Microsoft Graph delegated permission `Chat.ReadWrite` that Crew's chat already uses covers
   the notifications (`Chat.Read` would too). Where users may not consent themselves, **Grant admin consent**.

If the Application ID URI isn't the default, set `ChatRelay__AppIdUri` on the relay and the same URI with
`/ChatRelay.Listen` in Crew's `settings.json` as `TeamsChatRelayScope`.

Graph's notifications come from Microsoft's published ranges (`20.20.32.0/19`, `20.190.128.0/18`,
`20.231.128.0/19`, `40.126.0.0/18` as of December 2026). Don't limit port 443 to them: every Crew connects to the
same address.

## How it works

- `POST /graph/notify`, `POST /graph/lifecycle`: Graph's validation request gets its token back (text/plain, at once);
  notices are answered `202` at once and passed to their owner's sockets after.
- `/listen`: each Crew's WebSocket. It signs in with a Microsoft token for `api://<application id>/ChatRelay.Listen`,
  checked against Microsoft's published keys (issuer the tenant, audience Crew's registration, the scope present).
  The token's `oid` is the user. Crew then registers its Graph subscription ids, each with a hash of the subscription's
  secret (clientState). A notice reaches only the sockets of the user who registered its subscription, and only when
  its clientState matches. Nothing for anyone else.
- `GET /health`: `200` with the number of open sockets.

What it keeps, in memory only: each registered subscription id, the hash of its clientState, its user's id and when it
ends (three days at most). Notices for someone with no socket open are dropped; Crew catches up when it connects. A
restart forgets the registrations: every Crew connects again within seconds, registers again and catches up.

The log says what happened (a notice delivered or dropped, a socket opened or closed), never the people's ids, chat
ids or tokens; a user shows as the first 8 characters of a hash of their id.

## Settings

Environment variables (or the `ChatRelay` section of `appsettings.json`):

| Setting | Default | |
|---|---|---|
| `ChatRelay__TenantId` | required | The company's Microsoft Entra tenant id |
| `ChatRelay__ClientId` | required | Crew's app registration (application) id |
| `ChatRelay__AppIdUri` | `api://<ClientId>` | When the Application ID URI isn't the default |
| `ChatRelay__Scope` | `ChatRelay.Listen` | The scope Crew's token must carry |
| `ChatRelay__MaxSocketsPerUser` | 5 | Open sockets per person (one per Crew) |
| `ChatRelay__MaxSockets` | 2000 | Open sockets in all |
| `ChatRelay__MaxSubscriptionsPerUser` | 10 | Registered subscriptions per person |
| `ChatRelay__MaxBodyBytes` | 1048576 | The largest post from Graph |
| `ChatRelay__MaxQueuedPerSocket` | 256 | Notices waiting for one socket before the oldest go |
| `ChatRelay__IdleSeconds` | 120 | A silent socket is closed (Crew pings every 30 s) |

## Tests

`dotnet test server\ChatRelay.Tests` (in-memory server and sockets; nothing calls Microsoft).
