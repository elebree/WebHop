using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;
using WebHop.Core;
using WebHop.Origin;
using WebHop.Tests.Infrastructure;

namespace WebHop.Tests.Integration
{
    /// <summary>
    /// Many requests in one tunnel: that they run at once, that what one visitor does leaves the others' requests
    /// alone, and how origin and gateway agree on what the tunnel carries. The tests mostly wait, each on a gateway of
    /// its own, so they run side by side.
    /// </summary>
    [Parallelizable(ParallelScope.All)]
    public class Http2TunnelTests
    {
        [Test]
        public async Task One_tunnel_serves_many_requests_at_once()
        {
            await using var gateway = await TestGateway.StartAsync();
            await using var app = await TunnelApp.StartAsync(gateway, maxConnections: 1);
            await app.WaitForTunnelsAsync();

            var stopwatch = Stopwatch.StartNew();
            await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => gateway.Client.GetStringAsync("/slow/1000")));

            // One at a time would take 50 s
            Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)));
            Assert.That(gateway.Registry.OpenTunnels(app.Server.OriginId!), Is.EqualTo(1));
        }

        [Test]
        public async Task Requests_beyond_what_a_tunnel_carries_wait_for_their_turn()
        {
            await using var gateway = await TestGateway.StartAsync();
            await using var app = await TunnelApp.StartAsync(gateway, maxConnections: 1);
            await app.WaitForTunnelsAsync();

            // Kestrel allows 100 at once per connection
            var answers = await Task.WhenAll(Enumerable.Range(0, 250).Select(_ => gateway.Client.GetStringAsync("/slow/200")));

            Assert.That(answers, Is.All.EqualTo("done"));
        }

        [Test]
        public async Task A_visitor_disconnecting_leaves_other_requests_in_the_tunnel_alone()
        {
            await using var gateway = await TestGateway.StartAsync();
            await using var app = await TunnelApp.StartAsync(gateway, maxConnections: 1);
            await app.WaitForTunnelsAsync();
            var other = gateway.Client.GetStringAsync("/slow/2000");

            using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500)))
                await Assert.CatchAsync<OperationCanceledException>(() => gateway.Client.GetAsync("/wait-for-abort", cts.Token));

            await app.RequestAborted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.That(await other, Is.EqualTo("done"));
        }

        [Test]
        public async Task A_stalled_download_leaves_other_requests_in_the_tunnel_alone()
        {
            await using var gateway = await TestGateway.StartAsync();
            await using var app = await TunnelApp.StartAsync(gateway, maxConnections: 1);
            await app.WaitForTunnelsAsync();
            WithoutDataRates(gateway);

            using var stalled = await VisitAsync(gateway, "GET /bytes/200000000 HTTP/1.1\r\nHost: {0}\r\n\r\n");
            var other = gateway.Client.GetStringAsync("/slow/3000");

            Assert.That(await other, Is.EqualTo("done"));
            Assert.That(await gateway.Client.GetStringAsync("/ping"), Is.EqualTo("pong"));
        }

        [Test]
        public async Task A_stalled_upload_leaves_other_requests_in_the_tunnel_alone()
        {
            await using var gateway = await TestGateway.StartAsync();
            await using var app = await TunnelApp.StartAsync(gateway, maxConnections: 1);
            await app.WaitForTunnelsAsync();
            WithoutDataRates(gateway);

            using var stalled = await VisitAsync(gateway, "POST /count HTTP/1.1\r\nHost: {0}\r\nContent-Length: 1000000\r\n\r\nabc");
            // Longer than the 5 s after which Kestrel by default gives up on a connection that sends too little
            var other = gateway.Client.GetStringAsync("/slow/8000");

            Assert.That(await other, Is.EqualTo("done"));
            Assert.That(await gateway.Client.GetStringAsync("/ping"), Is.EqualTo("pong"));
        }

        [Test]
        public async Task Uploads_the_app_has_not_read_yet_leave_other_uploads_in_the_tunnel_alone()
        {
            await using var gateway = await TestGateway.StartAsync();
            await using var app = await TunnelApp.StartAsync(gateway, maxConnections: 1);
            await app.WaitForTunnelsAsync();

            // Together more than Kestrel by default takes in on one connection before the app reads it
            var stopwatch = Stopwatch.StartNew();
            var unread = Enumerable.Range(0, 3).Select(_ => gateway.Client.PostAsync("/count-late/6000", new ByteArrayContent(new byte[2_000_000]))).ToList();
            await Task.Delay(1000);
            using var other = await gateway.Client.PostAsync("/count", new ByteArrayContent(new byte[100_000]));

            Assert.That(await other.Content.ReadAsStringAsync(), Is.EqualTo("100000"));
            Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(6)), "the other upload didn't wait for the app to read the first ones");
            foreach (var response in await Task.WhenAll(unread))
                Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("2000000"));
        }

        [Test]
        public async Task Many_cancelled_requests_leave_other_requests_in_the_tunnel_alone()
        {
            await using var gateway = await TestGateway.StartAsync();
            await using var app = await TunnelApp.StartAsync(gateway, maxConnections: 1);
            await app.WaitForTunnelsAsync();
            var other = gateway.Client.GetStringAsync("/slow/5000");

            // The app goes on with them for a while, and at 200 Kestrel refuses more. By default it would end the
            // connection after 100 refusals
            for (var i = 0; i < 6; i++)
            {
                await Task.WhenAll(Enumerable.Range(0, 90).Select(async _ =>
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
                    try
                    {
                        (await gateway.Client.GetAsync("/slow/3000", cts.Token)).Dispose();
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }));
            }

            Assert.That(await other, Is.EqualTo("done"));
            Assert.That(await gateway.Client.GetStringAsync("/ping"), Is.EqualTo("pong"));
        }

        [Test]
        public async Task Requests_after_a_WebSocket_in_the_same_tunnel_are_ordinary_again()
        {
            // Kestrel reuses what it keeps per request, which the origin changes for a WebSocket
            await using var gateway = await TestGateway.StartAsync();
            await using var app = await TunnelApp.StartAsync(gateway, maxConnections: 1);
            await app.WaitForTunnelsAsync();

            for (var i = 0; i < 20; i++)
            {
                using (var webSocket = new ClientWebSocket())
                {
                    await webSocket.ConnectAsync(new Uri(gateway.Url.Replace("http://", "ws://") + "/map-get/echo-ws"), CancellationToken.None);
                    await webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
                }
                Assert.That(await gateway.Client.GetStringAsync("/ping"), Is.EqualTo("pong"));
                using var upload = await gateway.Client.PostAsync("/count", new ByteArrayContent(new byte[500]));
                Assert.That(await upload.Content.ReadAsStringAsync(), Is.EqualTo("500"));
            }
        }

        [TestCase(1, 31_000, TestName = "Headers_the_gateway_accepts_reach_the_app_and_leave_other_requests_alone(one long)")]
        // The gateway adds a few of its own, more than Kestrel by default accepts altogether
        [TestCase(97, 200, TestName = "Headers_the_gateway_accepts_reach_the_app_and_leave_other_requests_alone(many)")]
        public async Task Headers_the_gateway_accepts_reach_the_app_and_leave_other_requests_alone(int count, int length)
        {
            await using var gateway = await TestGateway.StartAsync();
            await using var app = await TunnelApp.StartAsync(gateway, maxConnections: 1);
            await app.WaitForTunnelsAsync();
            var other = gateway.Client.GetStringAsync("/slow/1000");
            await Task.Delay(300);

            using var request = new HttpRequestMessage(HttpMethod.Get, "/ping");
            for (var i = 0; i < count; i++)
                request.Headers.Add($"X-Test-{i}", new string('a', length));
            using var response = await gateway.Client.SendAsync(request);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(await other, Is.EqualTo("done"));
        }

        [Test]
        public async Task An_origin_that_offers_no_http2_gets_http11()
        {
            // A small device, which answers one plain request after the other
            await using var gateway = await TestGateway.StartAsync();
            await using var tunnel = await RawTunnel.OpenAsync(gateway, TestKeys.Token());
            Assert.That(tunnel.Socket.SubProtocol, Is.Null);
            var device = new TunnelStream(tunnel.Socket);

            for (var i = 0; i < 2; i++)
            {
                var visit = gateway.Client.GetStringAsync("/status");
                Assert.That(await ReadHeadAsync(device), Does.StartWith("GET /status HTTP/1.1\r\n"));
                await device.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok"u8.ToArray());
                Assert.That(await visit.WaitAsync(TimeSpan.FromSeconds(10)), Is.EqualTo("ok"));
            }
        }

        [Test]
        public async Task A_browser_can_offer_http2_and_send_its_settings_first()
        {
            await using var gateway = await TestGateway.StartAsync();
            await using var tunnel = await RawTunnel.OpenAsync(gateway, TestKeys.Token(), inSubprotocol: true, http2: true);
            Assert.That(tunnel.Socket.SubProtocol, Is.EqualTo(Constants.Http2Subprotocol));
            var tab = new TunnelStream(tunnel.Socket);

            // HTTP/2 lets a server send them before it hears from the client; the idle tunnel stays open
            await tab.WriteAsync(new byte[] { 0, 0, 0, 4, 0, 0, 0, 0, 0 });
            await Task.Delay(500);
            Assert.That(gateway.Registry.OriginCount, Is.EqualTo(1));

            using var cts = new CancellationTokenSource();
            var visit = gateway.Client.GetAsync("/", cts.Token);
            Assert.That(await ReadHeadAsync(tab), Is.EqualTo("PRI * HTTP/2.0\r\n\r\n"));
            await cts.CancelAsync();
            await Assert.CatchAsync<OperationCanceledException>(() => visit);
        }

        [Test]
        public async Task A_browser_tab_that_closes_after_its_settings_is_disconnected()
        {
            await using var gateway = await TestGateway.StartAsync();
            await using (var tunnel = await RawTunnel.OpenAsync(gateway, TestKeys.Token(), http2: true))
            {
                await new TunnelStream(tunnel.Socket).WriteAsync(new byte[] { 0, 0, 0, 4, 0, 0, 0, 0, 0 });
                await Task.Delay(300);
                Assert.That(gateway.Registry.OriginCount, Is.EqualTo(1));
            }

            await Eventually.TrueAsync(() => gateway.Registry.OriginCount == 0, "the gateway drops the closed tab");
        }

        [Test]
        public async Task An_app_says_that_its_gateway_is_too_old_for_http2()
        {
            // Accepts tunnels as gateways did before HTTP/2: without a word about what they carry
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = AppContext.BaseDirectory });
            builder.Logging.ClearProviders();
            builder.WebHost.UseSetting(WebHostDefaults.ServerUrlsKey, "http://127.0.0.1:0");
            await using var old = builder.Build();
            old.UseWebSockets();
            old.Run(async context =>
            {
                using var webSocket = await context.WebSockets.AcceptWebSocketAsync();
                await webSocket.ReceiveAsync(new byte[1], context.RequestAborted);
            });
            await old.StartAsync();

            await using var app = await TunnelApp.StartAsync(old.Urls.Single(), TestKeys.Token());

            await Eventually.TrueAsync(() => app.Server.Status.State == WebHopConnectionState.Offline, "app gives up on the gateway");
            Assert.That(app.Server.Status.LastError, Does.Contain("doesn't support HTTP/2 tunnels"));
        }

        /// <summary>
        /// Lets visitors of <paramref name="gateway"/> stall for as long as they like, as a gateway behind another
        /// web server does. Kestrel would disconnect them after a few seconds, about when the origin's would act too.
        /// </summary>
        private static void WithoutDataRates(TestGateway gateway)
        {
            var limits = gateway.App.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value.Limits;
            limits.MinRequestBodyDataRate = null;
            limits.MinResponseDataRate = null;
        }

        /// <summary>Sends a request, with the gateway's host for {0}, and does nothing more until disposed.</summary>
        private static async Task<TcpClient> VisitAsync(TestGateway gateway, string request)
        {
            var visitor = new TcpClient();
            await visitor.ConnectAsync(IPAddress.Loopback, gateway.Port);
            await visitor.GetStream().WriteAsync(Encoding.ASCII.GetBytes(string.Format(request, gateway.Host)));
            return visitor;
        }

        /// <summary>Reads up to and including the first empty line.</summary>
        private static async Task<string> ReadHeadAsync(TunnelStream stream)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var head = new StringBuilder();
            var buffer = new byte[1];
            while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                await stream.ReadExactlyAsync(buffer, timeout.Token);
                head.Append((char)buffer[0]);
            }
            return head.ToString();
        }
    }
}
