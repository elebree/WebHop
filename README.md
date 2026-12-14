<h1 align="center">
  <img src="./assets/hopper.svg" alt="Hopper, the WebHop rabbit, peeking out of its burrow" width="160">
  <br/>
  WebHop
</h1>

<p align="center">
  <a href="https://github.com/elebree/WebHop/actions/workflows/ci.yml"><img src="https://github.com/elebree/WebHop/actions/workflows/ci.yml/badge.svg?branch=main" alt="CI"></a>
  <a href="https://codecov.io/gh/elebree/WebHop"><img src="https://codecov.io/gh/elebree/WebHop/graph/badge.svg" alt="Coverage"></a>
  <a href="https://www.nuget.org/packages/WebHop.Origin"><img src="https://img.shields.io/nuget/v/WebHop.Origin?label=Origin" alt="WebHop.Origin on NuGet"></a>
  <a href="https://www.nuget.org/packages/WebHop.Gateway"><img src="https://img.shields.io/nuget/v/WebHop.Gateway?label=Gateway" alt="WebHop.Gateway on NuGet"></a>
  <a href="https://www.nuget.org/packages/webhop"><img src="https://img.shields.io/nuget/v/webhop?label=webhop%20tool" alt="webhop dotnet tool on NuGet"></a>
  <a href="https://hub.docker.com/r/elebree/webhop"><img src="https://img.shields.io/docker/v/elebree/webhop?sort=semver&label=Docker" alt="Gateway image on Docker Hub"></a>
  <img src="https://img.shields.io/badge/.NET-7.0%20%7C%208.0%20%7C%209.0%20%7C%2010.0-512BD4" alt=".NET 7.0 | 8.0 | 9.0 | 10.0">
  <a href="LICENSE"><img src="https://img.shields.io/github/license/elebree/WebHop" alt="MIT license"></a>
</p>

Expose a web server behind NAT or a firewall on a public URL, through a gateway you host yourself, like a self-hosted ngrok. The server opens WebSocket tunnels out to the gateway, so it needs no inbound ports, and the gateway forwards public HTTP traffic through them.

Everything HTTP passes through: streamed bodies of any size, WebSockets, server-sent events and client disconnects.

- [webhop](WebHop.CLI/README.md): an ngrok-style command line tool that exposes any local HTTP server, and issues the tokens servers open tunnels with. Start here if you just want to share a local site.
- [WebHop.Origin](WebHop.Origin/README.md): a library that serves your ASP.NET Core app through the gateway, in place of Kestrel's port.
- [WebHop.Gateway](WebHop.Gateway/README.md): the public gateway, standalone or as middleware in your ASP.NET Core app.

## Quick start

### 1. Install `webhop`

Servers open tunnels with a token you issue for each of them, signed with your key. The gateway checks tokens with your public keys only, so it holds no secret that could make one; public visitors need nothing. On your own machine, install the `webhop` command line tool:

```sh
dotnet tool install -g webhop
```

Or download a standalone binary that runs without .NET:

[![Windows x64](https://img.shields.io/badge/Windows-x64-0078D6)](https://github.com/elebree/WebHop/releases/latest/download/webhop-win-x64.zip)
[![Windows arm64](https://img.shields.io/badge/Windows-arm64-0078D6)](https://github.com/elebree/WebHop/releases/latest/download/webhop-win-arm64.zip)
[![Linux x64](https://img.shields.io/badge/Linux-x64-FCC624)](https://github.com/elebree/WebHop/releases/latest/download/webhop-linux-x64.tar.gz)
[![Linux arm64](https://img.shields.io/badge/Linux-arm64-FCC624)](https://github.com/elebree/WebHop/releases/latest/download/webhop-linux-arm64.tar.gz)
[![macOS arm64](https://img.shields.io/badge/macOS-arm64-A2AAAD)](https://github.com/elebree/WebHop/releases/latest/download/webhop-osx-arm64.tar.gz)

### 2. Deploy the gateway

You need a server with Docker, ports 80 and 443 open, and a domain. Pick where apps are served, point DNS records at the server, and create the gateway's key set on your own machine:

| Apps are served on | DNS records | Key set |
|---|---|---|
| One host name: `webhop.example.com` | `webhop.example.com` | `webhop issuer init webhop.example.com` |
| Every subdomain: `app1.example.com`, `app2.example.com`, … | `*.example.com`, `example.com` | `webhop issuer init "*.example.com" --gateway example.com` |
| Every subdomain, with a wildcard certificate through your DNS host's API | `*.example.com` | `webhop issuer init "*.example.com"` |

`issuer init` keeps the private key on your machine and prints the public key set, `whk_…`. On the server:

```sh
mkdir webhop && cd webhop
curl -fsSLO "https://raw.githubusercontent.com/elebree/WebHop/main/deploy/hub/{docker-compose,webserver,webserver-dns-api}.yml"
echo "WEBHOP_KEYSET=whk_…" > .env
docker compose up -d
```

For the wildcard certificate, add your DNS host and its API key to `.env` before starting, named as on [its page](https://go-acme.github.io/lego/dns/), such as:

```sh
DNS_PROVIDER=porkbun
PORKBUN_API_KEY=pk1_…
PORKBUN_SECRET_API_KEY=sk1_…
```

The gateway now serves https with certificates from Let's Encrypt. [deploy/hub](deploy/hub/README.md) compares the three setups and covers running behind nginx or a Caddy that already holds ports 80 and 443. To run the gateway on [Azure App Service](WebHop.Gateway.Host/README.md#azure-app-service), as a bare [Docker image](WebHop.Gateway.Host/README.md#docker) behind your own TLS proxy, or [inside your own ASP.NET Core app](WebHop.Gateway/README.md#in-an-existing-app), follow those links instead.

### 3. Issue a token for your server

```sh
webhop token issue webhop.example.com    # one host name
webhop token issue app1.example.com      # every subdomain: any name under it, one per server
```

It prints the server's token, `wh_…`, valid for 30 days. The token says where the gateway is and what the server serves there, so the server needs nothing else. To serve several sites on one gateway, see [Several sites on one gateway](WebHop.Gateway/README.md#several-sites-on-one-gateway).

### 4a. Expose any local server with `webhop`

Forward a local port with the token. On another machine, install `webhop` there first, as in step 1.

```sh
webhop http 5000 --token <token>
```

The site on `localhost:5000` is now public at the token's URL, such as `https://app1.example.com/`. On the machine with the key set, you can skip step 3: `webhop http 5000 --url app1.example.com` issues a token valid for a day itself. For tunnels that run unattended next to other containers, there's also a [Docker image](WebHop.CLI/README.md#docker). All commands and flags: [webhop](WebHop.CLI/README.md).

### 4b. Or connect an ASP.NET Core app directly

```sh
dotnet add package WebHop.Origin
```

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseWebHop();
```

Start it with the token in `WEBHOP_TOKEN`, leaving out the launch profile, whose `applicationUrl` would take the gateway's place:

```sh
WEBHOP_TOKEN=<token> dotnet run --no-launch-profile
```

The app is now public at the token's URL. Options and configuration: [WebHop.Origin](WebHop.Origin/README.md).

## License

[MIT](LICENSE)
