using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WebHop.Core
{
    /// <summary>
    /// ES256 (RFC 7518 §3.4): ECDSA on P-256 with SHA-256, with .NET's own ECDsa. A key is an EC JWK; its public part
    /// here is x‖y, 32 bytes each, and its private part d.
    /// </summary>
    internal sealed class Es256Algorithm : KeyAlgorithm
    {
        private const int CoordinateSize = 32;

        public override string Name => IssuerKey.ES256;

        public override string KeyType => "EC";

        /// <summary>r and s, 32 bytes each (IEEE P1363), as JWS carries them.</summary>
        public override int SignatureSize => 64;

        public override (byte[] PublicKey, byte[] PrivateKey) Generate()
        {
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var parameters = ecdsa.ExportParameters(includePrivateParameters: true);
            return ([.. parameters.Q.X!, .. parameters.Q.Y!], parameters.D!);
        }

        /// <summary>SHA-256 and the raw r‖s (IEEE P1363) form JWS uses.</summary>
        public override byte[] Sign(byte[] publicKey, byte[] privateKey, byte[] data)
        {
            using var ecdsa = Create(publicKey, privateKey);
            return ecdsa.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }

        /// <summary>Exactly 64 bytes of r‖s, checked with the public part only. Any other length, such as DER, is refused.</summary>
        public override bool Verify(byte[] publicKey, byte[] data, byte[] signature)
        {
            if (signature.Length != SignatureSize)
                return false;
            using var ecdsa = Create(publicKey, null);
            return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }

        public override string Thumbprint(byte[] publicKey)
        {
            var json = $$"""{"crv":"P-256","kty":"EC","x":"{{Base64UrlText.Encode(X(publicKey))}}","y":"{{Base64UrlText.Encode(Y(publicKey))}}"}""";
            return Base64UrlText.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        }

        public override void WriteKey(Utf8JsonWriter writer, byte[] publicKey, byte[]? privateKey)
        {
            writer.WriteString("crv", "P-256");
            writer.WriteString("x", Base64UrlText.Encode(X(publicKey)));
            writer.WriteString("y", Base64UrlText.Encode(Y(publicKey)));
            if (privateKey is not null)
                writer.WriteString("d", Base64UrlText.Encode(privateKey));
        }

        public override (byte[] PublicKey, byte[]? PrivateKey) ReadKey(JsonElement key, string name)
        {
            if (JsonValues.String(key, "crv") != "P-256")
                throw new FormatException($"{name} is not an EC P-256 key");

            var x = Bytes(key, "x", CoordinateSize, name) ?? throw new FormatException($"{name} has no x");
            var y = Bytes(key, "y", CoordinateSize, name) ?? throw new FormatException($"{name} has no y");
            var d = Bytes(key, "d", CoordinateSize, name);
            byte[] publicKey = [.. x, .. y];

            try
            {
                // Rejects a point that isn't on the curve, and a d that doesn't belong to it
                using var ecdsa = Create(publicKey, d);
                if (d is not null)
                {
                    var check = ecdsa.ExportParameters(includePrivateParameters: false);
                    if (!check.Q.X!.AsSpan().SequenceEqual(x) || !check.Q.Y!.AsSpan().SequenceEqual(y))
                        throw new FormatException($"{name}: its d doesn't belong to its x and y");
                }
            }
            // Windows reports a point off the curve as PlatformNotSupportedException ("its parameters are not valid
            // for this platform"); either way it's a key file problem, not a crash
            catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException)
            {
                throw new FormatException($"{name} is not a valid P-256 key: {ex.Message}");
            }

            return (publicKey, d);
        }

        private static ECDsa Create(byte[] publicKey, byte[]? privateKey) => ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = X(publicKey), Y = Y(publicKey) },
            D = privateKey,
        });

        private static byte[] X(byte[] publicKey) => publicKey[..CoordinateSize];

        private static byte[] Y(byte[] publicKey) => publicKey[CoordinateSize..];
    }
}
