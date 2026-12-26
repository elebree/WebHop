using WebHop.Core;

namespace WebHop.Origin
{
    public sealed class WebHopServerOptions
    {
        /// <summary>
        /// The origin's token (<c>wh_…</c>), issued with <c>webhop token issue</c>. It says the origin id,
        /// what the app serves and, unless the gateway URL is given, where to connect. Defaults to the
        /// WEBHOP_TOKEN environment variable; UseWebHop overrides it with the WebHop:AuthToken setting when
        /// that is present. Sent as a bearer token on every tunnel's WebSocket upgrade, so use a wss://
        /// (https://) gateway outside of development.
        /// </summary>
        public string? AuthToken { get; set; } = Environment.GetEnvironmentVariable(Constants.AuthTokenEnvironmentVariable);

        /// <summary>
        /// Upper bound on the tunnel streams kept open to the gateway. Each carries up to 100 requests (and
        /// visitors' WebSockets) at once, so one is enough for most apps; the gateway fills one before it uses
        /// the next, so more are spares for when it's full or drops. The token's <c>tun</c>, which all processes with
        /// the token share, and the gateway (from its WebSocket budget) may set a lower limit, and the server honors
        /// the smallest — so this is a ceiling, not a guarantee.
        /// </summary>
        public int MaxConnections { get; set; } = 1;

        /// <summary>Upper bound for the delay between reconnect attempts while the gateway is unreachable.</summary>
        public TimeSpan MaxReconnectDelay { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>WebSocket ping interval of tunnel streams.</summary>
        public TimeSpan KeepAliveInterval { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>
        /// Once connected through a hub, request the gateway's status on each name the token serves, so that a web
        /// server with on-demand TLS, such as Caddy, gets the name's certificate before the first visitor waits for
        /// it. Off by default: the tunnel shows the origin's network only the hub's name, and this shows each app's
        /// name too, in the DNS lookup and the TLS handshake.
        /// </summary>
        public bool WarmUpCertificates { get; set; }
    }
}
