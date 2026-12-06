using System.Text;
using System.Text.Json;
using WebHop.Core;
using WebHop.Tests.Infrastructure;

namespace WebHop.Tests.Core
{
    /// <summary>Signing and checking with an issuer key, and reading keys back, whatever their algorithm.</summary>
    [TestFixture(IssuerKey.MLDsa65)]
    [TestFixture(IssuerKey.ES256)]
    public class IssuerKeyTests(string algorithm)
    {
        private static readonly byte[] Data = Encoding.ASCII.GetBytes("eyJhbGciOiJFUzI1NiJ9.eyJzdWIiOiJhcHAxIn0");

        [Test]
        public void A_new_key_has_the_algorithm_asked_for_and_signs()
        {
            var key = IssuerKey.Generate(algorithm);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(key.Algorithm, Is.EqualTo(algorithm));
                Assert.That(key.CanSign, Is.True);
                Assert.That(key.KeyId, Does.Match("^[A-Za-z0-9_-]{43}$"));
            }
        }

        [Test]
        public void A_signature_verifies_with_the_public_part_alone_and_with_nothing_else()
        {
            var key = IssuerKey.Generate(algorithm);
            var other = IssuerKey.Generate(algorithm);

            var signature = key.Sign(Data);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(signature, Has.Length.EqualTo(algorithm == IssuerKey.MLDsa65 ? 3309 : 64));
                Assert.That(signature, Has.Length.EqualTo(key.SignatureSize));
                Assert.That(key.Verify(Data, signature), Is.True);
                Assert.That(key.WithoutPrivateKey().Verify(Data, signature), Is.True);
                Assert.That(key.Retire(DateTimeOffset.UtcNow).Verify(Data, signature), Is.True);
                Assert.That(other.Verify(Data, signature), Is.False);
                Assert.That(key.Verify([.. Data, (byte)'x'], signature), Is.False);
                Assert.That(key.Verify(Data[..^1], signature), Is.False);
            }
        }

        [Test]
        public void Changing_a_bit_in_each_byte_of_a_signature_fails_it()
        {
            var key = IssuerKey.Generate(algorithm);
            var signature = key.Sign(Data);

            // A different bit of each byte: all of ES256's, and every part of ML-DSA's 3309 in reasonable time
            for (var i = 0; i < signature.Length; i++)
                Assert.That(key.Verify(Data, Flip(signature, i * 8 + i % 8)), Is.False, $"signature byte {i}");
            for (var bit = 0; bit < Data.Length * 8; bit += 7)
                Assert.That(key.Verify(Flip(Data, bit), signature), Is.False, $"data bit {bit}");
        }

        [Test]
        public void A_key_without_its_private_part_or_retired_does_not_sign()
        {
            var key = IssuerKey.Generate(algorithm);

            Assert.Throws<InvalidOperationException>(() => key.WithoutPrivateKey().Sign(Data));
            Assert.Throws<InvalidOperationException>(() => key.Retire(DateTimeOffset.UtcNow).Sign(Data));
        }

        [TestCase("empty")]
        [TestCase("a byte short")]
        [TestCase("a byte more")]
        [TestCase("zeros")]
        [TestCase("ones")]
        [TestCase("halves swapped")]
        [TestCase("of other data")]
        [TestCase("of another key")]
        public void Made_up_and_mangled_signatures_are_refused(string kind)
        {
            var key = IssuerKey.Generate(algorithm);
            var signature = key.Sign(Data);
            var half = signature.Length / 2;

            byte[] made = kind switch
            {
                "empty" => [],
                "a byte short" => signature[..^1],
                "a byte more" => [.. signature, 0],
                "zeros" => new byte[signature.Length],
                "ones" => Enumerable.Repeat((byte)0xff, signature.Length).ToArray(),
                "halves swapped" => [.. signature[half..], .. signature[..half]],
                "of other data" => key.Sign([.. Data, 1]),
                "of another key" => IssuerKey.Generate(algorithm).Sign(Data),
                _ => throw new ArgumentException(kind),
            };

            Assert.That(key.Verify(Data, made), Is.False);
        }

        [Test]
        public void Keys_read_back_as_they_were_written()
        {
            var set = KeySet.Create([AudienceEntry.Parse("/")], algorithm: algorithm);
            set.Rotate(DateTimeOffset.UtcNow, algorithm);

            var read = KeySet.Parse(set.ToJson());
            var readPublic = KeySet.Parse(set.Encode());

            using (Assert.EnterMultipleScope())
            {
                Assert.That(read.ToJson(), Is.EqualTo(set.ToJson()));
                Assert.That(read.Keys.Select(k => k.Algorithm), Is.All.EqualTo(algorithm));
                Assert.That(read.SigningKey!.KeyId, Is.EqualTo(set.SigningKey!.KeyId));
                Assert.That(read.SigningKey.Verify(Data, set.SigningKey.Sign(Data)), Is.True);
                Assert.That(readPublic.Keys.Select(k => (k.KeyId, k.HasPrivateKey)), Is.EqualTo(set.Keys.Select(k => (k.KeyId, false))));
                Assert.That(readPublic.Keys[1].Verify(Data, set.SigningKey.Sign(Data)), Is.True);
            }
        }

        [TestCase("kid", "someone-else", "thumbprint")]
        [TestCase("kid", null, "has no kid")]
        [TestCase("alg", null, "states no alg")]
        [TestCase("alg", "RS256", "WebHop's keys are ML-DSA-65 or ES256")]
        [TestCase("alg", "none", "WebHop's keys are ML-DSA-65 or ES256")]
        [TestCase("kty", "oct", "not an")]
        [TestCase("kty", null, "not an")]
        [TestCase("key_ops", "verify", "not a list of strings")]
        [TestCase("retired", "yesterday", "retired")]
        public void A_key_is_read_only_whole_and_with_its_thumbprint_as_kid(string member, string? value, string message)
        {
            var set = KeySet.Create([AudienceEntry.Parse("/")], algorithm: algorithm);
            using var json = JsonDocument.Parse(set.ToJson());
            var key = JsonSerializer.Deserialize<Dictionary<string, object?>>(json.RootElement.GetProperty("keys")[0].GetRawText())!;
            if (value is null)
                key.Remove(member);
            else
                key[member] = value;

            using var document = JsonDocument.Parse(JsonSerializer.Serialize(key));
            var error = Assert.Throws<FormatException>(() => IssuerKey.Read(document.RootElement));
            Assert.That(error.Message, Does.Contain(message));
        }

        private static byte[] Flip(byte[] bytes, int bit)
        {
            var copy = (byte[])bytes.Clone();
            copy[bit / 8] ^= (byte)(1 << (bit % 8));
            return copy;
        }
    }
}
