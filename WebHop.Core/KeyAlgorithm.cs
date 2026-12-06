using System.Text.Json;

namespace WebHop.Core
{
    /// <summary>
    /// What an issuer key's algorithm decides: its JWK members, its RFC 7638 thumbprint, and how it signs and
    /// verifies. <see cref="IssuerKey"/> holds a key's bytes in its algorithm's form
    /// (a public part, and in a private set a private part) and leaves all of that here.
    /// </summary>
    internal abstract class KeyAlgorithm
    {
        public static readonly KeyAlgorithm ES256 = new Es256Algorithm();

        public static readonly KeyAlgorithm MLDsa65 = new MLDsa65Algorithm();

        /// <summary>Every algorithm WebHop's keys may have; the first is what new keys get by default.</summary>
        public static IReadOnlyList<KeyAlgorithm> All { get; } = [MLDsa65, ES256];

        public static KeyAlgorithm? Find(string? name) => All.FirstOrDefault(a => a.Name == name);

        /// <summary>The JOSE <c>alg</c>: the key's, and the one every token it signs states.</summary>
        public abstract string Name { get; }

        /// <summary>The JWK <c>kty</c> of its keys.</summary>
        public abstract string KeyType { get; }

        /// <summary>A signature's exact length in bytes, as JWS carries it.</summary>
        public abstract int SignatureSize { get; }

        /// <summary>A new key: its public part and its private part.</summary>
        public abstract (byte[] PublicKey, byte[] PrivateKey) Generate();

        public abstract byte[] Sign(byte[] publicKey, byte[] privateKey, byte[] data);

        /// <summary>Whether <paramref name="signature"/> is a signature of <paramref name="data"/>; one of any other length isn't.</summary>
        public abstract bool Verify(byte[] publicKey, byte[] data, byte[] signature);

        /// <summary>The RFC 7638 thumbprint: SHA-256 of the key type's required members, in order.</summary>
        public abstract string Thumbprint(byte[] publicKey);

        /// <summary>Writes the members that hold the key: the public ones, and the private one when given.</summary>
        public abstract void WriteKey(Utf8JsonWriter writer, byte[] publicKey, byte[]? privateKey);

        /// <summary>Reads the members that hold the key and checks them, the private part against the public one included.</summary>
        /// <param name="name">How messages name the key.</param>
        /// <exception cref="FormatException">One is missing or malformed, or they don't belong together.</exception>
        public abstract (byte[] PublicKey, byte[]? PrivateKey) ReadKey(JsonElement key, string name);

        /// <summary>A member of exactly <paramref name="size"/> bytes of canonical base64url; null when there is none.</summary>
        /// <exception cref="FormatException">It's there, but not that.</exception>
        protected static byte[]? Bytes(JsonElement key, string member, int size, string name)
        {
            if (!key.TryGetProperty(member, out var value))
                return null;
            return value.ValueKind == JsonValueKind.String && Base64UrlText.TryDecode(value.GetString(), out var bytes) && bytes.Length == size
                ? bytes
                : throw new FormatException($"{name}: {member} is not {size} bytes of base64url");
        }
    }
}
