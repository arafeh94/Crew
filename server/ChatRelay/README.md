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
  -e ChatRelay__TenantId=<tenant id> -e ChatRelay__ClientId=<Crew's application id> \
  -e ChatRelay__TrustedProxies=172.17.0.1 crew-chat-relay
```

In Docker the proxy reaches the relay from the bridge's gateway (`172.17.0.1` on the default bridge; `docker network
inspect bridge` shows it), not from `127.0.0.1`: `TrustedProxies` must name it, or every client looks like one address
to the [limits](#limits).

Without Docker: see [Deploying](#deploying) (a systemd service on `http://127.0.0.1:8080`).

It listens on plain HTTP; put HTTPS in front of it in one of these two ways.

**Caddy** (gets and renews a Let's Encrypt certificate by itself): point a DNS name at the machine, open ports 80
and 443, and use this `Caddyfile`:

```
chat-relay.example.com {
    reverse_proxy 127.0.0.1:8080
}
```

WebSockets go through `reverse_proxy` as they are. Caddy sets `X-Forwarded-For` to the client's address (it drops one
sent by the client), and the relay takes it only from `127.0.0.1` and `::1`.

**Cloudflare Tunnel** (no open port, for a domain on Cloudflare): `cloudflared tunnel create crew-chat-relay`, then
`cloudflared tunnel route dns crew-chat-relay chat-relay.example.com`, then run the tunnel with an ingress rule from
that hostname to `http://localhost:8080`. WebSockets work on every Cloudflare plan. (`cloudflared tunnel --url
http://localhost:8080` gives a random `trycloudflare.com` address that changes on every start: good for a test only.)

Check it: `https://chat-relay.example.com/health` answers `{"status":"ok","service":"crew-chat-relay","version":"1.0.0+<commit>"}`
(the commit it was built from).

**Give users the address.** Crew has the company's relay built in (`TeamsClock.DefaultChatRelayUrl`, the default
delivery): another relay is pasted in Settings → Microsoft → Teams chat → Delivery: **Relay**, then **Test**. The test
signs in to the relay (Microsoft may show its window once) and toasts the result.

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
`/ChatRelay.Listen` in Crew's `settings.json` as `TeamsChatRelayScope`. If the relay's API is a registration of its own
(not Crew's), set `ChatRelay__ClientId` to that one and `ChatRelay__AllowedClientIds` to Crew's application id: the
relay takes only tokens that Crew itself asked for.

Graph's notifications come from Microsoft's published ranges (`20.20.32.0/19`, `20.190.128.0/18`,
`20.231.128.0/19`, `40.126.0.0/18` as of December 2026). Don't limit port 443 to them: every Crew connects to the
same address.

## How it works

- `POST /graph/notify`, `POST /graph/lifecycle`: Graph's validation request gets its token back (text/plain, at once);
  notices are answered `202` at once and passed to their owner's sockets after.
- `/listen`: each Crew's WebSocket. It signs in with a Microsoft token for `api://<application id>/ChatRelay.Listen`,
  checked against Microsoft's published keys (issuer the tenant, audience Crew's registration, the scope present, and
  asked for by Crew itself: the token's `azp`, or `appid` in a v1 token, is Crew's application id). The token's `oid` is
  the user. Crew then registers its Graph subscription ids, each with a hash of the subscription's secret
  (clientState). A registration is that user's own: someone else registering the same id (say, a colleague who learnt
  it) never blocks it. A notice reaches the sockets of each user who registered its subscription with the hash of the
  notice's clientState, so only the subscription's owner. Nothing for anyone else.
- `GET /health`: `200` with the service name and version (its commit); the counts of sockets, users and subscriptions
  only with `HealthDetails` on.

What it keeps, in memory only: each registration (subscription id, the hash of its clientState, its user's id, and
when it ends: three days at most). Notices for someone with no socket open are dropped; Crew catches up when it
connects. A restart forgets the registrations: every Crew connects again within seconds, registers again and catches up.

Microsoft's signing keys are read again every 12 hours, and when a token names a key the relay hasn't seen (Microsoft
rolled its keys early), at most once every 5 minutes, so forged tokens can't make the relay hammer Microsoft. The last
keys that worked stay in use while Microsoft can't be reached.

A socket is closed after `MaxSocketMinutes` (8 hours, less up to a tenth at random so Crews that connected together
don't come back together), whatever its sign-in says. The close asks for a new connection (`1001`, `reconnect`): Crew
connects again at once and stays connected in its settings. Crews from before this close show a drop for a second.

The log says what happened (one line per Graph post with its counts, a socket opened or closed), never the people's
ids, chat ids or tokens. A user shows as 8 hex digits of an HMAC of their id with a key made at each start: the same
user has the same name for a whole run, and a name can't be matched to the tenant's users nor to another run's log.
A Graph post that delivered nothing (a flood of made-up notices) logs at Debug, which the default log level leaves out.
So does each thing the relay turns away (a Graph post or socket connect over a [limit](#limits), a socket without a good
sign-in): instead, one line a minute, when there was any, counts them by reason (`refused in the last minute: …`), with
no addresses or ids. Graph's notices arriving late with that line in the log means Graph is being held up by
`GraphPostsPerMinute`.

### Limits

Graph's posts and socket connects are limited per client address (an IPv6 client per /64): over the limit the relay
answers `429` with `Retry-After`, and Crew shows "The chat relay is busy" and tries again. The client address is the
connection's, or the `X-Forwarded-For` set by a proxy in `TrustedProxies` (Caddy or cloudflared on the same machine):
anyone else's `X-Forwarded-For` is ignored, so a client can't make itself a new address. An office behind one NAT is
one address for `ConnectsPerMinute`: raise it for a big office (after a relay restart every Crew connects within
seconds). A post holds at most `MaxBodyBytes` and only its first `MaxNoticesPerPost` notices are read (Graph's batches
are far smaller); Kestrel takes `MaxConnections` connections at once (a socket stops counting once it is upgraded;
`MaxSockets` limits those).

Socket connects refused for their sign-in are also capped for all addresses together (`RefusedConnectsPerMinute`): a
client with many addresses (a routed IPv6 /48 holds 65,536 /64s) gets past the per-address limit, but once the minute's
refused connects are spent every connect gets `429` until the minute ends, before its token is read or an address is
noted. Crews already connected stay connected; a Crew connecting then waits and tries again. Signed-in connects never
count towards it, so a relay restart that brings every Crew back at once doesn't touch it. It can't be below
`ConnectsPerMinute` (one address alone can't spend it).

The relay's responses carry no `Server` header; `/health`'s version names the build on purpose (to check a deploy).

## Settings

Environment variables (or the `ChatRelay` section of `appsettings.json`):

| Setting | Default | |
|---|---|---|
| `ChatRelay__TenantId` | required | The company's Microsoft Entra tenant id |
| `ChatRelay__ClientId` | required | Crew's app registration (application) id |
| `ChatRelay__AppIdUri` | `api://<ClientId>` | When the Application ID URI isn't the default |
| `ChatRelay__Scope` | `ChatRelay.Listen` | The scope Crew's token must carry |
| `ChatRelay__AllowedClientIds` | empty | Other apps (application ids, comma separated) whose tokens are taken besides Crew's |
| `ChatRelay__MaxSocketsPerUser` | 5 | Open sockets per person (one per Crew) |
| `ChatRelay__MaxSockets` | 2000 | Open sockets in all |
| `ChatRelay__MaxSubscriptionsPerUser` | 10 | Registered subscriptions per person |
| `ChatRelay__MaxBodyBytes` | 262144 | The largest post from Graph (256 KB) |
| `ChatRelay__MaxNoticesPerPost` | 100 | Notices read from one post; the rest are left |
| `ChatRelay__GraphPostsPerMinute` | 1200 | Posts to `/graph/*` per client address and minute |
| `ChatRelay__ConnectsPerMinute` | 120 | Socket connects per client address and minute, signed in or not |
| `ChatRelay__RefusedConnectsPerMinute` | 1200 | Socket connects refused for their sign-in per minute, all addresses together; past it every connect waits for the next minute (at least `ConnectsPerMinute`) |
| `ChatRelay__TrustedProxies` | `127.0.0.1,::1` | Proxies whose `X-Forwarded-For` names the client (comma separated) |
| `ChatRelay__MaxConnections` | 1000 | HTTP connections Kestrel takes at once |
| `ChatRelay__MaxQueuedPerSocket` | 256 | Notices waiting for one socket before the oldest go |
| `ChatRelay__IdleSeconds` | 120 | A silent socket is closed (Crew pings every 30 s) |
| `ChatRelay__MaxSocketMinutes` | 480 | A socket is closed with "reconnect" after this long (less up to a tenth) |
| `ChatRelay__HellosPerMinute` | 10 | Hellos one socket may send in a minute (Crew sends one per connect or new subscription) |
| `ChatRelay__HealthDetails` | false | `/health` also gives the counts of sockets, users and subscriptions |

## Deploying

**Deploy a pinned, reviewed commit, never a working branch.** Note the commit (or tag) you reviewed, and build exactly
that, one of two ways:

- **On a trusted machine** (yours, not the server): check the commit out detached, publish, copy the output over.

  ```sh
  git fetch origin && git checkout --detach <reviewed commit or tag>
  dotnet publish server/ChatRelay -c Release -r linux-x64 --self-contained -o out   # linux-arm64 on an Ampere VM
  scp -r out/ relay-host:/tmp/crew-chat-relay
  ```

- **On the server, as an unprivileged user** (not root, and not the user the service runs as): clone, check the tag
  out detached, publish the same way, then copy the output into place as root.

Install it where the service can read but not write it, then restart:

```sh
sudo rm -rf /opt/crew-chat-relay && sudo cp -r /tmp/crew-chat-relay /opt/crew-chat-relay
sudo chown -R root:root /opt/crew-chat-relay && sudo chmod -R a+rX,go-w /opt/crew-chat-relay
sudo systemctl restart crew-chat-relay
curl -s https://chat-relay.example.com/health    # "version":"1.0.0+<commit>": the one you reviewed
```

A hardened systemd unit, `/etc/systemd/system/crew-chat-relay.service` (make its user first:
`sudo useradd --system --no-create-home --shell /usr/sbin/nologin crew-relay`):

```ini
[Unit]
Description=Crew chat relay
After=network-online.target
Wants=network-online.target

[Service]
User=crew-relay
Group=crew-relay
WorkingDirectory=/opt/crew-chat-relay
ExecStart=/opt/crew-chat-relay/ChatRelay
Restart=on-failure
RestartSec=5
Environment=ASPNETCORE_URLS=http://127.0.0.1:8080
Environment=ChatRelay__TenantId=<tenant id>
Environment=ChatRelay__ClientId=<Crew's application id>

NoNewPrivileges=true
CapabilityBoundingSet=
ProtectSystem=strict
ProtectHome=true
PrivateTmp=true
PrivateDevices=true
ProtectKernelTunables=true
ProtectKernelModules=true
ProtectKernelLogs=true
ProtectControlGroups=true
RestrictAddressFamilies=AF_INET AF_INET6 AF_UNIX
LockPersonality=true
MemoryMax=400M

[Install]
WantedBy=multi-user.target
```

Then `sudo systemctl daemon-reload && sudo systemctl enable --now crew-chat-relay`; the log is
`journalctl -u crew-chat-relay`. It listens only on `127.0.0.1:8080`: Caddy (above) is the only way in. Leave out
`MemoryDenyWriteExecute`: .NET's JIT needs it off. If the log says Microsoft's signing keys couldn't be read, check the
machine's outbound HTTPS and DNS. The tenant and client ids aren't secrets; the relay has no secrets at all.

**The address.** A name like `relay.<ip>.sslip.io` gives a certificate without owning a domain: good for a test only.
In production use a domain the company controls, so the address (and the subscriptions Graph posts to) can't be taken
over by whoever runs sslip.io or holds that IP next.

## Tests

`dotnet test server\ChatRelay.Tests` (in-memory server and sockets; nothing calls Microsoft).
