using Yarp.ReverseProxy.Forwarder;
using WebHop.Core;
using WebHop.Gateway;

// Same namespace as UseWebSockets, so UseWebHopGateway() needs no extra using
namespace Microsoft.AspNetCore.Builder
{
    public static class GatewayApplicationBuilderExtensions
    {
        /// <summary>
        /// Routes traffic through the WebHop gateway. Origins open tunnels at the gateway path of the key set's
        /// <c>gw</c> (<see cref="Constants.DefaultGatewayPath"/> unless it names another), with a token that says what
        /// they serve. With a hub, Caddy's on-demand TLS asks at <c>ask</c> under that path whether a name may
        /// have a certificate. Every other request is forwarded to an origin serving its host and path;
        /// when none does, it falls through to the next middleware, so a host can serve its own content (or end the
        /// pipeline with a 503). Call <c>AddWebHopGateway()</c> first and <c>UseWebSockets()</c> before this.
        /// </summary>
        /// <exception cref="GatewayConfigurationException">There's no key set, or it can't be used.</exception>
        public static IApplicationBuilder UseWebHopGateway(this IApplicationBuilder app)
        {
            var services = app.ApplicationServices;
            var registry = services.GetRequiredService<TunnelRegistry>();
            var authorization = services.GetRequiredService<TunnelAuthorization>();
            var forwarder = services.GetRequiredService<IHttpForwarder>();
            var tunnelClient = services.GetRequiredService<GatewayTunnelClient>();
            // Not this class's namespace, Microsoft.AspNetCore.Builder, which hosts usually log at Warning only
            var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(GatewayApp).Namespace!);

            // Nobody can read the encoded form, so say what was loaded
            var keys = authorization.Keys;
            logger.LogInformation("Accepting tunnels at {Path} with tokens of issuer {Issuer}, keys {Keys}, serving within {Allow}",
                keys.Gateway.Path, keys.Issuer, string.Join(", ", keys.Keys.Select(k => $"{k.KeyId} ({k.Algorithm})")), string.Join(", ", keys.Allow));

            // How many tunnels one origin may keep open, from the host's WebSocket budget (0 = unlimited)
            var maxConnectionsPerOrigin = WebSocketBudget.PerOriginCap(services.GetRequiredService<IConfiguration>());
            if (maxConnectionsPerOrigin > 0)
                logger.LogInformation("Allowing up to {Max} tunnels per origin (host WebSocket budget)", maxConnectionsPerOrigin);

            var endpoint = authorization.GatewayPath;
            var statusPath = endpoint + "/status";
            // Only a hub needs on-demand TLS: without one, origins connect on their own names
            var askPath = keys.HubHosts.Count > 0 ? endpoint + "/ask" : null;
            if (askPath is not null)
                logger.LogInformation("Hub on {Hubs}: tunnels arrive there for every name within allow. On-demand TLS asks at {AskPath}: yes for {Fixed} and the names connected origins serve",
                    string.Join(", ", keys.HubHosts), askPath, string.Join(", ", keys.FixedHosts));
            var tunnels = new TunnelEndpoint(registry, authorization, services.GetRequiredService<HandshakeThrottle>(),
                services.GetRequiredService<IHostApplicationLifetime>(), logger, maxConnectionsPerOrigin);

            return app.Use(async (context, next) =>
            {
                var path = context.Request.Path;

                if (path.Equals(statusPath, StringComparison.OrdinalIgnoreCase))
                {
                    await context.Response.WriteAsync("WebHop Gateway status");
                    return;
                }

                // Origins open tunnel streams here: one WebSocket per HTTP connection, HTTP/2 or HTTP/1.1
                if (path.Equals(endpoint, StringComparison.OrdinalIgnoreCase))
                {
                    await tunnels.AcceptAsync(context);
                    return;
                }

                if (askPath is not null && path.Equals(askPath, StringComparison.OrdinalIgnoreCase))
                {
                    Ask(context, keys, registry, logger);
                    return;
                }

                // Public traffic: forward to an origin serving this host and path, or fall through when none does
                var originId = registry.PickOrigin(TunnelRegistry.HostKey(context.Request.Host), path.Value ?? "/");
                if (originId is null)
                {
                    await next(context);
                    return;
                }

                var (invoker, config) = tunnelClient.For(originId);
                var error = await forwarder.SendAsync(context, $"http://{originId}/", invoker, config, new WebHopTransformer(originId));
                if (error != ForwarderError.None)
                {
                    var exception = context.Features.Get<IForwarderErrorFeature>()?.Exception;
                    // Cancellations are the client going away, not a tunnel problem
                    var level = error is ForwarderError.RequestCanceled or ForwarderError.RequestBodyCanceled
                        or ForwarderError.ResponseBodyCanceled or ForwarderError.UpgradeRequestCanceled or ForwarderError.UpgradeResponseCanceled
                        ? LogLevel.Debug : LogLevel.Warning;
                    logger.Log(level, "{OriginId} {RequestId} forwarding failed: {Error} {Message}", originId, context.TraceIdentifier, error, exception?.Message);
                }
            });
        }

        /// <summary>
        /// Caddy's on-demand TLS <c>ask</c> on a hub, <c>?domain=&lt;name&gt;</c>: 200 for a name the key set fixes
        /// outright (an exact host in <c>allow</c> or a hub host), and for one a connected origin serves exactly through
        /// a URL in its <c>aud</c>, so only the issuer can spend the domain's certificate limit; 404 otherwise. Only for
        /// callers on loopback or a private network, judged after forwarded headers: a visitor who reaches it through
        /// the proxy shows up with their own address, and gets 403.
        /// </summary>
        private static void Ask(HttpContext context, KeySet keys, TunnelRegistry registry, ILogger logger)
        {
            var remoteIp = context.Connection.RemoteIpAddress;
            if (!TrustedProxies.IsPrivate(remoteIp))
            {
                logger.LogDebug("Refused an ask from {RemoteIp}, which is not on a private network", remoteIp);
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            var domain = context.Request.Query["domain"].ToString();
            if (string.IsNullOrWhiteSpace(domain))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            var host = AudienceEntry.HostKey(domain.Trim());
            var answer = keys.FixedHosts.Contains(host, StringComparer.Ordinal) ? "the key set names it"
                : registry.ServesHost(host) ? "a connected origin serves it"
                : null;
            logger.LogDebug("Asked for a certificate for {Domain}: {Answer}", host, answer ?? "no");
            context.Response.StatusCode = answer is null ? StatusCodes.Status404NotFound : StatusCodes.Status200OK;
        }
    }
}
