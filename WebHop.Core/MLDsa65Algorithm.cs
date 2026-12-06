using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace WebHop.Core
{
    /// <summary>
    /// ML-DSA-65 (FIPS 204) as RFC 9964 puts it in JOSE: pure ML-DSA with an empty context, the raw 3309-byte
    /// signature in the JWS, and an AKP JWK whose <c>pub</c> is the 1952-byte encoded public key and whose
    /// <c>priv</c> is the 32-byte seed it comes from. BouncyCastle does the ML-DSA itself, alike on every platform
    /// and .NET version; .NET's own MLDsa needs .NET 10 and a system that has it.
    /// </summary>
    internal sealed class MLDsa65Algorithm : KeyAlgorithm
    {
        public const int PublicKeySize = 1952;
        public const int SeedSize = 32;

        private static readonly MLDsaParameters Parameters = MLDsaParameters.ml_dsa_65;

        public override string Name => IssuerKey.MLDsa65;

        /// <summary>RFC 9964's Algorithm Key Pair: the key's alg says how to read its pub and priv.</summary>
        public override string KeyType => "AKP";

        public override int SignatureSize => 3309;

        /// <summary>A random seed, which is the private key (FIPS 204's ξ), and the public key it expands to.</summary>
        public override (byte[] PublicKey, byte[] PrivateKey) Generate()
        {
            var seed = RandomNumberGenerator.GetBytes(SeedSize);
            return (PublicKeyOf(seed), seed);
        }

        /// <summary>Hedged, as FIPS 204 signs by default: every signature mixes in fresh randomness.</summary>
        public override byte[] Sign(byte[] publicKey, byte[] privateKey, byte[] data)
        {
            var signer = new MLDsaSigner(Parameters, deterministic: false);
            signer.Init(true, new ParametersWithRandom(MLDsaPrivateKeyParameters.FromSeed(Parameters, privateKey), new SecureRandom()));
            signer.BlockUpdate(data, 0, data.Length);
            return signer.GenerateSignature();
        }

        public override bool Verify(byte[] publicKey, byte[] data, byte[] signature)
        {
            if (signature.Length != SignatureSize)
                return false;
            var verifier = new MLDsaSigner(Parameters, deterministic: false);
            verifier.Init(false, MLDsaPublicKeyParameters.FromEncoding(Parameters, publicKey));
            verifier.BlockUpdate(data, 0, data.Length);
            return verifier.VerifySignature(signature);
        }

        /// <summary>RFC 9964 §6: the required members of an AKP key are alg, kty and pub.</summary>
        public override string Thumbprint(byte[] publicKey)
        {
            var json = $$"""{"alg":"{{Name}}","kty":"{{KeyType}}","pub":"{{Base64UrlText.Encode(publicKey)}}"}""";
            return Base64UrlText.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        }

        public override void WriteKey(Utf8JsonWriter writer, byte[] publicKey, byte[]? privateKey)
        {
            writer.WriteString("pub", Base64UrlText.Encode(publicKey));
            if (privateKey is not null)
                writer.WriteString("priv", Base64UrlText.Encode(privateKey));
        }

        public override (byte[] PublicKey, byte[]? PrivateKey) ReadKey(JsonElement key, string name)
        {
            // Every 1952 bytes decode to a public key (FIPS 204 pkDecode has no invalid encodings of that length)
            var publicKey = Bytes(key, "pub", PublicKeySize, name) ?? throw new FormatException($"{name} has no pub");
            var seed = Bytes(key, "priv", SeedSize, name);

            // RFC 9964 §7.4: a pub and priv that don't belong together can cost the private key
            if (seed is not null && !PublicKeyOf(seed).AsSpan().SequenceEqual(publicKey))
                throw new FormatException($"{name}: its priv doesn't belong to its pub");

            return (publicKey, seed);
        }

        private static byte[] PublicKeyOf(byte[] seed) => MLDsaPrivateKeyParameters.FromSeed(Parameters, seed).GetPublicKeyEncoded();
    }
}
