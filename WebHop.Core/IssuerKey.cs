using System.Text.Json;

namespace WebHop.Core
{
    /// <summary>
    /// One issuer key, as a JWK: an ML-DSA-65 key (RFC 9964's AKP) or an ECDSA P-256 key, which signs tokens with
    /// its own algorithm and no other. Its <c>kid</c> is its RFC 7638 thumbprint, so two keys never share a name. In
    /// a private set it has its private part (<c>priv</c> or <c>d</c>); a retired key keeps only its public part to
    /// verify tokens it signed before.
    /// </summary>
    public sealed class IssuerKey
    {
        /// <summary>ML-DSA-65 (FIPS 204, RFC 9964): post-quantum, and what new keys use unless told otherwise.</summary>
        public const string MLDsa65 = "ML-DSA-65";

        /// <summary>ES256 (RFC 7518): ECDSA on P-256 with SHA-256.</summary>
        public const string ES256 = "ES256";

        public const string DefaultAlgorithm = MLDsa65;

        /// <summary>The algorithms WebHop's keys may have, the default first.</summary>
        public static IReadOnlyList<string> Algorithms { get; } = [.. KeyAlgorithm.All.Select(a => a.Name)];

        private readonly KeyAlgorithm algorithm;
        private readonly byte[] publicKey;
        private readonly byte[]? privateKey;

        private IssuerKey(KeyAlgorithm algorithm, byte[] publicKey, byte[]? privateKey, bool verifyOnly, DateTimeOffset? retired)
        {
            this.algorithm = algorithm;
            this.publicKey = publicKey;
            this.privateKey = privateKey;
            VerifyOnly = verifyOnly;
            Retired = retired;
            KeyId = algorithm.Thumbprint(publicKey);
        }

        /// <summary><c>kid</c>: the key's RFC 7638 thumbprint.</summary>
        public string KeyId { get; }

        /// <summary><c>alg</c>: what the key signs with. Its tokens state it, and the gateway takes no other with it.</summary>
        public string Algorithm => algorithm.Name;

        /// <summary>The exact length of the key's signatures.</summary>
        internal int SignatureSize => algorithm.SignatureSize;

        /// <summary>Whether it has its private part (<c>priv</c> or <c>d</c>).</summary>
        public bool HasPrivateKey => privateKey is not null;

        /// <summary>Whether it only verifies (<c>"key_ops": ["verify"]</c>), as a rotated-out key does.</summary>
        public bool VerifyOnly { get; }

        /// <summary>When it was rotated out; kept in private sets only.</summary>
        public DateTimeOffset? Retired { get; }

        public bool CanSign => privateKey is not null && !VerifyOnly;

        /// <exception cref="ArgumentException"><paramref name="algorithm"/> is not one of <see cref="Algorithms"/>.</exception>
        public static IssuerKey Generate(string algorithm = DefaultAlgorithm)
        {
            var kind = Find(algorithm);
            var (publicPart, privatePart) = kind.Generate();
            return new IssuerKey(kind, publicPart, privatePart, verifyOnly: false, retired: null);
        }

        private static KeyAlgorithm Find(string algorithm) =>
            KeyAlgorithm.Find(algorithm) ?? throw new ArgumentException($"WebHop's keys are {string.Join(" or ", Algorithms)}, not {algorithm}.", nameof(algorithm));

        /// <summary>The key without its private part, only verifying from <paramref name="when"/> on.</summary>
        internal IssuerKey Retire(DateTimeOffset when) => new(algorithm, publicKey, null, verifyOnly: true, retired: when);

        internal IssuerKey WithoutPrivateKey() => new(algorithm, publicKey, null, VerifyOnly, Retired);

        /// <summary>A signature of <paramref name="data"/> with the key's algorithm, in the form JWS carries it.</summary>
        internal byte[] Sign(byte[] data)
        {
            if (!CanSign)
                throw new InvalidOperationException($"Key {KeyId} only verifies.");
            return algorithm.Sign(publicKey, privateKey!, data);
        }

        /// <summary>
        /// Whether <paramref name="signature"/> is this key's signature of <paramref name="data"/>, checked with the
        /// public part only. One of any length but <see cref="SignatureSize"/> is refused.
        /// </summary>
        internal bool Verify(byte[] data, byte[] signature) => algorithm.Verify(publicKey, data, signature);

        /// <param name="isPrivate">Whether to write the private part and <c>retired</c>, which the public set leaves out.</param>
        internal void WriteTo(Utf8JsonWriter writer, bool isPrivate)
        {
            writer.WriteStartObject();
            writer.WriteString("kty", algorithm.KeyType);
            algorithm.WriteKey(writer, publicKey, isPrivate ? privateKey : null);
            writer.WriteString("alg", Algorithm);
            writer.WriteString("kid", KeyId);
            if (VerifyOnly)
            {
                writer.WriteStartArray("key_ops");
                writer.WriteStringValue("verify");
                writer.WriteEndArray();
            }
            if (isPrivate && Retired is { } retired)
                writer.WriteNumber("retired", retired.ToUnixTimeSeconds());
            writer.WriteEndObject();
        }

        /// <exception cref="FormatException">
        /// It isn't a key of one of <see cref="Algorithms"/> with its thumbprint as <c>kid</c>.
        /// </exception>
        internal static IssuerKey Read(JsonElement key)
        {
            if (key.ValueKind != JsonValueKind.Object)
                throw new FormatException("a key is not a JSON object");

            var kid = JsonValues.String(key, "kid");
            var name = kid is null ? "a key" : $"key {kid}";
            // The algorithm comes from the key, never from a token: every key states its own
            if (JsonValues.String(key, "alg") is not { } alg)
                throw new FormatException($"{name} states no alg");
            var algorithm = KeyAlgorithm.Find(alg) ?? throw new FormatException($"{name} is for {alg}; WebHop's keys are {string.Join(" or ", Algorithms)}");
            if (JsonValues.String(key, "kty") != algorithm.KeyType)
                throw new FormatException($"{name} is not an {algorithm.KeyType} key, as {alg} keys are");

            var (publicPart, privatePart) = algorithm.ReadKey(key, name);

            var verifyOnly = false;
            if (key.TryGetProperty("key_ops", out var ops))
            {
                var values = JsonValues.Strings(ops) ?? throw new FormatException($"{name}: key_ops is not a list of strings");
                verifyOnly = values.Contains("verify") && !values.Contains("sign");
            }

            var retired = JsonValues.Time(key, "retired", name);
            var result = new IssuerKey(algorithm, publicPart, privatePart, verifyOnly, retired);
            if (kid is null)
                throw new FormatException($"key {result.KeyId} has no kid");
            if (kid != result.KeyId)
                throw new FormatException($"key {kid}: its kid is not its RFC 7638 thumbprint ({result.KeyId})");
            return result;
        }
    }
}
