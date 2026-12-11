using WebHop.Core;

namespace WebHop.Tests.Core
{
    public class KeySetStoreTests
    {
        private string directory = null!;
        private KeySetStore store = null!;

        [SetUp]
        public void SetUp()
        {
            directory = Path.Combine(Path.GetTempPath(), "webhop-tests-" + Guid.NewGuid().ToString("N"));
            store = new KeySetStore(directory);
            store.EnsureDirectory();
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }

        [TestCase("webhop.example.com", "https://webhop.example.com/")]
        [TestCase("webhop.example.com/api/v1", "https://webhop.example.com/api/v1")]
        [TestCase("http://localhost:5000", "http://localhost:5000/")]
        [TestCase("*.example.com", "https://*.example.com/")]
        [TestCase("_.example.com/robots.txt", "https://*.example.com/robots.txt")]
        [TestCase("/api/v1/", "/api/v1/")]
        public void Arguments_are_hosts_urls_or_paths(string argument, string entry)
        {
            Assert.That(KeySetStore.ParseArgument(argument).Value, Is.EqualTo(entry));
        }

        [Test]
        public void A_set_is_named_after_its_id_and_found_by_it()
        {
            var id = Save("https://app1.example.com/");

            Assert.That(store.ById(id), Is.EqualTo(Path.Combine(directory, id + ".json")));
            Assert.That(store.ById("missing"), Is.Null);
            Assert.That(store.ById("../" + id), Is.Null);
        }

        [Test]
        public void A_host_picks_the_set_that_lists_it_before_one_whose_wildcard_covers_it()
        {
            var wildcard = Save("https://*.example.com/");

            Assert.That(Picked("app1.example.com"), Is.EqualTo(new[] { wildcard }));
            Assert.That(Picked("https://app1.example.com/drop/"), Is.EqualTo(new[] { wildcard }));
            Assert.That(Picked("a.b.example.com"), Is.Empty);
            Assert.That(Picked("example.com"), Is.Empty);

            var own = Save("https://app1.example.org/", "https://app1.example.com/api/");
            Assert.That(Picked("app1.example.com"), Is.EqualTo(new[] { own }));
        }

        [Test]
        public void A_wildcard_picks_the_set_that_lists_it_and_a_bare_host_never_the_wildcards()
        {
            var wildcard = Save("https://*.example.com/");
            var bare = Save("https://example.com/");

            Assert.That(Picked("*.example.com"), Is.EqualTo(new[] { wildcard }));
            Assert.That(Picked("_.example.com"), Is.EqualTo(new[] { wildcard }));
            Assert.That(Picked("example.com"), Is.EqualTo(new[] { bare }));
        }

        [Test]
        public void Every_host_in_allow_picks_the_set_but_no_path_alone_does()
        {
            var id = Save("https://app1.example.com/", "/frontend/", "http://other.test:8080/");

            Assert.That(Picked("app1.example.com"), Is.EqualTo(new[] { id }));
            Assert.That(Picked("http://other.test:8080/x"), Is.EqualTo(new[] { id }));
            Assert.That(Picked("unrelated.test"), Is.Empty);
            Assert.That(Picked("/frontend/"), Is.Empty);
        }

        [Test]
        public void Unreadable_files_are_skipped_and_several_sets_left_to_the_caller()
        {
            File.WriteAllText(Path.Combine(directory, "broken.json"), "{}");
            var first = Save("https://*.example.com/");
            var second = Save("https://*.example.com/robots.txt");

            Assert.That(Picked("app1.example.com"), Is.EquivalentTo(new[] { first, second }));
            Assert.That(store.Sets().Select(s => s.Set.Issuer), Is.EquivalentTo(new[] { first, second }));
        }

        [Test]
        public void The_log_keeps_serials_origins_audience_and_times_but_not_tokens()
        {
            var set = KeySet.Create([AudienceEntry.Parse("https://*.example.com/")]);
            var path = store.PathFor(set.Issuer);
            set.Save(path);
            var token = set.Issue(new TokenRequest { Audience = [AudienceEntry.Parse("https://app1.example.com/")], Origin = "app1" }, DateTimeOffset.UtcNow);

            KeySetStore.AppendLog(path, token);
            KeySetStore.AppendLog(path, token);
            File.AppendAllText(KeySetStore.LogPath(path), "not json\n");

            var records = KeySetStore.ReadLog(path);
            Assert.That(KeySetStore.LogPath(path), Does.EndWith(set.Issuer + ".log"));
            Assert.That(records, Has.Count.EqualTo(2));
            Assert.That(records.Select(r => r.Id), Is.All.EqualTo(token.Id));
            Assert.That(records[0].Subject, Is.EqualTo("app1"));
            Assert.That(records[0].Audience, Is.EqualTo(new[] { "https://app1.example.com/" }));
            Assert.That(records[0].Expires, Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(token.Expires.ToUnixTimeSeconds())));
            Assert.That(File.ReadAllText(KeySetStore.LogPath(path)), Does.Not.Contain(token.Jwt.Split('.')[2]));
        }

        [Test]
        public void The_log_has_no_origin_for_a_token_without_one_and_reads_its_serial_as_it()
        {
            var set = KeySet.Create([AudienceEntry.Parse("https://*.example.com/")]);
            var path = store.PathFor(set.Issuer);
            set.Save(path);
            var token = set.Issue(new TokenRequest { Audience = [AudienceEntry.Parse("https://app1.example.com/")] }, DateTimeOffset.UtcNow);

            KeySetStore.AppendLog(path, token);

            Assert.That(File.ReadAllText(KeySetStore.LogPath(path)), Does.Not.Contain("\"sub\""));
            Assert.That(KeySetStore.ReadLog(path).Single().Subject, Is.EqualTo(token.Id));
        }

        /// <summary>The ids of the sets an argument picks.</summary>
        private IReadOnlyList<string> Picked(string argument) =>
            [.. store.Find(KeySetStore.ParseArgument(argument)).Select(Path.GetFileNameWithoutExtension).OfType<string>()];

        /// <summary>Saves a set allowing <paramref name="allow"/> as issuer init does, and returns its id.</summary>
        private string Save(params string[] allow)
        {
            var set = KeySet.Create(allow.Select(AudienceEntry.Parse));
            set.Save(store.PathFor(set.Issuer));
            return set.Issuer;
        }
    }
}
