using CommandLine;
using System.Reflection;

namespace UnchainedLauncher.CLI.Commands;

// Preserve the launcher's one-value token boundaries before grouping repeatable options.
// Read only arity from the attributes; CommandLineParser owns conversion and binding.
internal static class LauncherTokens {
    public static List<string> Canonicalize(string[] args, out Dictionary<string, Type> options) {
        var result = new List<string>();
        options = [];
        var query = false;
        for (var i = 0; i < args.Length; i++) {
            var token = args[i];
            var split = token.StartsWith("--", StringComparison.Ordinal) ? token.IndexOfAny(['=', ':']) : -1;
            var key = split < 0 ? token : token[..split];
            if (options.TryGetValue(key, out var type) && type != typeof(bool) || key == "--config-path") {
                var value = split >= 0 ? token[(split + 1)..] : i + 1 < args.Length &&
                    (type != typeof(bool?) || bool.TryParse(args[i + 1], out _)) ? args[++i] : "";
                result.Add(key + "=" + (string.IsNullOrWhiteSpace(value) ? "" : value));
                continue;
            }
            if (type == typeof(bool) && split >= 0) { result.Add("--invalid-switch-assignment"); continue; }
            if (query && token is "get" or "list" or "versions") {
                options = Options(token == "get" ? typeof(GetVerb) : typeof(QueryVerb));
                query = false;
            }
            else if (options.Count == 0) {
                if (token is "server" or "client") options = Options(token == "server" ? typeof(ServerVerb) : typeof(ClientVerb));
                if (token is "mod-query" or "dll-query") { query = true; options = Options(typeof(RegistryVerb)); }
            }
            result.Add(split < 0 ? token : key + "=" + token[(split + 1)..]);
        }
        return result;
    }

    private static Dictionary<string, Type> Options(Type verb) => verb.GetProperties()
        .Where(p => p.IsDefined(typeof(OptionAttribute))).ToDictionary(p => "--" + p.GetCustomAttribute<OptionAttribute>()!.LongName, p => p.PropertyType);

    // Getopt mode binds each option-shaped value literally. Put positionals first so
    // a sequence cannot consume a stray argument; only list options may repeat.
    public static IEnumerable<string> LibraryTokens(List<string> tokens, Dictionary<string, Type> options) {
        var singletons = new HashSet<string>();
        foreach (var token in tokens.OrderBy(t => t.StartsWith("--", StringComparison.Ordinal))) {
            if (!token.StartsWith("--", StringComparison.Ordinal)) { yield return token; continue; }
            var split = token.IndexOf('=');
            var key = split < 0 ? token : token[..split];
            if (token == "--help") { yield return token; continue; }
            if (!options.TryGetValue(key, out var type)) throw new ArgumentException("Unknown option for this command.");
            if (type != typeof(IEnumerable<string>) && !singletons.Add(key)) throw new ArgumentException($"Duplicate option: {key}.");
            yield return key;
            if (split < 0) continue;
            if (split == token.Length - 1) throw new ArgumentException($"Required argument missing for option: '{key}'.");
            yield return token[(split + 1)..];
        }
    }
}