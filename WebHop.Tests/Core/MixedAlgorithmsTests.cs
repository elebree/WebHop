using System.Text;
using System.Text.Json;
using WebHop.Core;
using WebHop.Tests.Infrastructure;

namespace WebHop.Tests.Core
{
    /// <summary>
    /// A set whose keys have different algorithms, as while moving from ES256 to ML-DSA-65: each key verifies its
    /// own tokens with its own algorithm, and a token can't pass one algorithm's signature off as another's.
    /// </summary>
    public class MixedAlgorithmsTests
    {
        private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_795_046_400);

        private KeySet set = null!;
        private IssuerKey es256 = null!;
        private IssuerKey mlDsa = null!;
        private TokenValidator validator = null!;

        [SetUp]
        public void SetUp()
        {
            set = KeySet.Create([AudienceEntry.Parse("/")], algorithm: IssuerKey.ES256);
            // Kept from before rotating, so with its private part, to sign tokens as it did then
            es256 = set.SigningKey!;
            set.Rotate(Now, IssuerKey.MLDsa65);
            mlDsa = set.SigningKey!;
            validator = new TokenValidator(set);
        }

        [Test]
        public void Rotating_moves_to_another_algorithm_and_the_old_key_still_verifies()
        {
            var older = Sign(es256, es256.Algorithm);
            var newer = set.Issue(new TokenRequest(), Now).Value;

            using (Assert.EnterMultipleScope())
            {
                Assert.That(set.Keys.Select(k => (k.Algorithm, k.CanSign)), Is.EqualTo(new[] { (IssuerKey.ES256, false), (IssuerKey.MLDsa65, true) }));
                Assert.That(validator.Validate(older, Now).Failure, Is.Null);
                Assert.That(validator.Validate(newer, Now).Failure, Is.Null);
                Assert.That(Header(newer), Does.Contain("\"alg\":\"ML-DSA-65\""));
                Assert.That(KeySet.Parse(set.Encode()).Keys.Select(k => k.Algorithm), Is.EqualTo(new[] { IssuerKey.ES256, IssuerKey.MLDsa65 }));
            }
        }

        [Test]
        public void A_header_naming_another_algorithm_than_its_keys_is_refused()
        {
            // Each signed correctly by the key the kid names; only the alg is wrong
            var mlDsaAsEs256 = Sign(mlDsa, IssuerKey.ES256);
            var es256AsMlDsa = Sign(es256, IssuerKey.MLDsa65);

            Assert.That(validator.Validate(mlDsaAsEs256, Now).Failure, Is.EqualTo("its algorithm (alg) is not its key's, ML-DSA-65"));
            Assert.That(validator.Validate(es256AsMlDsa, Now).Failure, Is.EqualTo("its algorithm (alg) is not its key's, ES256"));
        }

        [Test]
        public void One_algorithms_signature_under_the_other_algorithms_key_is_refused()
        {
            // Headers as the keys' own: an ES256 signature where an ML-DSA-65 one belongs, and the other way round
            var underMlDsa = WithSignature(Sign(mlDsa, IssuerKey.MLDsa65), Signature(Sign(es256, IssuerKey.ES256)));
            var underEs256 = WithSignature(Sign(es256, IssuerKey.ES256), Signature(Sign(mlDsa, IssuerKey.MLDsa65)));

            Assert.That(validator.Validate(underMlDsa, Now).Failure, Is.EqualTo("its signature is not 3309 bytes of base64url"));
            Assert.That(validator.Validate(underEs256, Now).Failure, Is.EqualTo("its signature is not 64 bytes of base64url"));
        }

        [Test]
        public void The_old_key_dropped_after_rotating_verifies_nothing()
        {
            var older = Sign(es256, es256.Algorithm);

            set.DropRetiredKeys(Now + set.MaxLifetime + TimeSpan.FromSeconds(1));

            Assert.That(set.Keys.Single().Algorithm, Is.EqualTo(IssuerKey.MLDsa65));
            Assert.That(new TokenValidator(set).Validate(older, Now).Failure, Is.EqualTo("no key of the set signed it (kid)"));
        }

        /// <summary>A token with valid claims, signed by <paramref name="key"/> under its kid, its header stating <paramref name="alg"/>.</summary>
        private string Sign(IssuerKey key, string alg)
        {
            var claims = TestKeys.Claims(set);
            claims["iat"] = Now.ToUnixTimeSeconds();
            claims["exp"] = Now.ToUnixTimeSeconds() + 3600;
            var header = $$"""{"alg":"{{alg}}","typ":"{{Constants.TokenType}}","kid":"{{key.KeyId}}"}""";
            return Constants.TokenPrefix + KeySet.Sign(header, JsonSerializer.Serialize(claims), key);
        }

        private static string Header(string token) =>
            Encoding.UTF8.GetString(Base64UrlText.Decode(token[Constants.TokenPrefix.Length..].Split('.')[0]));

        private static string Signature(string token) => token.Split('.')[2];

        private static string WithSignature(string token, string signature)
        {
            var parts = token.Split('.');
            return parts[0] + "." + parts[1] + "." + signature;
        }
    }
}
