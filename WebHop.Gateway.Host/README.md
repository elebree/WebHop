# WebHop.Gateway.Host

The ready-to-deploy [WebHop](../README.md) gateway. It runs the standalone gateway from the [WebHop.Gateway](../WebHop.Gateway/README.md) package and adds what a public deployment needs:

- **Error pages.** Visitors get a WebHop page that explains what happened instead of a bare status code: 502 (the tunnel dropped), 503 (no server connected) and 504 (the server took longer than 120 s).
- **IIS settings** in [web.config](web.config), for Azure App Service on Windows. IIS's defaults reject valid URLs before they reach the gateway: `+` in paths (for example Vite's `/@fs/…/@scope+pkg`), extensions like `.cs` or `.config`, `bin` segments, and bodies over about 30 MB. `web.config` relaxes these rules; the gateway serves no files from disk, so they protect nothing here.

## Configuration

| Setting | Meaning |
|---|---|
| `WEBHOP_KEYSET` or `WebHop:KeySet` | The public key set, `whk_…`, that `webhop issuer init` prints. Servers open tunnels with tokens signed by its keys. Without it, or with one it can't use, the gateway prints why and exits with code 1. The setting wins when both are set; in `appsettings.json` it can also be the set's JSON |
| `WebHop:MaxWebSockets` | The host's WebSocket limit, if Azure's plan detection doesn't fit; the gateway lets each server open 60% of it |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` | Only for a reverse proxy that connects from a public address (a CDN). It believes `X-Forwarded-For` and `X-Forwarded-Proto` from every client, so then nothing but the proxy may reach the gateway. A proxy on the same host or a private network is believed without it |

Any ASP.NET Core configuration source works: environment variables (`WebHop__KeySet`), `appsettings.json`, App Service application settings.

The gateway logs the issuer, key ids, tunnel endpoint and `allow` of the set it loaded at startup. See [Keys and tokens](../WebHop.Gateway/README.md#keys-and-tokens) for issuing and revoking tokens.

## Azure App Service

Publish the host from the repository root (needs the .NET 10 SDK):

```sh
dotnet publish WebHop.Gateway.Host -c Release -o gateway
```

Deploy the `gateway` folder to a web app on .NET 10, with Visual Studio's Publish, `az webapp deploy` or any other way. In the web app's configuration:

- enable **WebSockets**;
- add `WEBHOP_KEYSET` as an application setting, with the public set from `webhop issuer init <your-app>.azurewebsites.net`;
- on Basic and higher plans, turn on **Always on**, so the app isn't unloaded while idle.

### With the Azure CLI

From the repository root, after `az login`. Pick your own names for the resource group, plan and app; the app name becomes the `<your-app>.azurewebsites.net` host name, so it must be globally unique.

1. Create a Windows web app on .NET 10. `web.config` only applies on Windows, where it lets IIS pass URLs the gateway must forward:

   ```sh
   az group create --name webhop-rg --location westeurope
   az appservice plan create --name webhop-plan --resource-group webhop-rg --sku B1
   az webapp create --name <your-app> --resource-group webhop-rg --plan webhop-plan --runtime "dotnet:10"
   ```

2. Enable WebSockets and Always on, require HTTPS, and set the public key set:

   ```sh
   az webapp config set --name <your-app> --resource-group webhop-rg --web-sockets-enabled true --always-on true
   az webapp update --name <your-app> --resource-group webhop-rg --https-only true
   az webapp config appsettings set --name <your-app> --resource-group webhop-rg --settings WEBHOP_KEYSET=<whk_…>
   ```

   On the Free (`F1`) and Shared (`D1`) plans, leave out `--always-on true`; those plans don't support it.

3. Publish, zip the output and deploy it:

   ```sh
   dotnet publish WebHop.Gateway.Host -c Release -o gateway
   cd gateway && zip -r ../gateway.zip . && cd ..
   az webapp deploy --name <your-app> --resource-group webhop-rg --src-path gateway.zip --type zip
   ```

   In PowerShell, zip with `Compress-Archive -Path gateway/* -DestinationPath gateway.zip -Force` instead. The zip must hold the files themselves, not the `gateway` folder.

To update the gateway later, repeat step 3. If the gateway doesn't pick up a changed setting or deployment, restart it with `az webapp restart --name <your-app> --resource-group webhop-rg`.

### With Visual Studio

Right-click **WebHop.Gateway.Host** > **Publish** > **Azure** > **Azure App Service (Windows)**, and pick or create the web app. Visual Studio builds and deploys the app; enable WebSockets and set `WEBHOP_KEYSET` in the web app's configuration in the Azure portal as above.

### After deploying

Issue a token for each server with `webhop token issue <your-app>.azurewebsites.net`; servers connect where their token says. Every tunnel is one WebSocket, and the Free and Shared plans cap WebSockets; see [Azure App Service](../WebHop.Gateway/README.md#azure-app-service) for how the gateway handles that.

## Docker

Prebuilt images for linux/amd64 and linux/arm64 are published as `elebree/webhop` on Docker Hub and `ghcr.io/elebree/webhop` on GitHub. Each release is tagged with its version (`2.1.0`), its minor version (`2.1`) and `latest`; `edge` is the newest build of `main`. To run the gateway on http://localhost:8080:

```sh
docker run -d -p 8080:8080 -e WEBHOP_KEYSET=<whk_…> --restart unless-stopped elebree/webhop
```

The container serves plain http, so on a public host put a TLS-terminating proxy in front of it; the proxy must pass WebSocket upgrades on the tunnel endpoint, the gateway path that `webhop issuer list` shows in the set's `gw`.

From a clone, the compose file in the repository root builds the image and runs it the same way:

```sh
WEBHOP_KEYSET=<whk_…> docker compose up --build -d
```

`WEBHOP_KEYSET` can also go in a `.env` file next to `docker-compose.yml`.

For a public host with https on one host name or on every subdomain of a domain, [deploy/hub](../deploy/hub/README.md) runs the gateway behind Caddy or Traefik with Docker Compose and Let's Encrypt certificates, with or without your DNS host's API.

To build the image on its own, build from the repository root, since the Dockerfile needs the sibling projects:

```sh
docker build -f WebHop.Gateway.Host/Dockerfile -t webhop .
```

## Running locally

For experiments and development, with a key set for localhost:

```sh
export WEBHOP_KEYSET=$(webhop issuer init localhost)
dotnet run --project WebHop.Gateway.Host --launch-profile https
```

The gateway listens on https://localhost:7188 and http://localhost:5075. A token for it: `webhop token issue localhost:7188`.

## Customizing

[Program.cs](Program.cs) runs `GatewayApp.Create(args, app => app.UseWebHopErrorPages())` and exits with an error when the key set is missing or unusable. The callback runs before the gateway's middleware, so it's the place for further host-level additions. To serve your own content next to the gateway instead, embed the middleware in your own app; see [WebHop.Gateway](../WebHop.Gateway/README.md#in-an-existing-app).
