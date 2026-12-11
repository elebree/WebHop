using System.Text;
using System.Text.Json;

namespace WebHop.Core
{
    /// <summary>
    /// The private key sets on this machine, in a directory restricted to the user: <c>%APPDATA%\webhop\keys</c>
    /// on Windows, <c>~/.config/webhop/keys</c> elsewhere. Each set's file is named after its random issuer id,
    /// <c>h3x9k2p7m4qz.json</c>, so the name never has to agree with what the set allows: a host finds the set whose
    /// <c>allow</c> lists it (<see cref="Find"/>). Beside each set, a log (<c>h3x9k2p7m4qz.log</c>) lists the tokens
    /// issued from it, never the tokens themselves.
    /// </summary>
    public sealed class KeySetStore(string directory)
    {
        public static string DefaultDirectory { get; } =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "webhop", "keys");

        public string Directory { get; } = directory;

        /// <summary>The file of the set with the issuer id <paramref name="id"/>, whether it exists or not.</summary>
        public string PathFor(string id) => Path.Combine(Directory, id + ".json");

        /// <summary>The set files in the directory.</summary>
        public IReadOnlyList<string> List() =>
            System.IO.Directory.Exists(Directory)
                ? [.. System.IO.Directory.GetFiles(Directory, "*.json").Order(StringComparer.OrdinalIgnoreCase)]
                : [];

        /// <summary>The sets in the directory that can be read, with their files; the others are left out.</summary>
        public IEnumerable<(string Path, KeySet Set)> Sets()
        {
            foreach (var path in List())
            {
                KeySet set;
                try
                {
                    set = KeySet.Load(path);
                }
                catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                yield return (path, set);
            }
        }

        /// <summary>The file of the set whose id is <paramref name="id"/>, or null when the directory has none.</summary>
        public string? ById(string id) =>
            OriginToken.IsValidOriginId(id) && PathFor(id) is var path && File.Exists(path) ? path : null;

        /// <summary>
        /// The files of the sets the host of <paramref name="entry"/> picks: those whose <c>allow</c> lists that host
        /// (that pattern, for a pattern), else those with a wildcard that covers it, as a TLS wildcard covers one label.
        /// Paths alone in <c>allow</c> count for no host, and a path alone picks none. <c>issuer init</c> lets no two
        /// sets list the same host, so more than one means files put here some other way.
        /// </summary>
        public IReadOnlyList<string> Find(AudienceEntry entry)
        {
            if (entry.Host is not { } host)
                return [];

            var sets = Sets().ToList();
            List<string> own = [.. sets.Where(s => s.Set.Allow.Any(a => a.Host == host)).Select(s => s.Path)];
            if (own.Count > 0 || entry.IsPattern)
                return own;
            return [.. sets.Where(s => s.Set.Allow.Any(a => a.IsPattern && a.CoversHost(host))).Select(s => s.Path)];
        }

        /// <summary>Whether a command's argument names a set file rather than a host: set files end in .json, hosts never do.</summary>
        public static bool IsFilePath(string argument) => argument.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// A command's argument as an <c>aud</c> or <c>allow</c> entry: a host, a host with a path, or a URL,
        /// <c>https://</c> without a scheme. <c>_.</c> stands for <c>*.</c>, for shells that expand <c>*</c>.
        /// A path alone stays one.
        /// </summary>
        /// <exception cref="FormatException">It's neither.</exception>
        public static AudienceEntry ParseArgument(string argument)
        {
            var value = argument.Trim();
            if (value.StartsWith('/'))
                return AudienceEntry.Parse(value);

            var schemeEnd = value.IndexOf("://", StringComparison.Ordinal);
            var scheme = schemeEnd >= 0 ? value[..(schemeEnd + 3)] : "https://";
            var rest = schemeEnd >= 0 ? value[(schemeEnd + 3)..] : value;
            if (rest.StartsWith("_.", StringComparison.Ordinal))
                rest = "*" + rest[1..];
            return AudienceEntry.Parse(scheme + rest);
        }

        /// <summary>The log of tokens issued from a set: beside it, <c>.log</c> for <c>.json</c>.</summary>
        public static string LogPath(string setPath) => Path.ChangeExtension(setPath, ".log");

        /// <summary>
        /// Appends a token's serial, origin id (when it has one), audience and times, never the token itself, to its
        /// set's log.
        /// </summary>
        public static void AppendLog(string setPath, OriginToken token)
        {
            var line = KeySet.WriteJson(writer =>
            {
                writer.WriteString("jti", token.Id);
                // As in the token: without sub, the serial is the origin id
                if (!token.SubjectOmitted)
                    writer.WriteString("sub", token.Subject);
                writer.WriteStartArray("aud");
                foreach (var entry in token.Audience)
                    writer.WriteStringValue(entry.Value);
                writer.WriteEndArray();
                writer.WriteNumber("iat", token.IssuedAt.ToUnixTimeSeconds());
                writer.WriteNumber("exp", token.Expires.ToUnixTimeSeconds());
            });

            var options = new FileStreamOptions { Mode = FileMode.Append, Access = FileAccess.Write, Share = FileShare.Read };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var stream = new FileStream(LogPath(setPath), options);
            stream.Write(Encoding.UTF8.GetBytes(line + "\n"));
        }

        /// <summary>The tokens issued from a set, oldest first; lines that can't be read are skipped.</summary>
        public static IReadOnlyList<IssuedTokenRecord> ReadLog(string setPath)
        {
            var path = LogPath(setPath);
            if (!File.Exists(path))
                return [];

            var records = new List<IssuedTokenRecord>();
            foreach (var line in File.ReadLines(path))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                try
                {
                    using var document = JsonDocument.Parse(line);
                    var root = document.RootElement;
                    var id = root.GetProperty("jti").GetString()!;
                    records.Add(new IssuedTokenRecord(
                        id,
                        root.TryGetProperty("sub", out var sub) ? sub.GetString()! : id,
                        [.. root.GetProperty("aud").EnumerateArray().Select(a => a.GetString()!)],
                        DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("iat").GetInt64()),
                        DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("exp").GetInt64())));
                }
                catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
                {
                    // A line written by hand or cut off: the others still count
                }
            }
            return records;
        }

        /// <summary>
        /// Creates the directory restricted to the user (on Unix; on Windows it inherits the profile's access rules).
        /// </summary>
        public void EnsureDirectory()
        {
            if (OperatingSystem.IsWindows())
                System.IO.Directory.CreateDirectory(Directory);
            else
                System.IO.Directory.CreateDirectory(Directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>
    /// A line of a set's log: a token issued from it. <c>Subject</c> is its origin id, the serial for a token issued
    /// without one.
    /// </summary>
    public sealed record IssuedTokenRecord(string Id, string Subject, IReadOnlyList<string> Audience, DateTimeOffset IssuedAt, DateTimeOffset Expires);
}
