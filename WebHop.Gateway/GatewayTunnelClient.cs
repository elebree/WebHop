using System.Diagnostics;
using System.Net;
using Yarp.ReverseProxy.Forwarder;

namespace WebHop.Gateway
{
    /// <summary>
    /// The forwarder's HTTP clients and request configs, one of each per HTTP version. Every outgoing connection is
    /// resolved to an idle tunnel stream of the origin named by the destination host, instead of dialing a socket.
    /// Requests to an HTTP/2 origin share one connection until it carries as many as the origin allows
    /// (100 for Kestrel); only then does the client take another tunnel, or wait for a request to finish.
    /// A singleton: it holds the pooled <see cref="HttpMessageInvoker"/>s shared by all requests.
    /// </summary>
    internal sealed class GatewayTunnelClient(TunnelRegistry registry) : IDisposable
    {
        private static readonly TimeSpan ActivityTimeout = TimeSpan.FromSeconds(120);

        // Exact, as there's no TLS in the tunnel to negotiate the version: the origin said it on the handshake
        private static readonly ForwarderRequestConfig Http2Config = new()
        {
            ActivityTimeout = ActivityTimeout,
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };

        private static readonly ForwarderRequestConfig Http11Config = new()
        {
            ActivityTimeout = ActivityTimeout,
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };

        private readonly HttpMessageInvoker http11 = new(CreateHandler(registry));
        private readonly HttpMessageInvoker http2 = new(CreateHttp2Handler(registry));

        /// <summary>What to send requests to the origin with: the client for the HTTP version its tunnels carry.</summary>
        public (HttpMessageInvoker Invoker, ForwarderRequestConfig Config) For(string originId) =>
            registry.SpeaksHttp2(originId) ? (http2, Http2Config) : (http11, Http11Config);

        public void Dispose()
        {
            http11.Dispose();
            http2.Dispose();
        }

        private static SocketsHttpHandler CreateHandler(TunnelRegistry registry) => new()
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false,
            ActivityHeadersPropagator = new ReverseProxyPropagator(DistributedContextPropagator.Current),
            ConnectCallback = (context, ct) => registry.TakeStreamAsync(context.DnsEndPoint.Host, ct),
        };

        private static SocketsHttpHandler CreateHttp2Handler(TunnelRegistry registry)
        {
            var handler = CreateHandler(registry);
            handler.EnableMultipleHttp2Connections = true;
            // An origin that vanished without closing its tunnel would hold up every request sent into it, so
            // tunnels are pinged, and dropped when nothing comes back
            handler.KeepAlivePingDelay = TimeSpan.FromSeconds(15);
            handler.KeepAlivePingTimeout = TimeSpan.FromSeconds(15);
            // With the pings an idle tunnel is known to work, so it's kept: closing it would only make the origin
            // open another, and an origin with a single tunnel unreachable meanwhile
            handler.PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan;
            return handler;
        }
    }
}
