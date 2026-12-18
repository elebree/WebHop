using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WebHop.Core;
using WebHop.Tests.Infrastructure;

namespace WebHop.Tests.Core
{
    /// <summary>What's ES384's own: RFC 6979's example, P1363 against DER, P-384's edge cases, EC keys' members.</summary>
    public class Es384KeyTests
    {
        // RFC 6979 Appendix A.2.6: a P-384 key, and its SHA-384 signature of "sample"
        private static readonly string RfcX = Hex("EC3A4E415B4E19A4568618029F427FA5DA9A8BC4AE92E02E06AAE5286B300C64DEF8F0EA9055866064A254515480BC13");
        private static readonly string RfcY = Hex("8015D9B72D7D57244EA8EF9AC0C621896708A59367F9DFB9F54CA84B3F1C9DB1288B231C3AE0D4FE7344FD2533264720");
        private static readonly string RfcD = Hex("6B9D3DAD2E1B8C1C05B19875B6659F4DE23C3B667BF297BA9AA47740787137D896D5724E4C70A825F872C9EA60D2EDF5");
        private const string RfcMessage = "sample";
        private static readonly byte[] RfcSignature = Convert.FromHexString(
            "94EDBB92A5ECB8AAD4736E56C691916B3F88140666CE9FA73D64C4EA95AD133C81A648152E44ACF96E36DD1E80FABE46" +
            "99EF4AEB15F178CEA1FE40DB2603138F130E740A19624526203B6351D0A3A94FA329C145786E679E7B82C71A38628AC8");

        /// <summary>The order of P-384's base point (RFC 6979's q): r and s are below it.</summary>
        private static readonly BigInteger Order = BigInteger.Parse("0FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFC7634D81F4372DDF581A0DB248B0A77AECEC196ACCC52973", System.Globalization.NumberStyles.HexNumber);

        private static readonly byte[] Data = Encoding.ASCII.GetBytes("eyJhbGciOiJFUzM4NCJ9.eyJzdWIiOiJhcHAxIn0");

        [Test]
        public void The_rfc_6979_example_verifies()
        {
            var key = ReadKey(RfcX, RfcY, RfcD);
            var input = Encoding.ASCII.GetBytes(RfcMessage);

            using (Assert.EnterMultipleScope())
            {
                // .NET's own ECDsa first, so a wrong vector can't pass for a working check
                using var ecdsa = ECDsa.Create(new ECParameters
                {
                    Curve = ECCurve.NamedCurves.nistP384,
                    Q = new ECPoint { X = Base64UrlText.Decode(RfcX), Y = Base64UrlText.Decode(RfcY) },
                });
                Assert.That(ecdsa.VerifyData(input, RfcSignature, HashAlgorithmName.SHA384, DSASignatureFormat.IeeeP1363FixedFieldConcatenation), Is.True);

                Assert.That(key.Algorithm, Is.EqualTo(IssuerKey.ES384));
                Assert.That(key.Verify(input, RfcSignature), Is.True);
                Assert.That(key.WithoutPrivateKey().Verify(input, RfcSignature), Is.True);
            }
        }

        [Test]
        public void Changing_any_bit_of_the_rfc_6979_example_fails_it()
        {
            var key = ReadKey(RfcX, RfcY);
            var input = Encoding.ASCII.GetBytes(RfcMessage);

            for (var bit = 0; bit < RfcSignature.Length * 8; bit++)
                Assert.That(key.Verify(input, Flip(RfcSignature, bit)), Is.False, $"signature bit {bit}");
            for (var bit = 0; bit < input.Length * 8; bit++)
                Assert.That(key.Verify(Flip(input, bit), RfcSignature), Is.False, $"input bit {bit}");
        }

        [Test]
        public void Its_signatures_verify_with_dotnets_own_ecdsa()
        {
            var set = KeySet.Create([AudienceEntry.Parse("/")], algorithm: IssuerKey.ES384);
            using var ecdsa = TestKeys.PrivateKey(set);

            var signature = set.SigningKey!.Sign(Data);

            Assert.That(ecdsa.VerifyData(Data, signature, HashAlgorithmName.SHA384, DSASignatureFormat.IeeeP1363FixedFieldConcatenation), Is.True);
            Assert.That(set.SigningKey.Verify(Data, ecdsa.SignData(Data, HashAlgorithmName.SHA384, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)), Is.True);
        }

        [Test]
        public void A_der_signature_is_refused_even_when_it_is_right()
        {
            // Other JWT libraries' mistake: ASN.1 DER is not JWS's form, however valid the signature in it
            var set = KeySet.Create([AudienceEntry.Parse("/")], algorithm: IssuerKey.ES384);
            using var ecdsa = TestKeys.PrivateKey(set);

            var der = ecdsa.SignData(Data, HashAlgorithmName.SHA384, DSASignatureFormat.Rfc3279DerSequence);

            Assert.That(ecdsa.VerifyData(Data, der, HashAlgorithmName.SHA384, DSASignatureFormat.Rfc3279DerSequence), Is.True);
            Assert.That(set.SigningKey!.Verify(Data, der), Is.False);
        }

        [Test]
        public void A_token_with_a_der_signature_is_refused_even_when_it_is_right()
        {
            var set = TestKeys.SetOf(IssuerKey.ES384);
            var parts = Parts(TestKeys.Token(set: set));
            using var ecdsa = TestKeys.PrivateKey(set);
            var der = ecdsa.SignData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), HashAlgorithmName.SHA384, DSASignatureFormat.Rfc3279DerSequence);

            var forged = Join(parts[0], parts[1], Base64UrlText.Encode(der));

            Assert.That(new TokenValidator(set).Validate(forged).Failure, Is.EqualTo("its signature is not 96 bytes of base64url"));
        }

        [TestCase("zeros")]                 // CVE-2022-21449, "psychic signatures": r = s = 0
        [TestCase("r zero")]
        [TestCase("s zero")]
        [TestCase("r and s the order")]
        [TestCase("r and s above the order")]
        [TestCase("r and s swapped")]
        [TestCase("r of another signature")]
        public void Signatures_at_p384s_edges_are_refused(string kind)
        {
            var key = IssuerKey.Generate(IssuerKey.ES384);
            var signature = key.Sign(Data);
            byte[] r = signature[..48], s = signature[48..];
            var order = Bytes(Order);

            byte[] made = kind switch
            {
                "zeros" => new byte[96],
                "r zero" => [.. new byte[48], .. s],
                "s zero" => [.. r, .. new byte[48]],
                "r and s the order" => [.. order, .. order],
                "r and s above the order" => [.. Bytes(Order + 1), .. Bytes(Order + 1)],
                "r and s swapped" => [.. s, .. r],
                "r of another signature" => [.. key.Sign([.. Data, 1])[..48], .. s],
                _ => throw new ArgumentException(kind),
            };

            Assert.That(key.Verify(Data, made), Is.False);
        }

        [Test]
        public void The_mirror_signature_verifies_too_and_grants_nothing_more()
        {
            // ECDSA's (r, n - s) is as valid as (r, s); JWS doesn't forbid it. It signs the same claims, and revoking
            // goes by serial (jti), never by the token's text, so a second spelling of a token adds nothing.
            var key = IssuerKey.Generate(IssuerKey.ES384);
            var signature = key.Sign(Data);
            var s = new BigInteger(signature.AsSpan(48), isUnsigned: true, isBigEndian: true);

            byte[] mirror = [.. signature[..48], .. Bytes(Order - s)];

            Assert.That(key.Verify(Data, mirror), Is.True);
        }

        [Test]
        public void A_point_off_the_curve_is_not_a_key()
        {
            var y = Base64UrlText.Decode(RfcY);
            y[47] ^= 1;

            var error = Assert.Throws<FormatException>(() => ReadKey(RfcX, Base64UrlText.Encode(y)));
            Assert.That(error.Message, Does.Contain("not a valid P-384 key"));
        }

        [Test]
        public void A_private_part_of_another_key_is_refused()
        {
            var other = Base64UrlText.Encode(Base64UrlText.Decode(RfcD).Select(b => (byte)(b ^ 0x5a)).ToArray());

            var error = Assert.Throws<FormatException>(() => ReadKey(RfcX, RfcY, other));
            Assert.That(error.Message, Does.Contain("its d doesn't belong to its x and y").Or.Contain("not a valid P-384 key"));
        }

        [TestCase("x", 47)]
        [TestCase("x", 49)]
        [TestCase("y", 0)]
        [TestCase("d", 47)]
        [TestCase("d", 49)]
        public void A_coordinate_or_private_part_of_another_size_is_refused(string member, int size)
        {
            var value = Base64UrlText.Encode(new byte[size].Select((_, i) => (byte)(i + 1)).ToArray());

            var error = Assert.Throws<FormatException>(() => ReadKey(
                member == "x" ? value : RfcX, member == "y" ? value : RfcY, member == "d" ? value : RfcD, kid: RfcKid));
            Assert.That(error.Message, Does.Contain($"{member} is not 48 bytes"));
        }

        [TestCase("x", "padded")]
        [TestCase("y", "padded")]
        [TestCase("y", "standard alphabet")]
        public void A_coordinate_must_be_spelled_canonically(string member, string spelling)
        {
            // Lenient decoders read each of these as the very same bytes. 48 bytes fill 64 characters exactly, so
            // there are no unused bits to set.
            var canonical = member == "x" ? RfcX : RfcY;
            var respelled = spelling switch
            {
                "padded" => canonical + "=",
                "standard alphabet" => canonical.Replace('-', '+').Replace('_', '/'),
                _ => throw new ArgumentException(spelling),
            };
            Assert.That(respelled, Is.Not.EqualTo(canonical));

            var error = Assert.Throws<FormatException>(() => ReadKey(member == "x" ? respelled : RfcX, member == "y" ? respelled : RfcY, kid: RfcKid));
            Assert.That(error.Message, Does.Contain($"{member} is not 48 bytes of base64url"));
        }

        [TestCase("crv", "P-256", "not an EC P-384 key")]
        [TestCase("kty", "AKP", "not an EC key")]
        [TestCase("kty", "OKP", "not an EC key")]
        [TestCase("alg", "ML-DSA-65", "not an AKP key")]
        [TestCase("alg", "ES256", "is for ES256")]
        public void An_ec_key_must_be_p384_for_es384(string member, string value, string message)
        {
            var key = new Dictionary<string, string?> { ["kty"] = "EC", ["crv"] = "P-384", ["x"] = RfcX, ["y"] = RfcY, ["alg"] = "ES384", ["kid"] = RfcKid };
            key[member] = value;

            var error = Assert.Throws<FormatException>(() => Read(key));
            Assert.That(error.Message, Does.Contain(message));
        }

        [Test]
        public void Generated_keys_read_back_whatever_their_bytes()
        {
            // About one key in 128 has a coordinate starting with a zero byte, which must still be 48 bytes
            for (var i = 0; i < 300; i++)
            {
                var set = KeySet.Create([AudienceEntry.Parse("/")], algorithm: IssuerKey.ES384);
                var read = KeySet.Parse(set.ToJson());
                Assert.That(read.SigningKey!.KeyId, Is.EqualTo(set.SigningKey!.KeyId));
                Assert.That(read.SigningKey.Verify(Data, set.SigningKey.Sign(Data)), Is.True);
            }
        }

        private static string RfcKid => Thumbprint(RfcX, RfcY);

        private static string Hex(string hex) => Base64UrlText.Encode(Convert.FromHexString(hex));

        private static string Thumbprint(string x, string y) => KeyAlgorithm.ES384.Thumbprint([.. Base64UrlText.Decode(x), .. Base64UrlText.Decode(y)]);

        private static IssuerKey ReadKey(string x, string y, string? d = null, string? kid = null) =>
            Read(new Dictionary<string, string?>
            {
                ["kty"] = "EC",
                ["crv"] = "P-384",
                ["x"] = x,
                ["y"] = y,
                ["d"] = d,
                ["alg"] = "ES384",
                ["kid"] = kid ?? Thumbprint(x, y),
            });

        private static IssuerKey Read(Dictionary<string, string?> members)
        {
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(members.Where(p => p.Value is not null).ToDictionary()));
            return IssuerKey.Read(document.RootElement);
        }

        private static string[] Parts(string token) => token[Constants.TokenPrefix.Length..].Split('.');

        private static string Join(params string[] parts) => Constants.TokenPrefix + string.Join('.', parts);

        private static byte[] Flip(byte[] bytes, int bit)
        {
            var copy = (byte[])bytes.Clone();
            copy[bit / 8] ^= (byte)(1 << (bit % 8));
            return copy;
        }

        /// <summary>A number as 48 big-endian bytes, as r and s are written.</summary>
        private static byte[] Bytes(BigInteger value)
        {
            var bytes = value.ToByteArray(isUnsigned: true, isBigEndian: true);
            return bytes.Length >= 48 ? bytes[^48..] : [.. new byte[48 - bytes.Length], .. bytes];
        }
    }
}
