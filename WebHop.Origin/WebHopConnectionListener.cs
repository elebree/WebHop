using System.IO.Pipelines;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging;
using WebHop.Core;

namespace WebHop.Origin
{
    /// <summary>Kestrel endpoint that is reached through a WebHop gateway.</summary>
    internal sealed class WebHopEndPoint(Uri tunnelUri) : EndPoint
    {
        public Uri TunnelUri => tunnelUri;
        public override string ToString() => tunnelUri.ToString();
    }

    internal sealed class WebHopConnectionListenerFactory(WebHopServerOptions options, OriginToken token, ILoggerFactory loggerFactory) : IConnectionListenerFactory
    {
        public WebHopConnectionListener? Listener { get; private set; }

        public ValueTask<IConnectionListener> BindAsync(EndPoint endpoint, CancellationToken ct)
        {
            if (endpoint is not WebHopEndPoint webHopEndPoint)
                throw new NotSupportedException($"{endpoint.GetType()} is not supported by the WebHop transport.");

            Listener = new WebHopConnectionListener(webHopEndPoint, options, token, loggerFactory.CreateLogger<WebHopServer>());
            return ValueTask.FromResult<IConnectionListener>(Listener);
        }
    }

    /// <summary>
    /// Keeps up to <see cref="WebHopServerOptions.MaxConnections"/> tunnel streams open to the gateway, no more
    /// than the token's <c>tun</c> and the gateway allow, and hands each one to Kestrel as an accepted connection.
    /// </summary>
    internal sealed class WebHopConnectionListener(WebHopEndPoint endpoint, WebHopServerOptions options, OriginToken token, ILogger logger) : IConnectionListener
    {
        private enum Failure { None, Unreachable, Unauthorized, Forbidden, Conflict, Refused }

        // Pulsed when a tunnel closes, so a parked AcceptAsync can open a replacement.
        private readonly SemaphoreSlim room = new(0);
        private readonly CancellationTokenSource unbind = new();
        private readonly string gateway = endpoint.TunnelUri.GetLeftPart(UriPartial.Path);
        private int open;
        // Per-origin tunnel cap the gateway advertised on the handshake; 0 until learned (then unlimited stays 0).
        private volatile int advertisedCap;

        /// <summary>The smallest of the configured ceiling, the token's tun and any cap the gateway advertised.</summary>
        private int EffectiveMax
        {
            get
            {
                var max = Math.Min(options.MaxConnections, token.Tunnels);
                return advertisedCap > 0 ? Math.Min(max, advertisedCap) : max;
            }
        }

        // Kestrel calls AcceptAsync one at a time, so these are only written there;
        // Status reads the volatile ones from other threads.
        // Each kind of failure is logged once; repeats go to Debug until the state changes.
        private volatile bool connected;
        private volatile Failure lastFailure;
        private volatile string? lastError;
        private bool refusalLogged;
        // Written by the warm-up in the background: the error before the state, so whoever reads the state first
        // sees the error that goes with it
        private volatile WebHopWarmUpState warmUp;
        private volatile string? warmUpError;

        public EndPoint EndPoint => endpoint;

        public WebHopOriginStatus Status
        {
            get
            {
                var count = Volatile.Read(ref open);
                var state = count > 0 ? WebHopConnectionState.Online
                    : lastFailure switch
                    {
                        Failure.Unauthorized => WebHopConnectionState.Unauthorized,
                        Failure.Forbidden => WebHopConnectionState.Forbidden,
                        Failure.Conflict => WebHopConnectionState.Conflict,
                        Failure.Unreachable => WebHopConnectionState.Offline,
                        // All tunnels dropped after being online: reconnecting, even before an attempt failed
                        _ when connected => WebHopConnectionState.Offline,
                        _ => WebHopConnectionState.Connecting,
                    };
                return new WebHopOriginStatus(state, count, EffectiveMax, lastError, warmUp, warmUpError);
            }
        }

        public async ValueTask<ConnectionContext?> AcceptAsync(CancellationToken ct)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, unbind.Token);
            try
            {
                // Keep EffectiveMax tunnels open; a closed tunnel frees a slot. Kestrel calls AcceptAsync
                // one at a time, so this gate needs no extra locking.
                while (Volatile.Read(ref open) >= EffectiveMax)
                    await room.WaitAsync(cts.Token);

                var delay = TimeSpan.FromSeconds(1);
                while (true)
                {
                    var webSocket = new ClientWebSocket();
                    webSocket.Options.KeepAliveInterval = options.KeepAliveInterval;
                    webSocket.Options.CollectHttpResponseDetails = true;
                    webSocket.Options.AddSubProtocol(Constants.Http2Subprotocol);
                    if (!string.IsNullOrEmpty(options.AuthToken))
                        webSocket.Options.SetRequestHeader("Authorization", "Bearer " + options.AuthToken);
                    try
                    {
                        await webSocket.ConnectAsync(endpoint.TunnelUri, cts.Token);
                        // A gateway from before HTTP/2 tunnels accepts this one and would send HTTP/1.1 into it
                        if (webSocket.SubProtocol != Constants.Http2Subprotocol)
                            throw new NotSupportedException("the gateway doesn't support HTTP/2 tunnels; update it to this app's WebHop version");
                        LearnAdvertisedCap(webSocket);
                        OnConnected(Interlocked.Increment(ref open));
                        return new WebHopConnection(new TunnelStream(webSocket), endpoint, () =>
                        {
                            Interlocked.Decrement(ref open);
                            room.Release();
                        });
                    }
                    catch (Exception ex) when (!cts.IsCancellationRequested)
                    {
                        // An accepted handshake says nothing about why the tunnel can't be used; the exception does
                        var status = webSocket.HttpStatusCode is HttpStatusCode.SwitchingProtocols ? 0 : webSocket.HttpStatusCode;
                        webSocket.Dispose();
                        delay = OnFailed(status, ex, delay);
                        await Task.Delay(delay, cts.Token);
                        delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, options.MaxReconnectDelay.Ticks));
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Kestrel expects null once the listener is unbound
                return null;
            }
        }

        /// <summary>Reads the per-origin tunnel cap the gateway advertised on the handshake, if any.</summary>
        private void LearnAdvertisedCap(ClientWebSocket webSocket)
        {
            if (webSocket.HttpResponseHeaders is not { } headers)
                return;
            foreach (var header in headers)
            {
                if (!string.Equals(header.Key, Headers.XWebhopMaxConnections, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (int.TryParse(header.Value.FirstOrDefault(), out var value) && value > 0)
                    advertisedCap = value;
                return;
            }
        }

        private void OnConnected(int count)
        {
            if (!connected)
            {
                connected = true;
                logger.LogInformation("Connected to WebHop gateway {Gateway} as {OriginId}", gateway, token.Subject);
                if (options.WarmUpCertificates)
                    _ = WarmUpCertificatesAsync(unbind.Token);
            }

            var max = EffectiveMax;
            if (count >= max)
            {
                if (refusalLogged)
                    logger.LogInformation("All {Max} tunnels to the WebHop gateway are open now", max);
                else
                    logger.LogDebug("All {Max} tunnels to the WebHop gateway are open", max);
                refusalLogged = false;
            }
            else
            {
                logger.LogDebug("Tunnel {Count}/{Max} to the WebHop gateway open", count, max);
            }

            // A refusal stays relevant until all tunnels are open
            if (!refusalLogged)
                lastError = null;
            lastFailure = Failure.None;
        }

        /// <summary>How long a web server may take to get a certificate, which it does while it holds the handshake.</summary>
        internal static readonly TimeSpan WarmUpTimeout = TimeSpan.FromMinutes(2);

        /// <summary>
        /// The gateway's status on each name a token for a hub serves exactly, other than the hub, at the gateway
        /// path of <paramref name="tunnelUri"/>. Requested once the origin is connected, with
        /// <see cref="WebHopServerOptions.WarmUpCertificates"/>, so that a web server with on-demand TLS, such as Caddy,
        /// gets a name's certificate then and not at its first visitor's handshake. The gateway answers its status
        /// itself, so the request never reaches the app. A name under a pattern gets no certificate on demand, and
        /// without a hub the origin connected on its own name, which has one already.
        /// </summary>
        internal static IReadOnlyList<Uri> WarmUpUrls(OriginToken token, Uri tunnelUri)
        {
            if (!token.Gateway.IsHub)
                return [];
            var hub = AudienceEntry.HostKey(tunnelUri.Host);
            return [.. token.Audience
                .Where(e => e is { Scheme: "https", IsPattern: false } && e.Host != hub)
                .Select(e => new UriBuilder("https", e.Host, e.Port, tunnelUri.AbsolutePath + "/status").Uri)
                .Distinct()];
        }

        /// <summary>
        /// Requests the <see cref="WarmUpUrls"/> in the background, and says how that went in <see cref="Status"/>;
        /// a failure is logged too.
        /// </summary>
        private async Task WarmUpCertificatesAsync(CancellationToken ct)
        {
            var urls = WarmUpUrls(token, endpoint.TunnelUri);
            if (urls.Count == 0)
                return;

            warmUpError = null;
            warmUp = WebHopWarmUpState.Running;
            using var client = new HttpClient { Timeout = WarmUpTimeout };
            var failures = await Task.WhenAll(urls.Select(url => WarmUpAsync(client, url, ct)));
            // Unbound: the origin is stopping
            if (ct.IsCancellationRequested)
                return;

            warmUpError = failures.FirstOrDefault(f => f is not null);
            warmUp = warmUpError is null ? WebHopWarmUpState.Ready : WebHopWarmUpState.Failed;
        }

        /// <summary>Requests <paramref name="url"/>: null when the gateway answered, else the name and why not.</summary>
        private async Task<string?> WarmUpAsync(HttpClient client, Uri url, CancellationToken ct)
        {
            try
            {
                using var response = await client.GetAsync(url, ct);
                if (response.IsSuccessStatusCode)
                {
                    logger.LogDebug("The certificate of {Host} is ready", url.Host);
                    return null;
                }

                logger.LogWarning("{Url} answered {Status}, not the WebHop gateway's status: {Host} may lead elsewhere",
                    url, (int)response.StatusCode, url.Host);
                return $"{url.Host}: HTTP {(int)response.StatusCode} instead of the gateway's status";
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                var reason = ex is TaskCanceledException ? $"no answer within {WarmUpTimeout.TotalSeconds:0}s" : ex.GetBaseException().Message;
                logger.LogWarning("Cannot reach {Url} to get the certificate of {Host} ready: {Reason}. Its first visitor may wait for it, or fail to connect",
                    url, url.Host, reason);
                return $"{url.Host}: {reason}";
            }
            catch (Exception)
            {
                // Unbound: the origin is stopping, and nobody reads the result
                return null;
            }
        }

        /// <summary>Logs the failure and returns the delay before the next attempt.</summary>
        private TimeSpan OnFailed(HttpStatusCode status, Exception ex, TimeSpan delay)
        {
            var current = Volatile.Read(ref open);
            var max = EffectiveMax;
            var reason = status != 0 ? $"HTTP {(int)status}" : ex.Message;
            var host = endpoint.TunnelUri.Host;
            // 401: a bad, expired or revoked token; 429: the gateway holds off this address after too many refused
            // tokens, a token problem too; 403: the token doesn't cover the host; 409: the origin id is connected
            // with a token for something else. Refused only when the gateway's host answered otherwise (e.g.
            // Azure's 503 beyond its WebSocket limit); failing to connect at all is an outage, even while the
            // last tunnels are still closing.
            var failure = status switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests => Failure.Unauthorized,
                HttpStatusCode.Forbidden => Failure.Forbidden,
                HttpStatusCode.Conflict => Failure.Conflict,
                _ when status != 0 && current > 0 => Failure.Refused,
                _ => Failure.Unreachable,
            };

            lastError = failure switch
            {
                Failure.Unauthorized when status == HttpStatusCode.TooManyRequests =>
                    "the gateway refused tokens too often from this address and holds off its tunnels for a minute",
                Failure.Unauthorized when token.Expires < DateTimeOffset.UtcNow =>
                    $"the auth token expired at {token.Expires.UtcDateTime:yyyy-MM-dd HH:mm} UTC; issue a new one",
                Failure.Unauthorized => "the gateway rejected the auth token",
                Failure.Forbidden => $"the gateway refused the token on {host}: what it serves doesn't cover that host, or the gateway doesn't allow it",
                Failure.Conflict => $"origin id {token.Subject} is connected with a token that serves something else; stop that process or give this one its own token",
                Failure.Refused => $"the gateway refused tunnel {current + 1}/{max} ({reason}); other processes with this token hold its tunnels, or the host limits concurrent WebSockets",
                _ => reason,
            };

            switch (failure)
            {
                case Failure.Unauthorized or Failure.Forbidden or Failure.Conflict:
                    if (lastFailure != failure)
                        logger.LogError("WebHop gateway {Gateway} refused the tunnel: {Error} ({Variable} / {Setting}). Retrying with backoff up to {Max}s",
                            gateway, lastError, Constants.AuthTokenEnvironmentVariable, Constants.AuthTokenSetting, options.MaxReconnectDelay.TotalSeconds);
                    else
                        logger.LogDebug("WebHop gateway still refuses the tunnel ({Reason}). Retrying in {Delay}s", reason, delay.TotalSeconds);
                    break;

                case Failure.Refused:
                    // The gateway works, since other tunnels are open, but it won't take more. Usually the host
                    // limits concurrent WebSockets, or other processes share the token's tunnels. Retrying fast
                    // would only produce more refusals.
                    delay = options.MaxReconnectDelay;
                    if (!refusalLogged)
                    {
                        refusalLogged = true;
                        logger.LogWarning(
                            "WebHop gateway {Gateway} refused tunnel {Next}/{Max} ({Reason}) while {Open} are open. " +
                            "Other processes with this token may hold its tunnels, or the host limits concurrent WebSockets " +
                            "(Azure App Service Free plan: 5 per instance). Serving with {Open} tunnels and retrying every {Delay}s; " +
                            "set WebHop:MaxConnections to {Suggested} to stop retrying and leave room for visitors' own WebSockets",
                            gateway, current + 1, max, reason, current, current, delay.TotalSeconds, Math.Max(1, current - 1));
                    }
                    else
                    {
                        logger.LogDebug("WebHop gateway refused tunnel {Next}/{Max} ({Reason}). Retrying in {Delay}s", current + 1, max, reason, delay.TotalSeconds);
                    }
                    break;

                default:
                    if (lastFailure != Failure.Unreachable)
                        logger.LogWarning("Cannot reach WebHop gateway {Gateway}: {Reason}. Retrying with backoff up to {Max}s",
                            gateway, reason, options.MaxReconnectDelay.TotalSeconds);
                    else
                        logger.LogDebug("WebHop gateway still unreachable ({Reason}). Retrying in {Delay}s", reason, delay.TotalSeconds);
                    connected = false;
                    refusalLogged = false;
                    break;
            }

            lastFailure = failure;
            return delay;
        }

        public ValueTask UnbindAsync(CancellationToken ct)
        {
            unbind.Cancel();
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            unbind.Cancel();
            unbind.Dispose();
            room.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// A tunnel stream as a Kestrel connection. Like Kestrel's socket transport, it receives in the
    /// background so that Kestrel notices a closed tunnel (and fires RequestAborted) while a request runs.
    /// </summary>
    internal sealed class WebHopConnection : ConnectionContext
    {
        private readonly TunnelStream stream;
        private readonly Action onClosed;
        private readonly Pipe input = new();
        private readonly Pipe output = new();
        private readonly CancellationTokenSource connectionClosed = new();
        private readonly Task receiving;
        private readonly Task sending;
        private int disposed;

        public WebHopConnection(TunnelStream stream, EndPoint endpoint, Action onClosed)
        {
            this.stream = stream;
            this.onClosed = onClosed;
            Transport = new DuplexPipe(input.Reader, output.Writer);
            LocalEndPoint = endpoint;
            receiving = ReceiveAsync();
            sending = SendAsync();
        }

        public override string ConnectionId { get; set; } = Guid.NewGuid().ToString("N");
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override IDictionary<object, object?> Items { get; set; } = new Dictionary<object, object?>();
        public override IDuplexPipe Transport { get; set; }

        /// <summary>Kestrel aborts the running request (RequestAborted) when this fires.</summary>
        public override CancellationToken ConnectionClosed
        {
            get => connectionClosed.Token;
            set => throw new NotSupportedException();
        }

        public override void Abort(ConnectionAbortedException abortReason)
        {
            stream.Abort();
            output.Reader.CancelPendingRead();
        }

        public override async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                return;

            // Like Kestrel's socket transport, complete the pipe ends Kestrel used; otherwise the send
            // loop waits for more output until Kestrel's shutdown timeout (30s) aborts the connection
            await output.Writer.CompleteAsync();
            await input.Reader.CompleteAsync();

            await sending;
            await stream.DisposeAsync();
            await receiving;
            onClosed();
        }

        private async Task ReceiveAsync()
        {
            Exception? error = null;
            var remoteClosed = true;
            try
            {
                while (true)
                {
                    var read = await stream.ReadAsync(input.Writer.GetMemory(4096));
                    if (read == 0)
                        break;

                    input.Writer.Advance(read);
                    var flush = await input.Writer.FlushAsync();
                    if (flush.IsCompleted || flush.IsCanceled)
                    {
                        // Kestrel stopped reading; the tunnel itself is still fine
                        remoteClosed = false;
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                error = new ConnectionResetException(ex.Message, ex);
            }

            await input.Writer.CompleteAsync(error);

            if (remoteClosed)
                ThreadPool.UnsafeQueueUserWorkItem(static cts => cts.Cancel(), connectionClosed, preferLocal: false);
        }

        private async Task SendAsync()
        {
            try
            {
                while (true)
                {
                    var result = await output.Reader.ReadAsync();
                    if (result.IsCanceled)
                        break;

                    foreach (var segment in result.Buffer)
                        await stream.WriteAsync(segment);
                    output.Reader.AdvanceTo(result.Buffer.End);

                    if (result.IsCompleted)
                        break;
                }
            }
            catch
            {
                // The tunnel is gone; Kestrel learns about it from the receive side
            }
            finally
            {
                await output.Reader.CompleteAsync();
                // Kestrel is done writing: close the tunnel so the gateway sees end of stream
                await stream.DisposeAsync();
            }
        }

        private sealed class DuplexPipe(PipeReader input, PipeWriter output) : IDuplexPipe
        {
            public PipeReader Input => input;
            public PipeWriter Output => output;
        }
    }
}
