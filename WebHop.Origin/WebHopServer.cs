using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WebHop.Core;

namespace WebHop.Origin
{
    /// <summary>
    /// Serves the application through a WebHop gateway instead of a local port. The token
    /// (<see cref="WebHopServerOptions.AuthToken"/>) says where to connect: the first URL it serves, at its
    /// tunnel endpoint. The first configured URL (--urls / applicationUrl), if any, overrides the scheme, host
    /// and port. Internally this is Kestrel whose connections are tunnel streams opened to the gateway.
    /// </summary>
    public sealed class WebHopServer : IServer, IAsyncDisposable
    {
        private readonly WebHopServerOptions options;
        private readonly ILoggerFactory loggerFactory;
        private readonly bool ownsLoggerFactory;
        private WebHopConnectionListenerFactory? listenerFactory;
        private KestrelServer? kestrel;

        public WebHopServer() : this(new WebHopServerOptions())
        {
        }

        public WebHopServer(WebHopServerOptions options, ILoggerFactory? loggerFactory = null)
        {
            this.options = options;
            ownsLoggerFactory = loggerFactory is null;
            this.loggerFactory = loggerFactory ?? LoggerFactory.Create(logging => logging.AddConsole().SetMinimumLevel(LogLevel.Information));

            Features = new FeatureCollection();
            Features.Set<IServerAddressesFeature>(new ServerAddressesFeature());
        }

        public IFeatureCollection Features { get; }

        /// <summary>The origin's token, read when the server starts.</summary>
        public OriginToken? Token { get; private set; }

        /// <summary>How the gateway identifies this origin: the token's <c>sub</c>, once started.</summary>
        public string? OriginId => Token?.Subject;

        /// <summary>The WebSocket URL tunnels connect to, once started.</summary>
        public Uri? TunnelUri { get; private set; }

        /// <summary>Where visitors reach the app, once started.</summary>
        public Uri? PublicUrl { get; private set; }

        /// <summary>Current state of the tunnels to the gateway.</summary>
        public WebHopOriginStatus Status =>
            listenerFactory?.Listener?.Status
            ?? new WebHopOriginStatus(WebHopConnectionState.Connecting, 0, Math.Min(options.MaxConnections, Token?.Tunnels ?? int.MaxValue), null);

        public async Task StartAsync<TContext>(IHttpApplication<TContext> application, CancellationToken ct) where TContext : notnull
        {
            // The gateway rejects every tunnel without one; fail now instead of retrying forever
            if (string.IsNullOrWhiteSpace(options.AuthToken))
                throw new InvalidOperationException(
                    $"No WebHop auth token configured. Set {Constants.AuthTokenEnvironmentVariable}, the {Constants.AuthTokenSetting} setting or WebHopServerOptions.AuthToken.");
            if (!OriginToken.TryParse(options.AuthToken, out var token, out var problem))
                throw new InvalidOperationException($"The WebHop auth token can't be used: {problem}. Issue one with `webhop token issue`.");

            var addresses = Features.Get<IServerAddressesFeature>()?.Addresses;
            // ASPNETCORE_HTTP_PORTS in container images adds http://*:8080, which names no gateway
            var address = addresses?.FirstOrDefault(a => !IsBindingWildcard(a));
            var tunnelUri = GetTunnelUri(address, token);
            Token = token;
            TunnelUri = tunnelUri;
            PublicUrl = token.PublicUrl(tunnelUri);
            if (addresses is { IsReadOnly: false } && address is null)
            {
                // So the host logs where the app is reachable ("Now listening on")
                addresses.Clear();
                addresses.Add(PublicUrl.ToString());
            }

            var logger = loggerFactory.CreateLogger<WebHopServer>();
            if (tunnelUri.Scheme == "ws" && !tunnelUri.IsLoopback)
                logger.LogWarning("The WebHop auth token is sent unencrypted to {Gateway}; use an https:// gateway", tunnelUri.GetLeftPart(UriPartial.Authority));
            if (token.Expires < DateTimeOffset.UtcNow)
                logger.LogWarning("The WebHop auth token expired at {Expires:u}; the gateway refuses it. Issue a new one", token.Expires);

            var kestrelOptions = new KestrelServerOptions
            {
                ApplicationServices = new ServiceCollection().AddSingleton(loggerFactory).BuildServiceProvider(),
            };
            kestrelOptions.Limits.MaxRequestBodySize = null;
            LetVisitorsShareTunnels(kestrelOptions.Limits);
            // No "Server: Kestrel" for visitors to see; a Server header the app sets itself still goes out
            kestrelOptions.AddServerHeader = false;
            // Idle tunnel streams wait for the gateway. Not infinite: Kestrel then aborts every connection within
            // a second (write data rate timeout)
            kestrelOptions.Limits.KeepAliveTimeout = TimeSpan.FromHours(1);
            kestrelOptions.Listen(new WebHopEndPoint(tunnelUri), listen => listen.Protocols = HttpProtocols.Http2);

            listenerFactory = new WebHopConnectionListenerFactory(options, token, loggerFactory);
            kestrel = new KestrelServer(Options.Create(kestrelOptions), listenerFactory, loggerFactory);

            await kestrel.StartAsync(new ForwardedHeadersApplication<TContext>(application), ct);
        }

        public Task StopAsync(CancellationToken ct)
        {
            return kestrel?.StopAsync(ct) ?? Task.CompletedTask;
        }

        public void Dispose()
        {
            kestrel?.Dispose();
            if (ownsLoggerFactory)
                loggerFactory.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        /// <summary>
        /// Lifts the limits with which Kestrel ends or holds up a whole connection because of one request. To Kestrel
        /// a connection is one client; a tunnel is the requests of many visitors, and none of them may end it for the
        /// others. Visitors are held to such limits by the gateway, where each has a connection of their own.
        /// </summary>
        private static void LetVisitorsShareTunnels(KestrelServerLimits limits)
        {
            // Kestrel times how fast a connection as a whole moves data, so one stalled download or upload would end it
            limits.MinRequestBodyDataRate = null;
            limits.MinResponseDataRate = null;

            // Room for whatever headers the gateway let through, and for those it adds. Requests beyond these limits
            // fail, and far beyond them the connection does
            limits.MaxRequestHeaderCount = 10_000;
            limits.MaxRequestHeadersTotalSize = 1024 * 1024;
            limits.Http2.MaxRequestHeaderFieldSize = 1024 * 1024;

            // Data the app hasn't read yet counts against its own request's window and the connection's. By default
            // two uploads that the app is slow to read fill the latter, and all others wait
            limits.Http2.InitialConnectionWindowSize = limits.Http2.MaxStreamsPerConnection * limits.Http2.InitialStreamWindowSize;

            // Kestrel refuses requests while the app is still busy with too many cancelled ones, and ends the
            // connection of a client that goes on regardless. The refusals are enough: they end when the app catches up.
            // There is no option for it, only this setting, which Kestrel reads once per process. It is a number per
            // second; 0 would turn the check off, but then Kestrel may hang when it closes a faulty connection
            const string maxRefusals = "Microsoft.AspNetCore.Server.Kestrel.Http2.MaxEnhanceYourCalmCount";
            if (AppContext.GetData(maxRefusals) is null)
                AppContext.SetData(maxRefusals, 1_000_000);
        }

        /// <summary>
        /// The WebSocket URL tunnels connect to: the scheme, host and port of <paramref name="address"/> when
        /// given, else of the token's first URL or pattern, at the token's tunnel endpoint.
        /// </summary>
        internal static Uri GetTunnelUri(string? address, OriginToken token)
        {
            Uri? gateway = null;
            if (address is not null)
            {
                if (!Uri.TryCreate(address, UriKind.Absolute, out gateway))
                    throw new InvalidOperationException($"The WebHop gateway URL `{address}` is not a URL.");
                // The token says what the app serves (aud) and the gateway path (gw)
                if (gateway.AbsolutePath != "/" || gateway.Query.Length > 0 || gateway.Fragment.Length > 0)
                    throw new InvalidOperationException(
                        $"The WebHop gateway URL {address} has a path. It takes the scheme, host and port only: the token's aud says what the app serves, and its gw the gateway path.");
            }

            try
            {
                return token.TunnelUri(gateway)
                    ?? throw new InvalidOperationException(
                        $"The WebHop auth token serves only paths ({string.Join(", ", token.Audience)}), so it needs the gateway's URL: pass it with --urls or applicationUrl.");
            }
            catch (FormatException ex)
            {
                throw new InvalidOperationException(ex.Message);
            }
        }

        /// <summary>A listening address such as http://*:8080 or http://+:80, which binds every interface but names no host.</summary>
        internal static bool IsBindingWildcard(string address)
        {
            var start = address.IndexOf("://", StringComparison.Ordinal);
            if (start < 0)
                return false;
            var host = address[(start + 3)..];
            var end = host.StartsWith('[') ? host.IndexOf(']') + 1 : host.IndexOfAny([':', '/']);
            if (end > 0)
                host = host[..end];
            return host is "*" or "+" or "0.0.0.0" or "[::]";
        }
    }
}
