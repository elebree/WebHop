using WebHop.Core;

namespace WebHop.Tests.Core
{
    /// <summary>The <c>gw</c> of key sets and tokens: its strict form, how origins resolve it, and how <c>--gateway</c> is read.</summary>
    public class GatewayLocationTests
    {
        private static readonly Uri Site = new("https://app1.example.com/");

        // The table in HUB.md, "Where origins connect"
        [TestCase(null, "wss://app1.example.com/webhop")]
        [TestCase("/t-7f3k9q", "wss://app1.example.com/t-7f3k9q")]
        [TestCase("//*", "wss://example.com/webhop")]
        [TestCase("//*/t-7f3k9q", "wss://example.com/t-7f3k9q")]
        [TestCase("//hub.example.com", "wss://hub.example.com/webhop")]
        [TestCase("//hub.example.com/t-7f3k9q", "wss://hub.example.com/t-7f3k9q")]
        public void It_resolves_against_the_origins_host_like_a_link(string? gw, string expected)
        {
            var location = gw is null ? GatewayLocation.Default : GatewayLocation.Parse(gw);

            Assert.That(location.Resolve(Site).AbsoluteUri, Is.EqualTo(expected));
        }

        [TestCase("//*", "ws://example.test:8080/webhop")]
        [TestCase("//hub.localhost:5000", "ws://hub.localhost:5000/webhop")]
        [TestCase("//hub.example.test", "ws://hub.example.test/webhop")]
        public void The_scheme_comes_from_the_site_and_the_parent_keeps_its_port(string gw, string expected)
        {
            Assert.That(GatewayLocation.Parse(gw).Resolve(new Uri("http://app1.example.test:8080/")).AbsoluteUri, Is.EqualTo(expected));
        }

        [TestCase("example.com")]
        [TestCase("localhost")]
        [TestCase("app1.localhost")]
        [TestCase("10.0.0.1")]
        public void An_origin_takes_no_parent_of_a_short_name_or_an_address(string host)
        {
            Assert.That(GatewayLocation.ParentOf(host), Is.Null);
            Assert.Throws<FormatException>(() => GatewayLocation.Parse("//*").Resolve(new Uri($"https://{host}/")));
        }

        [Test]
        public void A_given_gateway_replaces_scheme_host_and_port_and_keeps_the_path()
        {
            Assert.That(GatewayLocation.Parse("//*/t-7f3k9q").On(new Uri("http://127.0.0.1:5000/")).AbsoluteUri, Is.EqualTo("ws://127.0.0.1:5000/t-7f3k9q"));
            Assert.That(GatewayLocation.Default.On(new Uri("https://gw.example.com/")).AbsoluteUri, Is.EqualTo("wss://gw.example.com/webhop"));
        }

        [TestCase("/webhop", null)]
        [TestCase("//*/webhop", "//*")]
        [TestCase("//hub.example.com:8443/webhop", "//hub.example.com:8443")]
        [TestCase("//hub.example.com/t-7f3k9q", "//hub.example.com/t-7f3k9q")]
        [TestCase("/T-7f3k9q", "/T-7f3k9q")]
        public void Its_value_is_the_shortest_form(string gw, string? value)
        {
            Assert.That(GatewayLocation.Parse(gw).Value, Is.EqualTo(value));
        }

        [TestCase("")]
        [TestCase("webhop")]
        [TestCase("/")]
        [TestCase("/webhop/")]
        [TestCase("//")]
        [TestCase("///evil.example")]
        [TestCase("/\\evil.example")]
        [TestCase("//hub.example.com/")]
        [TestCase("//*/")]
        [TestCase("//hub.example.com//x")]
        [TestCase("//*:443")]
        [TestCase("//*.example.com")]
        [TestCase("//hub*.example.com")]
        [TestCase("//user@hub.example.com")]
        [TestCase("//Hub.example.com")]
        [TestCase("//hub.example.com.")]
        [TestCase("//hub.example.com:")]
        [TestCase("//hub.example.com:0")]
        [TestCase("//hub.example.com:080")]
        [TestCase("//hub.example.com:65536")]
        [TestCase("//[::1]:5000")]
        [TestCase("/x?y")]
        [TestCase("/x#y")]
        [TestCase("/%2e%2e")]
        [TestCase("/a/../b")]
        [TestCase("/./a")]
        [TestCase("https://hub.example.com")]
        public void Anything_else_is_refused(string gw)
        {
            Assert.That(GatewayLocation.TryParse(gw, out _, out var error), Is.False);
            Assert.That(error, Is.Not.Empty);
        }

        [TestCase("https://hub.example.com:443/webhop/", "//hub.example.com", "https")]
        [TestCase("https://Hub.Example.com/t-7f3k9q", "//hub.example.com/t-7f3k9q", "https")]
        [TestCase("http://hub.localhost:5000", "//hub.localhost:5000/d-1fault", "http")]
        [TestCase("http://hub.example.test:80/", "//hub.example.test/d-1fault", "http")]
        [TestCase("example.com", "//example.com/d-1fault", null)]
        [TestCase("Hub.Example.com:8443/t-7f3k9q/", "//hub.example.com:8443/t-7f3k9q", null)]
        [TestCase("hub.example.com/webhop", "//hub.example.com", null)]
        [TestCase("//*", "//*/d-1fault", null)]
        [TestCase("//*/", "//*/d-1fault", null)]
        [TestCase("//*/webhop", "//*", null)]
        [TestCase("//hub.example.com/", "//hub.example.com/d-1fault", null)]
        [TestCase("/t-7f3k9q/", "/t-7f3k9q", null)]
        [TestCase("/webhop", null, null)]
        [TestCase("/", "/d-1fault", null)]
        public void The_issuer_keeps_the_shortest_form_of_its_argument_and_the_default_path_when_it_names_none(string argument, string? value, string? scheme)
        {
            Assert.That(GatewayLocation.TryParseArgument(argument, DefaultPath, out var location, out var urlScheme, out var error), Is.True, error);

            Assert.That(location!.Value, Is.EqualTo(value));
            Assert.That(urlScheme, Is.EqualTo(scheme));
        }

        [TestCase("ftp://hub.example.com")]
        [TestCase("https://hub.example.com/x?y=1")]
        [TestCase("hub.example.com/x?y=1")]
        [TestCase("t-7f3k9q")]
        [TestCase("t-7f3k9q/x.y")]
        public void An_argument_that_is_no_gateway_is_refused(string argument)
        {
            Assert.That(GatewayLocation.TryParseArgument(argument, DefaultPath, out _, out _, out _), Is.False);
        }

        /// <summary>The path issuer init gives an argument that names none, a random one there.</summary>
        private const string DefaultPath = "/d-1fault";

        [Test]
        public void A_path_git_bash_turned_into_a_windows_path_says_so()
        {
            Assert.That(GatewayLocation.TryParseArgument("C:/Program Files/Git/t-7f3k9q", DefaultPath, out _, out _, out var error), Is.False);
            Assert.That(error, Does.Contain("MSYS_NO_PATHCONV"));
        }
    }
}
