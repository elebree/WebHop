using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace WebHop.Origin
{
    /// <summary>
    /// Shows the application a visitor's WebSocket as the HTTP/1.1 upgrade it was written for. Through a tunnel it
    /// comes in HTTP/2's form, an extended <c>CONNECT</c> (RFC 8441), which endpoints for <c>GET</c> don't match and
    /// code that looks for the <c>Upgrade</c> header doesn't recognize.
    /// </summary>
    internal sealed class WebSocketUpgradeFeature : IHttpUpgradeFeature, IHttpRequestBodyDetectionFeature, IHttpResponseFeature
    {
        private readonly IHttpExtendedConnectFeature connect;
        private readonly IHttpResponseFeature response;
        /// <summary>The status the application set, and the one sent for it.</summary>
        private int status, sent;

        private WebSocketUpgradeFeature(IHttpExtendedConnectFeature connect, IHttpResponseFeature response)
        {
            this.connect = connect;
            this.response = response;
            StatusCode = response.StatusCode;
        }

        /// <summary>Turns <paramref name="request"/> into an upgrade if it's a WebSocket; leaves any other as it is.</summary>
        public static void Apply(IFeatureCollection features, IHttpRequestFeature request)
        {
            if (features.Get<IHttpExtendedConnectFeature>() is not { IsExtendedConnect: true, Protocol: "websocket" } connect
                || features.Get<IHttpResponseFeature>() is not { } response)
                return;

            request.Method = HttpMethods.Get;
            request.Protocol = HttpProtocol.Http11;
            request.Headers.Connection = "Upgrade";
            request.Headers.Upgrade = "websocket";
            // HTTP/2 has no key, but applications check for one. Any will do: the gateway answers the visitor's own
            request.Headers.SecWebSocketKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));

            var upgrade = new WebSocketUpgradeFeature(connect, response);
            features.Set<IHttpUpgradeFeature>(upgrade);
            features.Set<IHttpRequestBodyDetectionFeature>(upgrade);
            features.Set<IHttpResponseFeature>(upgrade);
            // While this one is there, the WebSocket middleware expects a CONNECT
            features.Set<IHttpExtendedConnectFeature>(null);
        }

        public bool IsUpgradableRequest => true;

        /// <summary>
        /// An upgrade has no body. .NET 7 says that a <c>CONNECT</c> has one, and a proxy in the application would
        /// send it along.
        /// </summary>
        public bool CanHaveBody => false;

        /// <summary>
        /// Accepts the WebSocket. HTTP/2 does that with 200 and without the headers of an upgrade, while the
        /// application, and with it its request log, sees the 101 it's used to.
        /// </summary>
        public async Task<Stream> UpgradeAsync()
        {
            response.StatusCode = sent = StatusCodes.Status200OK;
            status = StatusCodes.Status101SwitchingProtocols;
            Headers.Remove("Connection");
            Headers.Remove("Upgrade");
            Headers.Remove("Sec-WebSocket-Accept");
            return await connect.AcceptAsync();
        }

        /// <summary>
        /// The status as the application set it. An application may answer a WebSocket with an ordinary page, such as
        /// the fallback of a single-page app. In HTTP/1.1 the visitor's handshake then fails, as the status isn't
        /// 101. In HTTP/2 any success would tell the visitor that the WebSocket is open, so 400 is sent instead.
        /// </summary>
        public int StatusCode
        {
            // The server sets another one itself when the application throws
            get => response.StatusCode == sent ? status : response.StatusCode;
            set
            {
                var send = value is >= 200 and < 300 ? StatusCodes.Status400BadRequest : value;
                response.StatusCode = send;
                (status, sent) = (value, send);
            }
        }

        public string? ReasonPhrase { get => response.ReasonPhrase; set => response.ReasonPhrase = value; }
        public IHeaderDictionary Headers { get => response.Headers; set => response.Headers = value; }
        [Obsolete("Use IHttpResponseBodyFeature.Stream instead.")]
        public Stream Body { get => response.Body; set => response.Body = value; }
        public bool HasStarted => response.HasStarted;
        public void OnStarting(Func<object, Task> callback, object state) => response.OnStarting(callback, state);
        public void OnCompleted(Func<object, Task> callback, object state) => response.OnCompleted(callback, state);
    }
}
