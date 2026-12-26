using Microsoft.Extensions.Options;

namespace WebHop.Tests.Origin
{
    public class WebSocketKeepAliveTests
    {
        private static readonly TimeSpan Longest = TimeSpan.FromSeconds(30);

        [Test]
        public void WebSockets_are_pinged_before_the_gateway_finds_them_silent()
        {
            Assert.That(KeepAliveInterval(_ => { }), Is.EqualTo(Longest));
        }

        [Test]
        public void SignalR_does_not_turn_the_pings_of_other_WebSockets_off()
        {
            Assert.That(KeepAliveInterval(services => services.AddSignalR()), Is.EqualTo(Longest));
        }

        [TestCase(10, 10)]
        [TestCase(300, 30)]
        public void An_app_may_ping_more_often_but_not_less(int seconds, int expected)
        {
            var interval = KeepAliveInterval(services => services.Configure<WebSocketOptions>(o => o.KeepAliveInterval = TimeSpan.FromSeconds(seconds)));

            Assert.That(interval, Is.EqualTo(TimeSpan.FromSeconds(expected)));
        }

        /// <summary>What <c>UseWebSockets()</c> gets in an app with UseWebHop, whichever comes first.</summary>
        private static TimeSpan KeepAliveInterval(Action<IServiceCollection> configure)
        {
            var before = WebApplication.CreateBuilder();
            configure(before.Services);
            before.WebHost.UseWebHop();

            var after = WebApplication.CreateBuilder();
            after.WebHost.UseWebHop();
            configure(after.Services);

            var intervals = new[] { before, after }.Select(Resolve).Distinct().ToList();
            Assert.That(intervals, Has.Count.EqualTo(1), "the order of the calls doesn't matter");
            return intervals[0];
        }

        private static TimeSpan Resolve(WebApplicationBuilder builder)
        {
            using var services = builder.Services.BuildServiceProvider();
            return services.GetRequiredService<IOptions<WebSocketOptions>>().Value.KeepAliveInterval;
        }
    }
}
