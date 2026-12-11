using WebHop.Core;
using WebHop.Origin;
using WebHop.Tests.Infrastructure;

namespace WebHop.Tests.Origin
{
    public class WarmUpUrlsTests
    {
        [Test]
        public void Through_a_hub_each_name_served_exactly_over_https_gets_the_gateways_status()
        {
            var token = Token("//example.com/t-test1",
                "https://app1.example.com/", "https://app1.example.com/api/", "https://app2.example.com:8443/x",
                "http://app3.example.com/", "https://*.example.com/robots.txt", "https://example.com/");

            var urls = WebHopConnectionListener.WarmUpUrls(token, token.TunnelUri(null)!);

            // Not app3 without TLS, the pattern, which gets no certificate on demand, or the hub, which has its own
            Assert.That(urls.Select(u => u.AbsoluteUri), Is.EqualTo(new[]
            {
                "https://app1.example.com/t-test1/status",
                "https://app2.example.com:8443/t-test1/status",
            }));
        }

        [Test]
        public void The_gateway_path_is_the_tunnels_when_the_gateway_is_given()
        {
            var token = Token("//example.com/t-test1", "https://app1.example.com/");

            var urls = WebHopConnectionListener.WarmUpUrls(token, token.TunnelUri(new Uri("https://hub.example.test:8443/"))!);

            Assert.That(urls.Select(u => u.AbsoluteUri), Is.EqualTo(new[] { "https://app1.example.com/t-test1/status" }));
        }

        [TestCase("/t-test1")]
        [TestCase(null)]
        public void Without_a_hub_nothing_is_warmed_up(string? gw)
        {
            var token = Token(gw, "https://app1.example.com/", "https://app2.example.com/");

            Assert.That(WebHopConnectionListener.WarmUpUrls(token, token.TunnelUri(null)!), Is.Empty);
        }

        private static OriginToken Token(string? gw, params string[] audience)
        {
            var claims = TestKeys.Claims(origin: "app1");
            claims["aud"] = audience;
            if (gw is not null)
                claims["gw"] = gw;
            return OriginToken.Parse(TestKeys.Sign(claims));
        }
    }
}
