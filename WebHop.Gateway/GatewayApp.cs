namespace WebHop.Gateway
{
    /// <summary>
    /// The standalone gateway app: a thin Kestrel host over <c>AddWebHopGateway</c> /
    /// <c>UseWebHopGateway</c>. Program runs it, tests start it in-process. To embed the gateway in
    /// another app instead, call those two extensions directly and serve your own content after.
    /// </summary>
    public static class GatewayApp
    {
        /// <param name="configure">
        /// Optional host setup, applied after the services are built and before the gateway's own
        /// middleware. Use it for things that must run first, such as branded status-code pages or
        /// static files — host concerns that stay out of the reusable middleware package.
        /// </param>
        /// <exception cref="GatewayConfigurationException">There's no key set, or it can't be used.</exception>
        public static WebApplication Create(string[] args, Action<WebApplication>? configure = null)
        {
            var builder = WebApplication.CreateBuilder(args);

            builder.WebHost.ConfigureKestrel(options =>
            {
                options.Limits.MaxRequestBodySize = null;
                // No "Server: Kestrel" on the gateway's own answers, such as its 503s
                options.AddServerHeader = false;
            });
            // Under IIS (Azure App Service on Windows, in-process) requests are served by IIS's server instead of Kestrel
            builder.Services.Configure<IISServerOptions>(options =>
            {
                options.MaxRequestBodySize = null;
            });

            builder.Services.AddWebHopGateway();

            // A proxy in front (nginx with TLS) on the same host or a private network is believed about the client
            var trustEveryone = TrustedProxies.TrustEveryone(builder.Configuration);
            if (!trustEveryone)
                builder.Services.Configure<ForwardedHeadersOptions>(TrustedProxies.Configure);

            var app = builder.Build();
            try
            {
                // First, so everything after sees the client the proxy named
                if (!trustEveryone)
                    app.UseForwardedHeaders();

                configure?.Invoke(app);

                app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });
                app.UseWebHopGateway();

                // A standalone gateway has no local content, so an unforwarded request means no server is connected
                app.Run(context =>
                {
                    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                    return Task.CompletedTask;
                });

                return app;
            }
            catch
            {
                // Such as a missing key set: nobody gets the app to dispose, so release its services here
                ((IDisposable)app).Dispose();
                throw;
            }
        }
    }
}
