# WebHop.Gateway

The public side of [WebHop](https://github.com/elebree/WebHop), as ASP.NET Core middleware. Apps behind NAT or a firewall open WebSocket tunnels to the gateway, and the gateway forwards public HTTP traffic through them with [YARP](https://github.com/dotnet/yarp). Request and response bodies stream in both directions; WebSockets, server-sent events and multi-value headers pass through.

```
browser ──HTTP──▶ WebHop.Gateway ◀──WebSocket tunnels── your app
                  (public host)                          (behind NAT, no open ports)
```

Apps connect with [WebHop.Origin](https://www.nuget.org/packages/WebHop.Origin), or any local server with the [`webhop`](https://www.nuget.org/packages/webhop) command line tool, each with a token you issue with `webhop token issue`.

## Standalone gateway

```sh
dotnet new web -n MyGateway
cd MyGateway
dotnet add package WebHop.Gateway
```

```csharp
using WebHop.Gateway;

GatewayApp.Create(args).Run();
```

`GatewayApp` is the complete gateway: unlimited request body size, the WebHop middleware, and a 503 for requests no connected app serves.

For a gateway ready to deploy without writing code, with error pages for visitors and the IIS settings Azure App Service needs, use [WebHop.Gateway.Host](https://github.com/elebree/WebHop/tree/main/WebHop.Gateway.Host): run its Docker image, `elebree/webhop`, or publish it from the repository.

## In an existing app

```csharp
builder.Services.AddWebHopGateway();

var app = builder.Build();
app.UseWebSockets();
app.UseWebHopGateway();
app.MapGet("/", () => "No app connected");   // your own content
```

Every request is forwarded to an app whose token serves the request's host and path; with several serving it, they take turns. Requests no app serves fall through to the rest of your pipeline.

## Keys and tokens

Each app opens its tunnels with a token, `wh_…`: a JWT signed with ML-DSA-65 (or ES384) that names the app (its origin id), what it serves, how many tunnels it may keep open, and when it expires. You issue tokens with `webhop` on your own machine, which keeps the private key. The gateway only needs the public key set, `whk_…`, which `webhop issuer init` prints:

```sh
webhop issuer init gateway.example.com     # prints whk_… for the gateway
webhop token issue gateway.example.com     # prints wh_… for an app
```

Set the public set with the `WEBHOP_KEYSET` environment variable or the `WebHop:KeySet` configuration key (the setting wins when both are set). In `appsettings.json` it can also be the set's JSON, as a nested object. Without a set, or with one it can't use, the gateway doesn't start: `GatewayApp.Create` and `UseWebHopGateway` throw a `GatewayConfigurationException` that says what to fix. It refuses a set with a private key.

Besides the keys, the set holds the issuer's limits on this gateway: `allow` lists the hosts and paths tokens may claim, `maxLifetime` caps how long a token may be valid, and `deny` and `issuedAfter` revoke tokens. The gateway reads the set at startup, so revoking a token (`webhop token revoke <token>`) means deploying the new set it prints. A tunnel lives no longer than its token: the gateway closes it when the token expires.

A tunnel is refused with 401 when its token is bad, expired or revoked, 403 when the token doesn't serve the host the tunnel arrived on, 409 when its origin id is connected with a token that serves something else or in the [other HTTP version](#tunnels), and 503 when the app has as many tunnels open as its token allows. Addresses that keep presenting refused tokens are held off for a minute.

The token is sent each time a tunnel opens, and whoever reads it can serve as that app until it expires or is revoked, so serve the gateway over https outside local development.

## Tunnels

Tunnels carry HTTP/2, so one WebSocket serves many requests at once: up to 100 with WebHop.Origin and `webhop`. The gateway fills an app's first tunnel before it uses the next, and when all are full, requests wait for a free place. One tunnel is enough for most apps; more are spares for when it's full or drops.

An app says that it speaks HTTP/2 by offering the WebSocket subprotocol `webhop.h2`, which the gateway echoes. A tunnel opened without it carries HTTP/1.1, one request at a time, which suits small devices. All tunnels of an app must carry the same version. WebHop.Origin and `webhop` always use HTTP/2 and don't work with a gateway that doesn't know it, so update the gateway before the apps.

## Several sites on one gateway

What an app serves is in its token: a URL, a path alone (served on whatever host the app connects to), a host pattern such as `https://*.example.com/robots.txt`, or several of them. Point several names at one gateway (a wildcard DNS record such as `*.gateway.example.com` and certificates for its names, which [deploy/hub](../deploy/hub/README.md) gets from Let's Encrypt), create one key set for all of them, and give each app a token of its own:

```sh
webhop issuer init *.gateway.example.com
webhop token issue app1.gateway.example.com
webhop token issue app2.gateway.example.com
```

Requests for `app1.gateway.example.com` reach only the first app. Names are matched without the port and regardless of case, and paths on segment boundaries: `/drop` serves `/drop` and `/drop/x`, not `/dropbox`. For a request, the app serving the longest path of its host wins, and at equal paths an exact host beats a pattern. So a token for `https://*.gateway.example.com/robots.txt` answers `/robots.txt` on every subdomain, while `https://*.gateway.example.com/` serves the subdomains without an app of their own.

## Overriding parts of an app

Embedded with `UseWebHopGateway`, apps can serve parts of your own app, such as `/api/v1/` from a developer's machine, while your app serves the rest. Create the set for your app's host with the paths that may be overridden, and issue tokens with paths alone:

```sh
webhop issuer init app.example.com/api/v1/
webhop token issue app.example.com/api/v1/ --relative --lifetime 8h
webhop http 5000 --gateway https://app.example.com/   # on the developer's machine, with that token
```

A token with paths alone doesn't say which gateway it's for, so the app needs the gateway's URL. Paths outside `allow`, such as `/login`, can never be overridden. Requests no app serves fall through to your app, again as soon as the app disconnects. Such an app receives your visitors' requests with their cookies and `Authorization` headers, so issue these tokens only to people who may see them, with a short lifetime.

## Endpoints

| Path | Purpose |
|---|---|
| `<path>` | Where apps open their tunnels (WebSocket) |
| `<path>/status` | Health check |
| `<path>/ask?domain=<name>` | Only with a hub: Caddy's on-demand TLS `ask` |
| anything else | Forwarded to the connected app that serves it |

`<path>` is the gateway path in the key set's `gw`, which is in every token too, so apps follow it. `webhop issuer init` picks a random one, such as `/h3x9k2p7m4qz`, so scanners probing `/webhop` don't find the gateway; `webhop issuer list` shows it, and `--gateway /t-7f3k9q` names one instead. A set whose `gw` has no path uses `/webhop`.

### A hub for Caddy

With `webhop issuer init *.example.com --gateway example.com`, apps of `*.example.com` open their tunnels on `example.com`, the hub, and serve their own names. Caddy's on-demand TLS then gets a certificate for each name the first time someone connects to it, with no DNS API key: before that it asks `http://gateway:8080<path>/ask?domain=<name>`. The gateway answers 200 for the names the key set fixes, which are the exact hosts in `allow` and the hub, and for a name while a connected app serves exactly that name through a URL in its token. It answers 404 otherwise. Wildcards and patterns don't count, so no random name gets a certificate. The endpoint answers only callers on loopback or a private network; a visitor who reaches it through Caddy gets 403. The hub may be any name, such as `--gateway hub.example.com`; `--gateway '//*'` puts one at the parent of each wildcard host, for a set of several domains. A token may serve the hub's own name only when `allow` lists it as a host, as `webhop issuer init *.example.com example.com --gateway example.com` does; the gateway's path stays the gateway's. Without a hub there's no `/ask`.

So the first visitor of a new name waits a few seconds while Caddy gets its certificate. An app started with `webhop http --warm-up`, or with `WarmUpCertificates` in WebHop.Origin, gets that done when it connects: it requests `<path>/status` on each name its token serves, which the gateway answers itself. That shows the names to the app's network, in the DNS lookup and the TLS handshake, where the tunnel shows only the hub's, so it's off by default.

Forwarded requests carry `X-Forwarded-For` (the client's address and port, or the address alone when a proxy in front named the client), `X-Forwarded-Proto` and `X-Forwarded-Host`, plus `X-Webhop-Origin-Id` and `X-Webhop-Request-Id`. Responses carry these two only from a Debug build, so that a released gateway's responses give away neither WebHop nor its origins' ids. Neither the gateway nor an origin's WebHop.Origin sends `Server: Kestrel`; a `Server` header an app sets itself still goes out. A request without a response within 120 s gets a 504.

## Hosting notes

- Enable WebSockets on the host (on Azure App Service, in the app's configuration).
- Run a single instance: tunnels live in memory, so behind a load balancer a request can land on an instance the app isn't connected to and get a 503.
- The gateway accepts tunnels only on the hosts its key set's `allow` lists, so names it's reachable by but doesn't mean to serve (its IP address, `*.azurewebsites.net`) stay unused.
- Behind a TLS-terminating reverse proxy (nginx, Traefik, Caddy), have it send `X-Forwarded-For` and `X-Forwarded-Proto` (nginx: `proxy_set_header X-Forwarded-For $remote_addr;` and `proxy_set_header X-Forwarded-Proto $scheme;`), so apps see the client's real IP and scheme. The standalone gateway believes these from a proxy on loopback or a private network, such as one on the same host or the same Docker network, and never from a public address, so a visitor can't name another client. For a proxy that connects from a public address (a CDN), set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`, which believes every client, and let nothing but the proxy reach the gateway. Embedded with `UseWebHopGateway`, your app's own forwarded headers setup applies instead.
- The proxy must keep the request's `Host` (nginx: `proxy_set_header Host $host;`), since apps are picked by it.
- The proxy must also pass WebSocket upgrades on the tunnel endpoint (`<path>`); nginx needs `proxy_http_version 1.1` and the `Upgrade`/`Connection` headers for this.

## Azure App Service

- Enable **WebSockets** in the app's configuration.
- Set `WEBHOP_KEYSET` as an application setting.
- Issue tokens for `https://<your-app>.azurewebsites.net/` (`webhop issuer init <your-app>.azurewebsites.net`).
- Mind the plan's WebSocket limit per instance: Free allows 5, Shared 35, Basic 350, Standard and up have no fixed limit. Every tunnel is one WebSocket, whatever the number of requests in it, and so is every WebSocket your visitors open. On Free and Shared the gateway tells apps how many tunnels each may open (60% of the limit), leaving room for visitors; `WebHop:MaxWebSockets` overrides the detected limit.

Step by step, with the Azure CLI or Visual Studio: [deploying WebHop.Gateway.Host](https://github.com/elebree/WebHop/tree/main/WebHop.Gateway.Host#azure-app-service).

## More

https://github.com/elebree/WebHop
