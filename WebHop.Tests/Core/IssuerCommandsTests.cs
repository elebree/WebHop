using WebHop.Core;
using WebHop.Core.Commands;
using WebHop.Tests.Infrastructure;

namespace WebHop.Tests.Core
{
    /// <summary>The issuer and token commands, on a directory of their own, with output captured.</summary>
    public class IssuerCommandsTests
    {
        private string directory = null!;
        private StringWriter output = null!;
        private StringWriter error = null!;
        private DateTimeOffset now;

        /// <summary>The set files init wrote to the directory.</summary>
        private string[] SetFiles => Directory.Exists(directory) ? Directory.GetFiles(directory, "*.json") : [];

        /// <summary>The one set file init wrote.</summary>
        private string SetPath => SetFiles.Single();

        [SetUp]
        public void SetUp()
        {
            directory = Path.Combine(Path.GetTempPath(), "webhop-tests-" + Guid.NewGuid().ToString("N"));
            now = DateTimeOffset.UtcNow;
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }

        [Test]
        public void Init_writes_the_set_named_after_its_id_and_prints_the_public_set_alone()
        {
            var exitCode = Issuer("init", "*.example.com");

            var set = KeySet.Load(SetPath);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(exitCode, Is.Zero);
                Assert.That(Path.GetFileName(SetPath), Is.EqualTo(set.Issuer + ".json"));
                Assert.That(set.IsPrivate, Is.True);
                Assert.That(set.Allow.Select(a => a.Value), Is.EqualTo(new[] { "https://*.example.com/" }));
                Assert.That(output.ToString().Trim(), Does.StartWith(Constants.KeySetPrefix).And.Not.Contain("\n"));
                Assert.That(KeySet.Parse(output.ToString()).IsPrivate, Is.False);
                Assert.That(error.ToString(), Does.Contain(Constants.KeySetEnvironmentVariable));
            }
        }

        [Test]
        public void Init_takes_every_entry_the_gateway_and_lifetimes()
        {
            Issuer("init", "/frontend/", "example.com/api/v1", "app2.example.com", "/status", "/frontend/", "--gateway", "/t-7f3k9q",
                "--lifetime", "7d", "--max-lifetime", "30d");

            var set = KeySet.Load(SetPath);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(set.Allow.Select(a => a.Value), Is.EqualTo(new[] { "/frontend/", "https://example.com/api/v1", "https://app2.example.com/", "/status" }));
                Assert.That(set.Gateway.Value, Is.EqualTo("/t-7f3k9q"));
                Assert.That(set.Lifetime, Is.EqualTo(TimeSpan.FromDays(7)));
                Assert.That(set.MaxLifetime, Is.EqualTo(TimeSpan.FromDays(30)));
            }
        }

        [TestCase("--gateway", "t-7f3k9q")]
        [TestCase("--gateway", "//hub.example.com/x?y")]
        [TestCase("--gateway", "http://hub.example.com")]
        [TestCase("--lifetime", "30")]
        [TestCase("--lifetime", "100d")]
        public void Init_rejects_bad_settings(string flag, string value)
        {
            Assert.Throws<CliException>(() => Issuer("init", "*.example.com", flag, value));
            Assert.That(SetFiles, Is.Empty);
        }

        [Test]
        public void Init_makes_a_hub_at_the_parent_and_says_where_origins_connect()
        {
            Issuer("init", "*.example.com", "--gateway", "//*");

            var set = KeySet.Load(SetPath);
            Assert.That(set.Gateway.Value, Does.Match("^//\\*/[a-z0-9]{12}$"));
            Assert.That(error.ToString(), Does.Contain("https://app1.example.com").And.Contain($"wss://example.com{set.Gateway.Path}").And.Contain($"{set.Gateway.Path}/ask"));

            Token("issue", "app1.example.com");
            Assert.That(OriginToken.Parse(output.ToString().Trim()).Gateway, Is.EqualTo(set.Gateway));
        }

        [Test]
        public void Init_takes_the_hub_as_a_host_name()
        {
            Issuer("init", "*.example.com", "--gateway", "example.com");

            var set = KeySet.Load(SetPath);
            Assert.That(set.Gateway.Value, Does.Match("^//example\\.com/[a-z0-9]{12}$"));
            Assert.That(set.HubHosts, Is.EqualTo(new[] { "example.com" }));
            Assert.That(error.ToString(), Does.Contain($"https://app1.example.com opens its tunnels at wss://example.com{set.Gateway.Path}, the hub")
                .And.Contain($"{set.Gateway.Path}/ask"));
        }

        [Test]
        public void Init_keeps_the_shortest_form_of_a_named_hub()
        {
            Issuer("init", "*.example.com", "--gateway", "https://hub.example.com:443/webhop/");

            Assert.That(KeySet.Load(SetPath).Gateway.Value, Is.EqualTo("//hub.example.com"));
            Assert.That(error.ToString(), Does.Contain("wss://hub.example.com/webhop"));
        }

        [Test]
        public void With_a_named_hub_init_says_where_an_origin_under_a_wildcard_connects()
        {
            Issuer("init", "webhop.example.net", "*.example.com", "--gateway", "https://hub.example.com");

            var path = KeySet.Load(SetPath).Gateway.Path;
            Assert.That(error.ToString(), Does.Contain($"https://app1.example.com opens its tunnels at wss://hub.example.com{path}, the hub")
                .And.Not.Contain("instead"));
        }

        [Test]
        public void Without_a_hub_init_says_origins_connect_on_their_own_names()
        {
            Issuer("init", "*.example.com");

            var path = KeySet.Load(SetPath).Gateway.Path;
            Assert.That(error.ToString(), Does.Contain($"wss://app1.example.com{path}").And.Contain("--gateway example.com instead"));
        }

        [Test]
        public void Init_picks_a_random_gateway_path_unless_one_is_given()
        {
            Issuer("init", "app1.example.com");
            Issuer("init", "app2.example.com");
            Issuer("init", "app3.example.com", "--gateway", "/webhop");

            var gateways = SetFiles.Select(f => KeySet.Load(f)).ToDictionary(s => s.Allow[0].Host!, s => s.Gateway);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(gateways["app1.example.com"].Value, Does.Match("^/[a-z0-9]{12}$"));
                Assert.That(gateways["app2.example.com"].Value, Does.Match("^/[a-z0-9]{12}$").And.Not.EqualTo(gateways["app1.example.com"].Value));
                Assert.That(gateways["app3.example.com"], Is.EqualTo(GatewayLocation.Default));
            }
        }

        [Test]
        public void A_hub_at_the_parent_needs_a_wildcard_host()
        {
            var failure = Assert.Throws<CliException>(() => Issuer("init", "webhop.example.com", "--gateway", "//*"));

            Assert.That(failure.Message, Does.Contain("wildcard"));
            Assert.That(SetFiles, Is.Empty);
        }

        [Test]
        public void List_shows_the_gateway_and_the_hub()
        {
            Issuer("init", "*.example.com", "--gateway", "//*/t-7f3k9q");

            Issuer("list");

            Assert.That(output.ToString(), Does.Contain("gw       //*/t-7f3k9q").And.Contain("hub      example.com"));
        }

        [Test]
        public void Init_needs_a_host()
        {
            var failure = Assert.Throws<CliException>(() => Issuer("init", "/api/", "/frontend/"));

            Assert.That(failure.Message, Does.Contain("Name a host"));
            Assert.That(SetFiles, Is.Empty);
        }

        [Test]
        public void Init_refuses_a_host_another_set_allows_but_not_one_under_its_wildcard()
        {
            Issuer("init", "*.example.com");
            var path = SetPath;
            var before = File.ReadAllText(path);

            var failure = Assert.Throws<CliException>(() => Issuer("init", "app1.example.org", "_.example.com/robots.txt"));

            Assert.That(failure.Message, Does.Contain("allows *.example.com already").And.Contain(Path.GetFileNameWithoutExtension(path)));
            Assert.That(File.ReadAllText(path), Is.EqualTo(before));
            Assert.That(SetFiles, Has.Length.EqualTo(1));

            Issuer("init", "app1.example.com");
            var exact = KeySet.Parse(output.ToString());
            Token("issue", "app1.example.com");
            Assert.That(OriginToken.Parse(output.ToString().Trim()).Issuer, Is.EqualTo(exact.Issuer));
        }

        [Test]
        public void A_set_is_picked_by_any_host_it_allows_by_its_id_or_by_its_file()
        {
            Issuer("init", "app1.example.com", "*.example.org");
            var printed = output.ToString().Trim();
            var id = KeySet.Parse(printed).Issuer;

            foreach (var argument in new[] { "app1.example.com", "app2.example.org", id, SetPath })
            {
                Issuer("public", argument);
                Assert.That(output.ToString().Trim(), Is.EqualTo(printed), argument);
            }

            Token("issue", "app2.example.org", "--set", id);
            Assert.That(OriginToken.Parse(output.ToString().Trim()).Issuer, Is.EqualTo(id));
        }

        [Test]
        public void Several_sets_that_allow_a_host_need_set()
        {
            Issuer("init", "*.example.com", "--set", Path.Combine(directory, "first.json"));
            Issuer("init", "*.example.com", "--set", Path.Combine(directory, "second.json"));

            var failure = Assert.Throws<CliException>(() => Token("issue", "app1.example.com"));
            Token("issue", "app1.example.com", "--set", "second");

            Assert.That(failure.Message, Does.Contain("first, second").And.Contain("--set"));
            Assert.That(KeySetStore.ReadLog(Path.Combine(directory, "second.json")), Has.Count.EqualTo(1));
        }

        [Test]
        public void Issue_finds_the_wildcard_set_signs_and_logs_the_token()
        {
            Issuer("init", "*.example.com");

            Token("issue", "app1.example.com", "--origin", "app1", "--tunnels", "5", "--lifetime", "12h");

            var token = OriginToken.Parse(output.ToString().Trim());
            using (Assert.EnterMultipleScope())
            {
                Assert.That(token.Subject, Is.EqualTo("app1"));
                Assert.That(token.Audience.Single().Value, Is.EqualTo("https://app1.example.com/"));
                Assert.That(token.Tunnels, Is.EqualTo(5));
                Assert.That(token.Expires - token.IssuedAt, Is.EqualTo(TimeSpan.FromHours(12)));
                Assert.That(KeySetStore.ReadLog(SetPath).Single().Id, Is.EqualTo(token.Id));
                Assert.That(error.ToString(), Does.Contain(token.Id));
            }
        }

        [Test]
        public void An_issued_token_passes_the_gateways_checks()
        {
            Issuer("init", "*.example.com");
            var set = KeySet.Parse(output.ToString());

            Token("issue", "*.example.com/robots.txt", "--origin", "robots");

            var validator = new TokenValidator(set);
            var result = validator.Validate(output.ToString().Trim());
            Assert.That(result.IsValid, Is.True, result.Failure);
            Assert.That(validator.CheckHost(result.Token!, "robots.example.com"), Is.Null);
        }

        [Test]
        public void Several_arguments_serve_together_and_must_pick_one_set()
        {
            Issuer("init", "*.example.com");
            Issuer("init", "*.example.org");

            Token("issue", "app1.example.com", "app2.example.com/drop/");
            var token = OriginToken.Parse(output.ToString().Trim());

            Assert.That(token.Audience.Select(a => a.Value), Is.EqualTo(new[] { "https://app1.example.com/", "https://app2.example.com/drop/" }));
            Assert.Throws<CliException>(() => Token("issue", "app1.example.com", "app1.example.org"));
        }

        [Test]
        public void Relative_leaves_the_host_out()
        {
            Issuer("init", "webhop.example.com");

            Token("issue", "webhop.example.com/api/v1/", "--relative");

            Assert.That(OriginToken.Parse(output.ToString().Trim()).Audience.Single().Value, Is.EqualTo("/api/v1/"));
        }

        [Test]
        public void A_token_outside_allow_or_without_a_set_is_not_issued()
        {
            Issuer("init", "*.example.com");

            Assert.That(Assert.Throws<CliException>(() => Token("issue", "example.com")).Message, Does.Contain("No key set"));
            Assert.That(Assert.Throws<CliException>(() => Token("issue", "app1.example.com/x", "--relative")).Message, Does.Contain("allow"));
            Assert.That(Assert.Throws<CliException>(() => Token("issue", "app1.example.com", "--origin", "App1")).Message, Does.Contain("--origin"));
        }

        [Test]
        public void IssueForUrl_finds_the_set_issues_a_day_long_token_for_the_url_and_logs_it()
        {
            Issuer("init", "*.example.com");
            var set = KeySet.Parse(output.ToString());

            var (token, path) = Commands().IssueForUrl("app1.example.com/api/", lifetime: null);

            var validation = new TokenValidator(set).Validate(token.Value);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(path, Is.EqualTo(SetPath));
                Assert.That(token.Audience.Single().Value, Is.EqualTo("https://app1.example.com/api/"));
                Assert.That(token.Subject, Is.EqualTo(token.Id));
                Assert.That(token.Expires - token.IssuedAt, Is.EqualTo(IssuerCommands.UrlTokenLifetime));
                Assert.That(validation.IsValid, Is.True, validation.Failure);
                Assert.That(KeySetStore.ReadLog(SetPath).Single().Id, Is.EqualTo(token.Id));
                Assert.That(output.ToString() + error.ToString(), Is.Empty);
            }
        }

        [Test]
        public void IssueForUrl_takes_a_lifetime_and_otherwise_keeps_to_a_shorter_one_of_the_set()
        {
            Issuer("init", "*.example.com", "--lifetime", "2h");

            var (defaulted, _) = Commands().IssueForUrl("app1.example.com", lifetime: null);
            var (given, _) = Commands().IssueForUrl("app1.example.com", TimeSpan.FromMinutes(30));

            Assert.That(defaulted.Expires - defaulted.IssuedAt, Is.EqualTo(TimeSpan.FromHours(2)));
            Assert.That(given.Expires - given.IssuedAt, Is.EqualTo(TimeSpan.FromMinutes(30)));
        }

        [Test]
        public void IssueForUrl_takes_a_set_file()
        {
            var file = Path.Combine(directory, "elsewhere", "ci.json");
            Issuer("init", "*.example.com", "--set", file);

            var (_, path) = Commands().IssueForUrl("app1.example.com", lifetime: null, file);

            Assert.That(path, Is.EqualTo(file));
            Assert.That(KeySetStore.ReadLog(file), Has.Count.EqualTo(1));
        }

        [Test]
        public void IssueForUrl_needs_a_host_with_a_set_that_allows_it()
        {
            Issuer("init", "*.example.com", "--max-lifetime", "7d");

            Assert.That(Assert.Throws<CliException>(() => Commands().IssueForUrl("/api/", null)).Message, Does.Contain("needs a host"));
            Assert.That(Assert.Throws<CliException>(() => Commands().IssueForUrl("example.org", null)).Message, Does.Contain("No key set"));
            Assert.That(Assert.Throws<CliException>(() => Commands().IssueForUrl("app1.example.com", TimeSpan.FromDays(8))).Message, Does.Contain("maxLifetime"));
            Assert.That(File.Exists(KeySetStore.LogPath(SetPath)), Is.False);
        }

        [Test]
        public void A_set_file_can_be_passed_instead()
        {
            var file = Path.Combine(directory, "elsewhere", "ci.json");
            Issuer("init", "*.example.com", "--set", file);

            Token("issue", "app1.example.com", "--set", file);

            Assert.That(OriginToken.TryParse(output.ToString().Trim(), out _, out _), Is.True);
            Assert.That(SetFiles, Is.Empty);
            Assert.That(KeySetStore.ReadLog(file), Has.Count.EqualTo(1));
        }

        [Test]
        public void List_shows_the_tokens_and_their_state()
        {
            Issuer("init", "*.example.com");
            Token("issue", "app1.example.com", "--origin", "app1");
            var token = OriginToken.Parse(output.ToString().Trim());

            Token("list", "*.example.com");

            Assert.That(output.ToString(), Does.Contain(token.Id).And.Contain("app1").And.Contain("valid"));
        }

        [Test]
        public void Revoking_a_token_denies_its_serial_and_prints_the_new_public_set()
        {
            Issuer("init", "*.example.com");
            Token("issue", "app1.example.com");
            var token = OriginToken.Parse(output.ToString().Trim());

            Token("revoke", token.Value);

            Assert.That(KeySet.Load(SetPath).Deny, Is.EqualTo(new[] { token.Id }));
            Assert.That(KeySet.Parse(output.ToString().Trim()).Deny, Is.EqualTo(new[] { token.Id }));
        }

        [Test]
        public void Revoking_by_origin_finds_its_unexpired_tokens_in_the_log()
        {
            Issuer("init", "*.example.com");
            Token("issue", "app1.example.com", "--origin", "app1");
            var first = OriginToken.Parse(output.ToString().Trim());
            Token("issue", "app1.example.com", "--origin", "app1");
            var second = OriginToken.Parse(output.ToString().Trim());
            Token("issue", "app2.example.com", "--origin", "app2");

            Token("revoke", "app1.example.com", "--origin", "app1");

            Assert.That(KeySet.Load(SetPath).Deny, Is.EquivalentTo(new[] { first.Id, second.Id }));
            Assert.Throws<CliException>(() => Token("revoke", "app1.example.com", "--origin", "app1"));
        }

        [Test]
        public void Revoking_all_sets_issued_after_and_drops_denied_serials_that_expired()
        {
            Issuer("init", "*.example.com");
            Token("issue", "app1.example.com", "--lifetime", "1h");
            Token("revoke", output.ToString().Trim());
            Assert.That(KeySet.Load(SetPath).Deny, Has.Count.EqualTo(1));

            now += TimeSpan.FromHours(2);
            Token("revoke", "*.example.com", "--all");

            var set = KeySet.Load(SetPath);
            Assert.That(set.IssuedAfter, Is.GreaterThan(now - TimeSpan.FromSeconds(1)));
            Assert.That(set.Deny, Is.Empty);
        }

        [Test]
        public void Rotate_adds_a_signing_key_and_keeps_the_old_one_for_verifying()
        {
            Issuer("init", "*.example.com");
            var old = KeySet.Load(SetPath).SigningKey!.KeyId;

            Issuer("rotate", "_.example.com");

            var set = KeySet.Load(SetPath);
            Assert.That(set.Keys.Select(k => k.KeyId), Does.Contain(old));
            Assert.That(set.SigningKey!.KeyId, Is.Not.EqualTo(old));
            Assert.That(KeySet.Parse(output.ToString().Trim()).Keys, Has.Count.EqualTo(2));
        }

        [Test]
        public void Rotate_with_drop_old_leaves_no_old_key_to_verify_a_token()
        {
            Issuer("init", "*.example.com");
            Issuer("rotate", "_.example.com");
            var before = KeySet.Parse(output.ToString().Trim());
            Token("issue", "app1.example.com");
            var token = output.ToString().Trim();
            Assert.That(new TokenValidator(before).Validate(token).IsValid, Is.True);

            Issuer("rotate", "_.example.com", "--drop-old");

            var set = KeySet.Parse(output.ToString().Trim());
            Assert.That(set.Keys, Has.Count.EqualTo(1));
            Assert.That(KeySet.Load(SetPath).Keys, Has.Count.EqualTo(1));
            Assert.That(new TokenValidator(set).Validate(token).IsValid, Is.False);
            Assert.That(error.ToString(), Does.Contain("issue every token again"));
        }

        [Test]
        public void Public_prints_the_public_set_again()
        {
            Issuer("init", "*.example.com");
            var printed = output.ToString().Trim();

            Issuer("public", "app1.example.com");

            Assert.That(output.ToString().Trim(), Is.EqualTo(printed));
        }

        [Test]
        public void List_shows_the_sets_with_their_signing_key()
        {
            Issuer("init", "*.example.com");
            var kid = KeySet.Load(SetPath).SigningKey!.KeyId;

            Issuer("list");

            Assert.That(output.ToString(), Does.Contain(Path.GetFileNameWithoutExtension(SetPath)).And.Contain($"{kid} ML-DSA-65 (signs)").And.Contain("https://*.example.com/"));
        }

        [Test]
        public void Init_makes_an_ml_dsa_65_key_unless_told_otherwise()
        {
            Issuer("init", "*.example.com");

            Assert.That(KeySet.Load(SetPath).SigningKey!.Algorithm, Is.EqualTo(IssuerKey.MLDsa65));
            Assert.That(error.ToString(), Does.Contain("with an ML-DSA-65 key"));
        }

        [TestCase("ES256")]
        [TestCase("es256")]
        public void Init_takes_the_algorithm_in_any_case(string alg)
        {
            Issuer("init", "*.example.com", "--alg", alg);

            Assert.That(KeySet.Load(SetPath).SigningKey!.Algorithm, Is.EqualTo(IssuerKey.ES256));
            Assert.That(error.ToString(), Does.Contain("with an ES256 key"));
        }

        [Test]
        public void Rotate_moves_to_ml_dsa_65_unless_told_otherwise_and_says_so()
        {
            Issuer("init", "*.example.com", "--alg", "ES256");
            var old = KeySet.Load(SetPath).SigningKey!.KeyId;

            Issuer("rotate", "_.example.com");

            var set = KeySet.Load(SetPath);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(set.Keys.Select(k => (k.KeyId == old, k.Algorithm, k.CanSign)), Is.EqualTo(new[] { (true, IssuerKey.ES256, false), (false, IssuerKey.MLDsa65, true) }));
                Assert.That(error.ToString(), Does.Contain($"Added ML-DSA-65 key {set.SigningKey!.KeyId}").And.Contain($"ES256 key {old} only verifies now"));
            }
        }

        [Test]
        public void Rotate_takes_the_algorithm_asked_for()
        {
            Issuer("init", "*.example.com");

            Issuer("rotate", "_.example.com", "--alg", "ES256");

            Assert.That(KeySet.Load(SetPath).SigningKey!.Algorithm, Is.EqualTo(IssuerKey.ES256));
        }

        [TestCase("init", "*.example.com")]
        [TestCase("rotate", "_.example.com")]
        public void An_algorithm_webhops_keys_dont_use_is_refused(params string[] args)
        {
            if (args[0] == "rotate")
                Issuer("init", "*.example.com");

            var failure = Assert.Throws<CliException>(() => Issuer([.. args, "--alg", "RS256"]));

            Assert.That(failure.Message, Is.EqualTo("--alg must be ML-DSA-65 or ES256, not `RS256`."));
        }

        [Test]
        public void Help_names_the_algorithms_and_the_default()
        {
            Issuer("help");

            Assert.That(output.ToString(), Does.Contain("--alg string").And.Contain("ML-DSA-65 or ES256 (default ML-DSA-65)"));
        }

        [TestCase("issuer", "bogus")]
        [TestCase("token", "revoke", "app1.example.com")]
        [TestCase("token", "issue")]
        public void Unknown_or_incomplete_commands_are_rejected(params string[] args)
        {
            var commands = Commands();
            Assert.Throws<CliException>(() => _ = args[0] == "issuer" ? commands.RunIssuer(args[1..]) : commands.RunToken(args[1..]));
        }

        [Test]
        public void Help_names_the_tool()
        {
            Commands("mytool").RunToken(["--help"]);

            Assert.That(output.ToString(), Does.Contain("mytool token issue"));
        }

        private IssuerCommands Commands(string tool = "webhop")
        {
            output = new StringWriter();
            error = new StringWriter();
            return new IssuerCommands(tool, new KeySetStore(directory), output, error, () => now);
        }

        private int Issuer(params string[] args) => Commands().RunIssuer(args);

        private int Token(params string[] args) => Commands().RunToken(args);
    }
}
