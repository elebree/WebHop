using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;

namespace WebHop.Core
{
    /// <summary>
    /// Where origins open their tunnels: the <c>gw</c> of a key set and its tokens. It's a URL relative to the
    /// token's first <c>aud</c> host, resolved like a link relative to its page: a path (<c>/t-7f3k9q</c>) replaces
    /// only the path, and <c>//</c> replaces the host and the path. Two parts are WebHop's own: <c>*</c> as the host
    /// is the parent of the <c>aud</c> host, and a value without a path means
    /// <see cref="Constants.DefaultGatewayPath"/>. The scheme always comes from <c>aud</c>. Left out, origins connect
    /// on their own names at <c>/webhop</c>.
    /// </summary>
    /// <remarks>
    /// The form is strict, so that no value that reads as a path names a host, however a URL parser treats it: a path
    /// starts with exactly one <c>/</c>, has no empty, <c>.</c> or <c>..</c> segment and no trailing <c>/</c>, and
    /// holds only letters, digits, <c>-</c>, <c>.</c>, <c>_</c>, <c>~</c> and <c>/</c>. A host is lowercase, with an
    /// optional port; <c>*</c> is the whole host, without a port.
    /// </remarks>
    public sealed class GatewayLocation : IEquatable<GatewayLocation>
    {
        /// <summary>No <c>gw</c>: origins connect on their own names at <see cref="Constants.DefaultGatewayPath"/>.</summary>
        public static readonly GatewayLocation Default = new(null, -1, Constants.DefaultGatewayPath);

        /// <summary>The host of a hub at the parent of the origin's host.</summary>
        public const string ParentHost = "*";

        private GatewayLocation(string? host, int port, string path)
        {
            Host = host;
            Port = port;
            Path = path;
        }

        /// <summary>
        /// The hub: <see cref="ParentHost"/> for the parent of the origin's host, a host name, or null for the
        /// origin's own name.
        /// </summary>
        public string? Host { get; }

        /// <summary>A named hub's port; -1 for the scheme's default, and always for <c>*</c> and the origin's own name.</summary>
        public int Port { get; }

        /// <summary>The gateway path: tunnels open there, and the gateway answers <c>/status</c> and <c>/ask</c> under it.</summary>
        public string Path { get; }

        /// <summary>Whether origins open tunnels on a hub rather than on their own names.</summary>
        public bool IsHub => Host is not null;

        /// <summary>Whether the hub is the parent of each origin's host (<c>//*</c>).</summary>
        public bool IsParent => Host == ParentHost;

        /// <summary>The same gateway path on the origin's own name, without the hub.</summary>
        public GatewayLocation PathOnly => Host is null ? this : new(null, -1, Path);

        /// <summary>The shortest form, as key sets and tokens hold it; null for <see cref="Default"/>, which they leave out.</summary>
        public string? Value
        {
            get
            {
                var path = Path == Constants.DefaultGatewayPath ? "" : Path;
                if (Host is null)
                    return path.Length == 0 ? null : path;
                return "//" + Host + (Port >= 0 ? ":" + Port.ToString(CultureInfo.InvariantCulture) : "") + path;
            }
        }

        public static GatewayLocation Parse(string value) =>
            TryParse(value, out var location, out var error) ? location : throw new FormatException(error);

        /// <summary>Reads a <c>gw</c> as key sets and tokens hold it.</summary>
        public static bool TryParse(string? value, [NotNullWhen(true)] out GatewayLocation? location, [NotNullWhen(false)] out string? error)
        {
            location = null;
            if (string.IsNullOrEmpty(value))
                return Fail("it is empty", out error);
            if (!value.StartsWith('/'))
                return Fail($"`{value}` is neither a path such as /t-7f3k9q nor a hub such as //* or //hub.example.com", out error);

            if (!value.StartsWith("//", StringComparison.Ordinal))
            {
                if (!IsValidPath(value))
                    return Fail($"`{value}` is not a path of letters, digits, -, ., _ and ~ in segments, without a trailing /", out error);
                location = new GatewayLocation(null, -1, value);
                error = null;
                return true;
            }

            var rest = value[2..];
            var slash = rest.IndexOf('/');
            var authority = slash < 0 ? rest : rest[..slash];
            var path = slash < 0 ? Constants.DefaultGatewayPath : rest[slash..];
            if (slash >= 0 && !IsValidPath(path))
                return Fail($"`{value}`: `{path}` is not a path of letters, digits, -, ., _ and ~ in segments, without a trailing /", out error);

            if (authority == ParentHost)
            {
                location = new GatewayLocation(ParentHost, -1, path);
                error = null;
                return true;
            }
            if (authority.Length == 0)
                return Fail($"`{value}` names no host after //", out error);
            if (authority.Contains('*'))
                return Fail($"`{value}`: * stands only for the whole host, without a port, as in //*", out error);

            var host = authority;
            var port = -1;
            var colon = authority.IndexOf(':');
            if (colon >= 0)
            {
                host = authority[..colon];
                var digits = authority[(colon + 1)..];
                if (digits.Length is 0 or > 5 || digits[0] == '0' || !digits.All(char.IsAsciiDigit)
                    || (port = int.Parse(digits, CultureInfo.InvariantCulture)) > 65535)
                    return Fail($"`{value}`: `{digits}` is not a port", out error);
            }
            if (!IsValidHost(host))
                return Fail($"`{value}`: `{host}` is not a lowercase host name", out error);

            location = new GatewayLocation(host, port, path);
            error = null;
            return true;
        }

        /// <summary>
        /// Reads <c>issuer init --gateway</c>, which takes any form <see cref="TryParse"/> does, and a named hub also
        /// without the <c>//</c> (<c>example.com</c>, <c>example.com/t-7f3k9q</c>) or as a URL, and keeps the shortest:
        /// without the URL's scheme and its default port, a trailing <c>/</c> or the default path. A hub's name needs a
        /// dot there, so that a path missing its <c>/</c>, such as <c>t-7f3k9q</c>, names no host.
        /// <paramref name="scheme"/> is the URL's scheme, which must be the one of the set's hosts, as origins take
        /// theirs from <c>aud</c>; null when there was none.
        /// </summary>
        public static bool TryParseArgument(string value, [NotNullWhen(true)] out GatewayLocation? location, out string? scheme,
            [NotNullWhen(false)] out string? error)
        {
            location = null;
            scheme = null;
            value = value.Trim();

            var text = value;
            var schemeEnd = value.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd > 0)
            {
                scheme = value[..schemeEnd].ToLowerInvariant();
                if (scheme is not ("http" or "https"))
                    return Fail($"`{value}` is not an http(s) URL", out error);
                // From //, as the relative form
                text = value[(schemeEnd + 1)..];
            }
            else if (!value.StartsWith('/') && value.Split('/', 2)[0].Contains('.'))
            {
                text = "//" + value;
            }

            if (text.StartsWith("//", StringComparison.Ordinal))
            {
                var slash = text.IndexOf('/', 2);
                var authority = (slash < 0 ? text[2..] : text[2..slash]).ToLowerInvariant();
                var defaultPort = scheme switch { "https" => ":443", "http" => ":80", _ => null };
                if (defaultPort is not null && authority.EndsWith(defaultPort, StringComparison.Ordinal))
                    authority = authority[..^defaultPort.Length];
                text = "//" + authority + (slash < 0 ? "" : text[slash..]);
            }

            var pathStart = text.StartsWith("//", StringComparison.Ordinal) ? text.IndexOf('/', 2) : 0;
            if (pathStart >= 0)
            {
                var path = text[pathStart..].TrimEnd('/');
                if (path == Constants.DefaultGatewayPath)
                    path = "";
                text = text[..pathStart] + path;
            }

            if (text.Length == 0)
            {
                location = Default;
                error = null;
                return true;
            }
            if (TryParse(text, out location, out error))
                return true;

            // Git Bash on Windows passes /t-7f3k9q as C:/Program Files/Git/t-7f3k9q
            if (value.Length > 2 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] is '/' or '\\')
                error += ". Git Bash turned a path into a Windows path: set MSYS_NO_PATHCONV=1, or give a hub as a URL";
            return false;
        }

        /// <summary>
        /// The WebSocket URL an origin opens tunnels at, for its first <c>aud</c> host given as
        /// <paramref name="site"/>: its scheme, host and port.
        /// </summary>
        /// <exception cref="FormatException">
        /// The scheme is not http(s), or the hub is the parent of a host an origin doesn't take one of.
        /// </exception>
        public Uri Resolve(Uri site)
        {
            var scheme = WebSocketScheme(site.Scheme);
            var sitePort = site.IsDefaultPort ? -1 : site.Port;
            switch (Host)
            {
                case null:
                    return new UriBuilder(scheme, site.Host, sitePort, Path).Uri;

                case ParentHost:
                    var parent = ParentOf(site.Host)
                        ?? throw new FormatException(
                            $"Its gw `{Value}` connects to the parent of {site.Host}, which an origin takes only from a host name of three labels or more.");
                    return new UriBuilder(scheme, parent, sitePort, Path).Uri;

                default:
                    return new UriBuilder(scheme, Host, Port, Path).Uri;
            }
        }

        /// <summary>
        /// The WebSocket URL on a gateway given with <c>--gateway</c> or <c>--urls</c>, which replaces the scheme,
        /// host and port and keeps the gateway path.
        /// </summary>
        /// <exception cref="FormatException">The scheme is not http(s) or ws(s).</exception>
        public Uri On(Uri gateway) => new UriBuilder(WebSocketScheme(gateway.Scheme), gateway.Host, gateway.IsDefaultPort ? -1 : gateway.Port, Path).Uri;

        /// <summary>
        /// The parent an origin connects to for <c>//*</c>: the host without its first label. Null for a host of fewer
        /// than three labels, an IP address and <c>localhost</c>, whose parent might not be the issuer's.
        /// </summary>
        public static string? ParentOf(string host)
        {
            if (IPAddress.TryParse(host, out _) || host.Split('.').Length < 3)
                return null;
            return host[(host.IndexOf('.') + 1)..];
        }

        /// <summary>
        /// A gateway path: absolute, not <c>/</c>, without a trailing <c>/</c>, of segments of unreserved characters,
        /// none of them empty, <c>.</c> or <c>..</c>.
        /// </summary>
        public static bool IsValidPath([NotNullWhen(true)] string? path) =>
            path is { Length: > 1 } && path[0] == '/'
            && path[1..].Split('/').All(segment => segment.Length > 0 && segment is not ("." or "..")
                && segment.All(c => c is '-' or '.' or '_' or '~' or (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9')));

        private static bool IsValidHost(string host) =>
            host.Length > 0 && host[^1] != '.'
            && host.All(c => c is '-' or '.' or (>= 'a' and <= 'z') or (>= '0' and <= '9'))
            && Uri.CheckHostName(host) is UriHostNameType.Dns or UriHostNameType.IPv4;

        private static string WebSocketScheme(string scheme) => scheme switch
        {
            "https" or "wss" => "wss",
            "http" or "ws" => "ws",
            _ => throw new FormatException($"Unsupported WebHop gateway URL scheme: {scheme}"),
        };

        private static bool Fail(string message, out string error)
        {
            error = message;
            return false;
        }

        public bool Equals(GatewayLocation? other) => other is not null && Host == other.Host && Port == other.Port && Path == other.Path;
        public override bool Equals(object? obj) => Equals(obj as GatewayLocation);
        public override int GetHashCode() => HashCode.Combine(Host, Port, Path);

        /// <summary>The shortest form, or the default path when there's no <c>gw</c>.</summary>
        public override string ToString() => Value ?? Constants.DefaultGatewayPath;
    }
}
