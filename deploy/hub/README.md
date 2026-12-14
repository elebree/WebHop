# Gateway on your own server

Runs the WebHop gateway with Docker Compose behind [Caddy](https://caddyserver.com/) or [Traefik](https://traefik.io/traefik/), using the official images. The web server gets Let's Encrypt certificates, renews them and serves the gateway over https. You need a server with Docker and a recent Compose (tested with 5.5), ports 80 and 443 open (TCP, and UDP 443 for HTTP/3), a domain, and [`webhop`](../../WebHop.CLI/README.md#install) on your own machine.

## Pick a setup

|                      | One host name        | Every subdomain                           | Every subdomain, DNS API                  |
|----------------------|----------------------|-------------------------------------------|-------------------------------------------|
| Apps are served on   | `webhop.example.com` | `app1.example.com`, `app2.example.com`, … | `app1.example.com`, `app2.example.com`, … |
| DNS records          | `webhop.example.com` | `*.example.com`, `example.com`            | `*.example.com`                           |
| DNS host's API key   | no                   | no                                        | yes                                       |
| Web server           | Caddy                | Caddy                                     | Traefik                                   |
| Certificates         | one, at startup      | one per app name, at its first visit      | one wildcard, at startup                  |
| Names in CT logs     | `webhop.example.com` | every app's name                          | `*.example.com` only                      |
| Let's Encrypt limits | none in practice     | about 50 new names a week                 | none in practice                          |

## Setup

1. **Key set.** On your own machine:

   ```sh
   webhop issuer init webhop.example.com                     # one host name
   webhop issuer init "*.example.com" --gateway example.com  # every subdomain
   webhop issuer init "*.example.com"                        # every subdomain, DNS API
   ```

   It keeps the private key there and prints the public set, `whk_…`. `--gateway example.com` makes `example.com` the [hub](#why-caddy-needs-a-hub), where apps open their tunnels.

2. **DNS records.** Add an `A` record (and `AAAA` for IPv6) pointing to the server for each name in the table. Most DNS hosts write `*.example.com` as `*` and the bare domain, `example.com`, as `@`.

3. **Start.** On the server:

   ```sh
   mkdir webhop && cd webhop
   curl -fsSLO "https://raw.githubusercontent.com/elebree/WebHop/main/deploy/hub/{docker-compose,webserver,webserver-dns-api}.yml"
   echo "WEBHOP_KEYSET=whk_…" > .env
   docker compose up -d
   docker compose logs -f webserver
   ```

   With a DNS API, add your DNS host's lines to `.env` before `docker compose up -d`, as in [DNS API](#dns-api). The log first shows what the web server read from the key set, such as `WebHop host: *.example.com, fixed names: example.com, gateway path: /h3x9k2p7m4qz`, then the certificates it gets.

4. **Connect an app.** On your own machine, issue a token for the name the app serves, and run `webhop` with it where the app runs:

   ```sh
   webhop token issue app1.example.com      # or webhop.example.com
   webhop http 5000 --token <token>
   ```

To try a setup without counting against Let's Encrypt's weekly limits, add `ACME_STAGING=true` to `.env` before the first start; see [Settings](#settings). To update the images later: `docker compose pull && docker compose up -d`.

## DNS API

Wildcard certificates are only issued through the DNS challenge: Traefik creates the challenge records through your DNS host's API. It supports [more than 150 DNS hosts](https://go-acme.github.io/lego/dns/). Your host's page there gives the code for `DNS_PROVIDER`, such as `cloudflare` or `porkbun`, and the variables for its credentials. Both go in `.env`, next to `WEBHOP_KEYSET`:

```sh
DNS_PROVIDER=porkbun
PORKBUN_API_KEY=pk1_…
PORKBUN_SECRET_API_KEY=sk1_…
```

- Restrict the key to editing DNS records of this domain if your host allows that, and keep `.env` readable only by you (`chmod 600 .env`): the key can change every record of the domain.
- The first certificate takes a minute or two while Traefik waits for the TXT records to propagate. If it times out, give the DNS host more time with its `<PROVIDER>_PROPAGATION_TIMEOUT` variable (seconds), listed on its page.
- **Porkbun.** The domain must use Porkbun's name servers. Create the key at [porkbun.com/account/api](https://porkbun.com/account/api) with custom scopes `dns` only, this domain as the only allowed domain, and the server's address as the only allowed IP. A key without scopes has full access, purchases included. Then turn on **API Access** in the domain's details (leave "Opt In All Domains" off); without it the key can't change the domain's records.

## Settings

All settings go in `.env` next to `docker-compose.yml`; [.env.example](.env.example) lists them with comments. Variables set in the shell take precedence over `.env`.

| Setting | Meaning |
|---|---|
| `WEBHOP_KEYSET` | The public key set, `whk_…`, that `webhop issuer init` prints. The web server takes the host names from it, so `.env` names none |
| `DNS_PROVIDER` and its credentials | Traefik with a wildcard certificate through your DNS host's API, instead of Caddy: see [DNS API](#dns-api) |
| `ACME_EMAIL` | Optional contact address for the Let's Encrypt account |
| `ACME_STAGING` | Any value, even `false`, switches to Let's Encrypt's staging CA, with higher limits and certificates that browsers don't trust. For real certificates, remove the line and run `docker compose up -d`: both web servers keep staging certificates apart, so they request real ones right away |
| `BEHIND_PROXY`, `HTTP_PORT`, `HTTPS_PORT` | Behind nginx or another Caddy: see [below](#behind-nginx-or-another-caddy) |
| `WEBHOP_IMAGE` | Another gateway image or tag, such as `elebree/webhop:2.6.1`. Default: the newest release, `elebree/webhop:latest` |

## How it works

[docker-compose.yml](docker-compose.yml) runs the gateway and includes one web server, so Compose pulls and runs only that one:

- **Without `DNS_PROVIDER`: Caddy, as a hub** ([webserver.yml](webserver.yml)). The hub and the exact host names in the key set get Let's Encrypt certificates at startup, and each app under a wildcard gets one of its own at its first visit once its origin has connected. It needs no API key for your DNS host, only DNS records.
- **With `DNS_PROVIDER`: Traefik** ([webserver-dns-api.yml](webserver-dns-api.yml)), with one wildcard certificate through your DNS host's API.

Before the web server starts, a short script from `docker-compose.yml` reads `WEBHOP_KEYSET`: the host of its first `allow` entry, its gateway path, and the names it fixes, which are its hub and the exact host names in `allow`. The gateway path is the one in the key set's `gw`: `webhop issuer init` picks a random one, such as `/h3x9k2p7m4qz`, unless `--gateway` names one, and a set without one uses `/webhop`. The log shows them, such as `WebHop host: *.example.com, fixed names: example.com, webhop.example.net, gateway path: /h3x9k2p7m4qz`.

**Caddy.** The names the key set fixes get their certificates at startup, so their visitors never wait for one: the hub, where origins open their tunnels, and every exact host name in `allow`, such as `webhop.example.com`. The hub is the host that `--gateway` names, such as `example.com` for `*.example.com`. A key set with a wildcard but no hub makes Caddy stop with a message: each origin would then connect on its own name, which gets a certificate only after its origin has connected. A name under a wildcard gets a certificate at its first TLS handshake, if `http://gateway:8080<path>/ask?domain=<name>` answers with a 2xx status, which the gateway does while a connected origin serves exactly that name. `<path>` is the gateway path. Caddy renews these certificates only during handshakes, and asks the gateway again first. So a name whose origin is gone isn't renewed, and once its certificate has expired, its handshakes fail until its origin connects again. The fixed names' certificates are renewed in the background like any other.

**Traefik.** It routes the key set's host and gets a certificate for exactly that host through the DNS challenge.

### Why Caddy needs a hub

| Key set                                                    | Caddy                    | Traefik                          |
|------------------------------------------------------------|--------------------------|----------------------------------|
| `webhop issuer init webhop.example.com`                    | works                    | works                            |
| `webhop issuer init "*.example.com" --gateway example.com` | works                    | doesn't cover the hub            |
| `webhop issuer init "*.example.com"`                       | stops: it needs a hub    | works                            |

For every subdomain, Caddy needs a hub, where origins open their tunnels: an origin can't connect on its own name before that name has a certificate, and with Caddy the name gets one only once its origin is connected. `--gateway example.com` makes `example.com` the hub for `*.example.com`, and `--gateway https://hub.example.com` names another. Traefik's wildcard certificate covers every app's name from the start, so it needs no hub, and it doesn't cover `example.com`. A hub under the wildcard, such as `hub.example.com`, works with both.

To keep `example.com` free with Caddy, for example for a website hosted elsewhere, name a hub under the wildcard, or put the apps one level down: `webhop issuer init "*.hop.example.com" --gateway hop.example.com` makes `hop.example.com` the hub.

The first visitor to a new app name waits a few seconds while Caddy gets its certificate, once per name. An app started with `webhop http --warm-up`, or with `WarmUpCertificates` in WebHop.Origin, gets that done when it connects; see [A hub for Caddy](../../WebHop.Gateway/README.md#a-hub-for-caddy).

## Switching web servers

Add or remove `DNS_PROVIDER` in `.env` and run `docker compose up -d`. Both web servers run as the service `webserver`, so Compose replaces one with the other on the same ports. Each keeps its certificates in its own volume, `caddy_data` or `traefik_data`, so switching back requests none again.

## Behind nginx or another Caddy

When nginx or another Caddy already owns ports 80 and 443, it can pass WebHop's names through by SNI: it reads the name from the start of the TLS handshake and forwards the connection still encrypted. The web server here keeps its own certificates, and the proxy's own sites stay as they are. In `.env`:

```sh
BEHIND_PROXY=172.16.0.0/12
HTTP_PORT=127.0.0.1:8081
HTTPS_PORT=127.0.0.1:8443
```

- **`HTTP_PORT`, `HTTPS_PORT`**: where the proxy forwards ports 80 and 443 to. `127.0.0.1` keeps them to a proxy on this server. For a proxy on another machine, use this server's address, such as `192.168.1.20:8443`, and open the ports to the proxy only: in the `DOCKER-USER` chain or on a firewall in front, as Docker's published ports bypass ufw and firewalld.
- **`BEHIND_PROXY`**: the subnet the proxy connects from. The proxy starts each connection with a PROXY protocol header that carries the visitor's address, and the web server believes that header only from this subnet. A proxy on this server connects through Docker's network: `172.16.0.0/12` covers Docker's default networks, and `docker network inspect` shows the one in use. For a proxy on another machine, give its address, such as `192.168.1.10/32`, or its subnet, such as `192.168.1.0/24`. For a proxy in a container, see [below](#proxy-in-a-docker-container). Set it exactly when the proxy sends that header: without it, the web server takes the header for the start of the TLS handshake, and every connection fails.

The web server then leaves out HTTP/3, which a proxy can't pass through by SNI. Caddy still gets its certificates through the proxy, with the TLS-ALPN challenge on 443 or the HTTP challenge on 80. Traefik gets its certificate through DNS, as before.

The proxy's own certificates must not cover WebHop's names, as a wildcard for `*.example.com` or a certificate that includes the hub's name would. Browsers reuse an HTTP/2 connection for every name its certificate covers, so they would send WebHop's requests to the proxy.

### nginx

nginx needs its `stream` module, which the official packages and Docker image include. Its own HTTPS sites move from 443 to `127.0.0.1:4443`, because `stream` takes 443:

```nginx
stream {
    map $ssl_preread_server_name $sni_upstream {
        hostnames;
        .example.com  127.0.0.1:8443;   # WebHop: example.com and every subdomain
        default       127.0.0.1:4443;   # nginx's own HTTPS sites
    }
    server {
        listen 443;
        ssl_preread on;
        proxy_pass $sni_upstream;
        proxy_protocol on;
    }
}

http {
    server {                            # WebHop on port 80
        listen 80;
        server_name .example.com;
        location / {
            proxy_pass http://127.0.0.1:8081;
            proxy_set_header Host $host;
        }
    }

    # Each of nginx's own HTTPS sites, which now get the PROXY header too:
    #   listen 127.0.0.1:4443 ssl proxy_protocol;
    #   set_real_ip_from 127.0.0.1;
    #   real_ip_header proxy_protocol;
}
```

For a key set for one host name, put that name in place of `.example.com`. A name under `example.com` that nginx serves itself, such as `www.example.com`, goes in the map with `127.0.0.1:4443`: exact names win over `.example.com`. For a proxy on another machine, `127.0.0.1:8443` and `127.0.0.1:8081` become `HTTPS_PORT` and `HTTP_PORT`.

### Caddy

Standard Caddy can't pass TLS through. It needs a build with the [layer4](https://github.com/mholt/caddy-l4) plugin: `xcaddy build --with github.com/mholt/caddy-l4`, or the download page at caddyserver.com with that plugin ticked. Its own sites stay on 443 unchanged; add this:

```caddyfile
{
	servers :443 {
		listener_wrappers {
			layer4 {
				@webhop tls sni example.com *.example.com
				route @webhop {
					proxy {
						proxy_protocol v2
						upstream 127.0.0.1:8443
					}
				}
			}
			tls
		}
	}
}

http://example.com, http://*.example.com {
	reverse_proxy 127.0.0.1:8081
}
```

A name under `example.com` that Caddy serves itself, such as `www.example.com`, matches `*.example.com` too, so leave it out of the matcher:

```caddyfile
@webhop {
	tls sni example.com *.example.com
	not tls sni www.example.com
}
```

The log warning `aborted matching according to timeout` is about connections that sent nothing within 3 seconds, such as spare connections that browsers open in advance. Caddy closes them; they don't affect other connections.

### Proxy in a Docker container

When the proxy runs in a container, `127.0.0.1` is that container, not this server, and connections to `127.0.0.1:8443` are refused. Put the web server on the proxy's Docker network instead, with a `docker-compose.override.yml` next to `docker-compose.yml`, which Compose reads along with it. For a network named `proxy`:

```yaml
services:
  webserver:
    ports: !reset []  # no ports on this server: the proxy reaches the web server over its network
    networks:
      default:        # the gateway's network, which the web server still needs
      proxy:
        aliases: [webhop]
networks:
  proxy:
    external: true
```

In the proxy's config, `webhop:443` and `webhop:80` take the place of `127.0.0.1:8443` and `127.0.0.1:8081`. The alias keeps that name apart from a `webserver` of another project on the same network. `BEHIND_PROXY` is the network's IPv4 subnet:

```sh
docker network inspect proxy --format '{{range .IPAM.Config}}{{.Subnet}} {{end}}'
```

`ports: !reset []` publishes none of the web server's ports, so nothing reaches it past the proxy, and it stays off ports 80 and 443, which the proxy holds. `.env` then needs no `HTTP_PORT` or `HTTPS_PORT`. Start the proxy first, as `docker compose up -d` needs its network to exist.

Caddy connects over IPv4 even when the network also has IPv6. nginx looks `webhop` up through Docker's DNS server, which it has to be given, along with IPv4 only:

```nginx
stream {
    resolver 127.0.0.11 ipv6=off;
    map $ssl_preread_server_name $sni_upstream {
        hostnames;
        .example.com  webhop:443;
        default       127.0.0.1:4443;
    }
    # server { listen 443; ... } as above
}

http {
    resolver 127.0.0.11 ipv6=off;
    server {
        listen 80;
        server_name .example.com;
        location / {
            set $webhop webhop;
            proxy_pass http://$webhop:80;
            proxy_set_header Host $host;
        }
    }
}
```

nginx then looks the name up as connections come in rather than when it starts, so it also starts while WebHop is down.

### Without the proxy

To let the web server take ports 80 and 443 itself again, stop the proxy or move it off them, remove `BEHIND_PROXY`, `HTTP_PORT` and `HTTPS_PORT` from `.env`, rename or delete `docker-compose.override.yml` for a proxy in a container, and run `docker compose up -d`. The certificates stay in the web server's volume, so it requests none again. Open ports 80 and 443 on the server's firewall again.

## Limits

- **One host with Traefik.** Traefik serves only the host of the key set's first `allow` entry. Caddy serves every host name in `allow`.
- **The key set's form.** The script reads `WEBHOP_KEYSET` in the `whk_…` form that `webhop issuer init` prints. The JSON form, which the gateway also accepts, doesn't work here.
- **One level of subdomains.** `*.example.com` covers `app1.example.com`, not `a.app1.example.com`.
- **Let's Encrypt with Caddy.** About 50 new certificates per registered domain per week (`example.com` with all its subdomains); renewals don't count. Only names whose origins connect with a valid token use them up.
- **Certificate Transparency with Caddy.** Every certificate is published in CT logs, so a name becomes public once its origin first connects. With Traefik's wildcard only `*.example.com` is. Where that matters, use a random origin id as the subdomain.
- **Behind a proxy.** Only a proxy that passes TLS through by SNI, as [described above](#behind-nginx-or-another-caddy), and `BEHIND_PROXY` takes one subnet. Visitors get no HTTP/3 for WebHop's names.

## Notes

- **Volumes.** Keep `caddy_data` and `traefik_data`: removing one makes its web server request new certificates, against Let's Encrypt's weekly limits. `docker compose down --volumes` removes only the volume of the web server in use.
- **The gateway** publishes no port; only the web server reaches it. The web server keeps the request's `Host`, which the gateway routes by, and the gateway trusts the web server's `X-Forwarded-For`/`-Proto`, since the web server connects from the compose network. DNS credentials go to Traefik only.
