using System.Globalization;

namespace WebHop.Core.Commands
{
    /// <summary>
    /// The <c>issuer</c> (init, list, public, rotate) and <c>token</c> (issue, list, revoke) commands of
    /// webhop. Values meant for other tools (a <c>whk_…</c> set, a <c>wh_…</c> token) go to
    /// <c>output</c> alone, so they can be piped; what's said about them goes to <c>error</c>.
    /// </summary>
    internal sealed class IssuerCommands(string tool, KeySetStore store, TextWriter output, TextWriter error, Func<DateTimeOffset> clock)
    {
        public static readonly HashSet<string> ValueFlags = ["origin", "lifetime", "max-lifetime", "tunnels", "gateway", "set", "alg"];
        public static readonly HashSet<string> BoolFlags = ["help", "relative", "all", "drop-old"];

        /// <summary>The commands as the tools run them: the user's own directory, the console, the clock.</summary>
        public static IssuerCommands Create(string tool) =>
            new(tool, new KeySetStore(KeySetStore.DefaultDirectory), Console.Out, Console.Error, () => DateTimeOffset.UtcNow);

        public int RunIssuer(IEnumerable<string> args)
        {
            var parsed = CliArgs.Parse(args, ValueFlags, BoolFlags, tool);
            if (parsed.Flag("help"))
                return Help(IssuerHelp(tool));

            string[] positional = [.. parsed.Positional];
            return positional switch
            {
                ["init", _, ..] => Init(positional[1..], parsed),
                ["init"] => throw new CliException($"Which hosts is the set for? For example: {tool} issuer init webhop.example.com"),
                ["list"] => List(),
                ["public", var set] => Public(set, parsed),
                ["rotate", var set] => Rotate(set, parsed),
                [] or ["help"] => Help(IssuerHelp(tool)),
                _ => throw new CliException($"Unknown issuer command: {string.Join(' ', parsed.Positional)}. Run `{tool} issuer help`."),
            };
        }

        public int RunToken(IEnumerable<string> args)
        {
            var parsed = CliArgs.Parse(args, ValueFlags, BoolFlags, tool);
            if (parsed.Flag("help"))
                return Help(TokenHelp(tool));

            string[] positional = [.. parsed.Positional];
            return positional switch
            {
                ["issue", _, ..] => Issue(positional[1..], parsed),
                ["issue"] => throw new CliException($"What does the token serve? For example: {tool} token issue app1.example.com"),
                ["list", var set] => ListTokens(set, parsed),
                ["revoke", var target] => Revoke(target, parsed),
                [] or ["help"] => Help(TokenHelp(tool)),
                _ => throw new CliException($"Unknown token command: {string.Join(' ', parsed.Positional)}. Run `{tool} token help`."),
            };
        }

        private int Init(IReadOnlyList<string> arguments, CliArgs parsed)
        {
            List<AudienceEntry> allow = [.. arguments.Select(Argument).Distinct()];
            var hosts = allow.Select(e => e.Host).OfType<string>().ToHashSet(StringComparer.Ordinal);
            if (hosts.Count == 0)
                throw new CliException($"Name a host the set is for, such as webhop.example.com or *.example.com, not paths alone.");

            // A random gateway path unless --gateway names one, so that scanners probing /webhop find nothing
            var randomPath = "/" + KeySet.RandomId();
            var gateway = GatewayArgument(parsed.Get("gateway") ?? randomPath, randomPath, allow);
            var algorithm = Algorithm(parsed);
            KeySet set;
            try
            {
                set = KeySet.Create(allow, gateway, Duration(parsed, "lifetime"), Duration(parsed, "max-lifetime"), algorithm);
            }
            catch (ArgumentException ex)
            {
                throw new CliException(ex.Message);
            }

            var path = parsed.Get("set");
            if (path is null)
            {
                // A host picks one set, so it may be in one only; a wildcard's set and an exact host's may both be
                foreach (var (other, existing) in store.Sets())
                    if (existing.Allow.FirstOrDefault(a => a.Host is { } h && hosts.Contains(h)) is { } taken)
                        throw new CliException($"The key set {Id(other)} allows {taken.Host} already, and a host picks one set. "
                            + $"Rotate its key with `{tool} issuer rotate {Id(other)}`, or remove {other} first.");
                store.EnsureDirectory();
                path = store.PathFor(set.Issuer);
            }
            if (File.Exists(path))
                throw new CliException($"{path} exists already. Remove it first, or write the set elsewhere.");

            try
            {
                set.Save(path, overwrite: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new CliException($"Cannot write {path}: {ex.Message}");
            }

            error.WriteLine($"Created the key set {set.Issuer} for {string.Join(", ", allow)} in {Path.GetFullPath(path)}, with an {algorithm} key.");
            // Shells change some forms of --gateway before it arrives, so say what it does
            error.WriteLine(WhereOriginsConnect(set));
            error.WriteLine("Keep the file private: whoever has it can issue tokens for the gateway.");
            error.WriteLine($"Set this on the gateway as {Constants.KeySetEnvironmentVariable}:");
            output.WriteLine(set.Encode());
            return 0;
        }

        private int List()
        {
            var files = store.List();
            if (files.Count == 0)
            {
                output.WriteLine($"No key sets in {store.Directory}. Create one with `{tool} issuer init <host>`.");
                return 0;
            }

            var now = clock();
            foreach (var path in files)
            {
                output.WriteLine(Id(path));
                try
                {
                    var set = KeySet.Load(path);
                    var signing = set.SigningKey;
                    var live = KeySetStore.ReadLog(path).Count(r => r.Expires + TokenValidator.ClockSkew >= now);
                    output.WriteLine($"  allow    {string.Join(", ", set.Allow)}");
                    output.WriteLine($"  gw       {set.Gateway}");
                    if (set.HubHosts.Count > 0)
                        output.WriteLine($"  hub      {string.Join(", ", set.HubHosts)}");
                    foreach (var key in set.Keys)
                        output.WriteLine($"  key      {key.KeyId} {key.Algorithm} {(key == signing ? "(signs)" : key.Retired is { } r ? $"(verifies, retired {Date(r)})" : "(verifies)")}");
                    output.WriteLine($"  tokens   {live} not expired");
                }
                catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
                {
                    output.WriteLine($"  cannot read: {ex.Message}");
                }
            }
            return 0;
        }

        private int Public(string argument, CliArgs parsed)
        {
            var (_, set) = Load(argument, parsed);
            output.WriteLine(set.Encode());
            return 0;
        }

        private int Rotate(string argument, CliArgs parsed)
        {
            var (path, set) = Load(argument, parsed);
            var algorithm = Algorithm(parsed);
            var dropOld = parsed.Flag("drop-old");
            var old = set.SigningKey;
            var dropped = dropOld ? set.Keys.Select(k => k.KeyId).ToList() : [];
            set.Rotate(clock(), algorithm, dropOld);
            Save(path, set);

            var added = set.SigningKey!;
            if (dropOld)
                error.WriteLine($"Added {added.Algorithm} key {added.KeyId} to {path} and dropped {(dropped.Count > 0 ? string.Join(", ", dropped) : "no other key")}. "
                    + "No token issued until now works once the gateway runs the new set: issue every token again.");
            else
                error.WriteLine(old is null
                    ? $"Added {added.Algorithm} key {added.KeyId} to {path}."
                    : $"Added {added.Algorithm} key {added.KeyId} to {path}; {old.Algorithm} key {old.KeyId} only verifies now, until its tokens have expired.");
            error.WriteLine($"Deploy the new public set on the gateway as {Constants.KeySetEnvironmentVariable}:");
            output.WriteLine(set.Encode());
            return 0;
        }

        private int Issue(IReadOnlyList<string> arguments, CliArgs parsed)
        {
            var entries = arguments.Select(Argument).ToList();

            var path = parsed.Get("set") is { } named ? SetOption(named) : FindSet(entries);
            var set = LoadFile(path);

            if (parsed.Flag("relative"))
                entries = [.. entries.Select(e => e.IsPath ? e : AudienceEntry.Parse(e.Path)).Distinct()];

            var origin = parsed.Get("origin");
            if (origin is not null && !OriginToken.IsValidOriginId(origin))
                throw new CliException($"--origin must be 1-63 lowercase letters and digits, not `{origin}`.");

            int? tunnels = null;
            if (parsed.Get("tunnels") is { } t)
                tunnels = int.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : throw new CliException("--tunnels needs a positive number.");

            var token = IssueAndLog(path, set, new TokenRequest { Audience = entries, Origin = origin, Lifetime = Duration(parsed, "lifetime"), Tunnels = tunnels });

            error.WriteLine($"Origin {token.Subject} serving {string.Join(", ", token.Audience)} until {Time(token.Expires)} (serial {token.Id}):");
            output.WriteLine(token.Value);
            return 0;
        }

        /// <summary>How long a token issued for <c>http --url</c> is valid unless --lifetime says otherwise, or the set's lifetime when that's shorter.</summary>
        public static readonly TimeSpan UrlTokenLifetime = TimeSpan.FromDays(1);

        /// <summary>
        /// For <c>http --url</c>: a token serving <paramref name="url"/>, from the set <paramref name="named"/> (its id or
        /// file, as <c>--set</c> takes them) or else the set on this machine that covers its host, valid for
        /// <paramref name="lifetime"/> or <see cref="UrlTokenLifetime"/>. Logged like any other, so <c>token list</c>
        /// and <c>token revoke --origin</c> find it; its serial is its origin id.
        /// </summary>
        public (OriginToken Token, string SetPath) IssueForUrl(string url, TimeSpan? lifetime, string? named = null)
        {
            var entry = Argument(url);
            if (entry.IsPath)
                throw new CliException($"--url needs a host, such as app1.example.com, not a path alone: its host picks the key set and the gateway.");

            var path = named is not null ? SetOption(named) : FindSet([entry]);
            var set = LoadFile(path);
            var token = IssueAndLog(path, set, new TokenRequest
            {
                Audience = [entry],
                Lifetime = lifetime ?? (set.Lifetime < UrlTokenLifetime ? set.Lifetime : UrlTokenLifetime),
            });
            return (token, path);
        }

        /// <summary>The one set the hosts of <paramref name="entries"/> pick; paths alone pick none.</summary>
        private string FindSet(IReadOnlyList<AudienceEntry> entries)
        {
            var hosts = entries.Where(e => !e.IsPath).ToList();
            if (hosts.Count == 0)
                throw new CliException("A path alone doesn't say which key set to use: write it with its host, or pass the set with --set.");
            List<string> picked = [.. hosts.Select(entry => store.Find(entry) switch
            {
                [] => throw NoSet(entry.Host!),
                [var one] => one,
                var several => throw new CliException($"The key sets {string.Join(", ", several.Select(Id))} all allow {entry.Host}; pass one with --set <id>."),
            })];
            if (picked.Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
                throw new CliException($"The arguments pick different key sets ({string.Join(", ", picked.Select(Id).Distinct())}); a token comes from one.");
            return picked[0];
        }

        private OriginToken IssueAndLog(string path, KeySet set, TokenRequest request)
        {
            OriginToken token;
            try
            {
                token = set.Issue(request, clock());
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                throw new CliException(ex.Message);
            }

            try
            {
                KeySetStore.AppendLog(path, token);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new CliException($"Cannot write the log beside {path}: {ex.Message}");
            }

            return token;
        }

        private int ListTokens(string argument, CliArgs parsed)
        {
            var (path, set) = Load(argument, parsed);
            var records = KeySetStore.ReadLog(path);
            if (records.Count == 0)
            {
                output.WriteLine($"No tokens issued from {path} yet.");
                return 0;
            }

            var now = clock();
            output.WriteLine($"{"SERIAL",-14}{"ORIGIN",-16}{"EXPIRES",-22}{"STATE",-9}SERVES");
            foreach (var record in records)
            {
                var state = set.Deny.Contains(record.Id) || record.IssuedAt < set.IssuedAfter ? "revoked"
                    : record.Expires + TokenValidator.ClockSkew < now ? "expired"
                    : "valid";
                output.WriteLine($"{record.Id,-14}{record.Subject,-16}{Time(record.Expires),-22}{state,-9}{string.Join(", ", record.Audience)}");
            }
            return 0;
        }

        private int Revoke(string target, CliArgs parsed)
        {
            var now = clock();
            string path;
            KeySet set;
            string revoked;

            if (target.StartsWith(Constants.TokenPrefix, StringComparison.Ordinal))
            {
                if (!OriginToken.TryParse(target, out var token, out var problem))
                    throw new CliException($"That is not a WebHop token: {problem}.");
                path = (parsed.Get("set") is { } named ? SetOption(named) : null)
                    ?? store.Sets().Where(s => s.Set.Issuer == token.Issuer).Select(s => s.Path).FirstOrDefault()
                    ?? throw new CliException($"No key set in {store.Directory} has issued it (iss {token.Issuer}). Pass the set with --set.");
                set = LoadFile(path);
                if (set.Issuer != token.Issuer)
                    throw new CliException($"{path} hasn't issued it: the set's iss is {set.Issuer}, the token's {token.Issuer}.");
                set.DenyToken(token.Id);
                revoked = $"Revoked the token of origin {token.Subject} (serial {token.Id}).";
            }
            else if (parsed.Flag("all"))
            {
                (path, set) = Load(target, parsed);
                set.RevokeAll(now);
                revoked = $"Revoked every token issued from the key set {Id(path)} until now.";
            }
            else if (parsed.Get("origin") is { } origin)
            {
                (path, set) = Load(target, parsed);
                var ids = new List<string>();
                foreach (var record in KeySetStore.ReadLog(path))
                {
                    var live = record.Expires + TokenValidator.ClockSkew >= now && !(record.IssuedAt < set.IssuedAfter);
                    if (record.Subject == origin && live && set.DenyToken(record.Id))
                        ids.Add(record.Id);
                }
                if (ids.Count == 0)
                    throw new CliException($"The log of the key set {Id(path)} has no unexpired, unrevoked token of origin {origin}.");
                revoked = $"Revoked {ids.Count} token{(ids.Count == 1 ? "" : "s")} of origin {origin} ({string.Join(", ", ids)}).";
            }
            else
            {
                throw new CliException($"Revoke what? Pass a token, or a host with --origin <id> or --all. Run `{tool} token help`.");
            }

            // Serials of tokens that have expired anyway need no denying any more
            var log = KeySetStore.ReadLog(path).ToDictionary(r => r.Id, r => r.Expires);
            set.ForgetDenied(id => log.TryGetValue(id, out var expires) && expires + TokenValidator.ClockSkew < now);
            Save(path, set);

            error.WriteLine(revoked);
            error.WriteLine($"Deploy the new public set on the gateway as {Constants.KeySetEnvironmentVariable}; it takes effect when the gateway restarts:");
            output.WriteLine(set.Encode());
            return 0;
        }

        private (string Path, KeySet Set) Load(string argument, CliArgs parsed)
        {
            var path = parsed.Get("set") is { } named ? SetOption(named) : Find(argument);
            return (path, LoadFile(path));
        }

        /// <summary>The set a command's argument names: a set file (….json), a set's id, or a host the set allows.</summary>
        private string Find(string argument)
        {
            if (KeySetStore.IsFilePath(argument))
                return File.Exists(argument) ? Path.GetFullPath(argument) : throw new CliException($"There is no key set file {argument}.");
            return store.ById(argument) ?? FindSet([Argument(argument)]);
        }

        /// <summary>
        /// --set: a set's id, else a set file's path, whatever its name, as a CI job gets the set as a secret file.
        /// </summary>
        private string SetOption(string value) => store.ById(value) ?? Path.GetFullPath(value);

        /// <summary>A set's id: its file's name, which <c>issuer init</c> makes its issuer id.</summary>
        private static string Id(string path) => Path.GetFileNameWithoutExtension(path);

        private CliException NoSet(string host) =>
            new($"No key set in {store.Directory} allows {host}. Create one with `{tool} issuer init {host}`, or pass one with --set.");

        private static KeySet LoadFile(string path)
        {
            try
            {
                return KeySet.Load(path);
            }
            catch (FormatException ex)
            {
                throw new CliException($"Cannot read the key set {ex.Message}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new CliException($"Cannot read {path}: {ex.Message}");
            }
        }

        /// <summary>Writes a changed set, dropping retired keys whose tokens have all expired.</summary>
        private void Save(string path, KeySet set)
        {
            set.DropRetiredKeys(clock());
            try
            {
                set.Save(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new CliException($"Cannot write {path}: {ex.Message}");
            }
        }

        private static AudienceEntry Argument(string value)
        {
            try
            {
                return KeySetStore.ParseArgument(value);
            }
            catch (FormatException ex)
            {
                throw new CliException($"`{value}` is not a host, a host with a path, or a URL: {ex.Message}.");
            }
        }

        /// <summary>
        /// --gateway, with <paramref name="defaultPath"/> when it names no path. A URL's scheme must be that of the set's
        /// hosts, as origins take theirs from aud.
        /// </summary>
        private static GatewayLocation GatewayArgument(string value, string defaultPath, IReadOnlyList<AudienceEntry> allow)
        {
            if (!GatewayLocation.TryParseArgument(value, defaultPath, out var location, out var scheme, out var problem))
                throw new CliException($"--gateway: {problem}.");
            if (scheme is not null && allow.FirstOrDefault(a => !a.IsPath && a.Scheme != scheme) is { } other)
                throw new CliException($"--gateway is an {scheme}:// URL, but the set serves {other}: origins take the scheme from what they serve, so leave it out or match it.");
            return location;
        }

        /// <summary>Where an origin of the set's first host opens its tunnels, and which setup that suits.</summary>
        private static string WhereOriginsConnect(KeySet set)
        {
            // An origin of the first host the set allows, or with a hub of its first wildcard, which the hub is for;
            // app1 for the * of a wildcard
            var hosts = set.Allow.Where(a => !a.IsPath).ToList();
            var sample = (set.Gateway.IsHub ? hosts.FirstOrDefault(a => a.IsPattern) : null) ?? hosts[0];
            var site = sample.ConnectUri("app1")!;
            var gateway = set.GatewayFor([sample]);
            string where;
            try
            {
                where = gateway.Resolve(site).AbsoluteUri;
            }
            catch (FormatException ex)
            {
                where = $"nowhere without --gateway: {ex.Message}";
            }

            var origin = site.GetLeftPart(UriPartial.Authority);
            if (gateway.IsHub)
                return $"An origin of {origin} opens its tunnels at {where}, the hub. That suits Caddy with on-demand TLS, whose ask URL is http://<gateway>{set.Gateway.Path}/ask.";
            var hint = !set.Gateway.IsHub && set.Allow.FirstOrDefault(a => a.IsPattern) is { } wildcard
                ? $" For Caddy with on-demand TLS, create the set with --gateway {wildcard.Host![2..]} instead."
                : "";
            return $"An origin of {origin} opens its tunnels at {where}, on its own name.{hint}";
        }

        /// <summary>--alg, in any case, or the default.</summary>
        private static string Algorithm(CliArgs parsed) =>
            parsed.Get("alg") is not { } value ? IssuerKey.DefaultAlgorithm
            : IssuerKey.Algorithms.FirstOrDefault(a => a.Equals(value, StringComparison.OrdinalIgnoreCase))
                ?? throw new CliException($"--alg must be {string.Join(" or ", IssuerKey.Algorithms)}, not `{value}`.");

        private static TimeSpan? Duration(CliArgs parsed, string flag) =>
            parsed.Get(flag) is { } value
                ? Durations.TryParse(value, out var duration) ? duration : throw new CliException($"--{flag} takes a number and a unit, such as 30m, 12h or 7d, not `{value}`.")
                : null;

        private static string Time(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

        private static string Date(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        private int Help(string text)
        {
            output.WriteLine(text);
            return 0;
        }

        public static string IssuerHelp(string tool) => $"""
            NAME:
              issuer - create and manage key sets, which sign the tokens of a gateway's origins

            USAGE:
              {tool} issuer init <host>... [flags]   a new key set for a gateway, allowing those hosts
                                                     and paths; prints whk_… for it
              {tool} issuer list                     the key sets on this machine
              {tool} issuer public <host|id|file>    print the set's whk_… again
              {tool} issuer rotate <host|id|file>    a new signing key; the old one only verifies
              {tool} issuer rotate <host|id|file> --drop-old
                                                     the same, dropping the old keys at once (a
                                                     leaked set): every token needs issuing again

            EXAMPLES:
              {tool} issuer init webhop.example.com
              {tool} issuer init *.example.com *.example.org
              {tool} issuer init *.example.com --gateway example.com
              {tool} issuer init webhop.example.com --gateway /t-7f3k9q
              {tool} issuer init example.com/api/v1 /frontend/
              {tool} issuer rotate *.example.com --alg ES256

            FLAGS:
              --alg string            the new key's algorithm: {string.Join(" or ", IssuerKey.Algorithms)} (default {IssuerKey.DefaultAlgorithm})
              --drop-old              with rotate: drop the old keys at once instead of letting them verify
              --gateway string        where origins open tunnels: a path (/t-7f3k9q), a hub
                                      (example.com, for Caddy's on-demand TLS), both
                                      (example.com/t-7f3k9q), or '//*' for a hub at the parent
                                      of each wildcard host, one per domain; without a path, a
                                      random one (default: a random path on each origin's own name)
              --lifetime duration     how long tokens are valid by default (default 30d)
              --max-lifetime duration the longest a token may be valid (default 90d)
              --set string            the set's id or file, instead of finding it by host; with
                                      init, the file to write instead of <id>.json in
                                      {KeySetStore.DefaultDirectory}

            Each set is a file named after its random id. A host picks the set that allows it,
            else the one whose wildcard covers it (app1.example.com picks the set of
            *.example.com); init lets no two sets allow the same host. Write _.example.com for
            *.example.com in shells that expand *.
            """;

        public static string TokenHelp(string tool) => $"""
            NAME:
              token - issue and revoke the tokens origins connect with

            USAGE:
              {tool} token issue <host[/path]|url>... [flags]   a token serving those; prints wh_…
              {tool} token list <host|id|file>                  the tokens issued from a set
              {tool} token revoke <token>                       revoke a token; prints the new whk_…
              {tool} token revoke <host|id|file> --origin <id>  revoke an origin's tokens, found in the log
              {tool} token revoke <host|id|file> --all          revoke every token issued until now

            EXAMPLES:
              {tool} token issue app1.example.com
              {tool} token issue webhop.example.com/api/v1 --lifetime 7d
              {tool} token issue *.example.com/robots.txt
              {tool} token issue app1.example.com app1.example.org --tunnels 5

            FLAGS:
              --origin string         the origin id: lowercase letters and digits (default: the token's serial)
              --lifetime duration     how long it's valid, such as 12h or 7d (default: the set's)
              --tunnels int           the most tunnels at once (default {Constants.DefaultTunnels})
              --relative              serve the path on whatever host the origin connects to
              --set string            the set's id or file, instead of finding it by host
              --all                   with revoke: every token of the set

            Without a scheme, hosts are https://; write http:// for a gateway without TLS.
            """;
    }
}
