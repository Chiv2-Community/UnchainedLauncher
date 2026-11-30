using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.Core.Services.Processes;

namespace UnchainedLauncher.CLI.Commands;

internal static class YamlLaunchSelector {
    internal const string Option = "config-path";
    private const string Selector = "--" + Option;

    // Only inspect the selector and process-local permission. YAML supersedes all other arguments.
    public static LauncherCommand? Load(string[] inputs) {
        var index = Array.FindIndex(inputs, IsSelector);
        if (index < 0) return null;
        if (inputs[0] is not ("client" or "server") || CouldBeValue(inputs, index))
            throw new ArgumentException("Place --config-path after the client or server command.");
        if (Array.FindIndex(inputs, index + 1, IsSelector) >= 0)
            throw new ArgumentException("Specify --config-path only once.");
        var path = inputs[index] == Selector ? inputs.ElementAtOrDefault(index + 1) : inputs[index][(Selector.Length + 1)..];
        if (string.IsNullOrWhiteSpace(path) || inputs[index] == Selector && path.StartsWith('-'))
            throw new ArgumentException("Expected a path for --config-path.");

        const string flag = UnsafeDllLoading.FlagName;
        var permission = Array.IndexOf(inputs, flag);
        if (permission != Array.LastIndexOf(inputs, flag) || inputs.Any(t => t.StartsWith(flag + "=", StringComparison.Ordinal) || t.StartsWith(flag + ":", StringComparison.Ordinal)))
            throw new ArgumentException("DLL loading permission requires one standalone flag.");
        var loaded = YamlConfiguration.Load(path, inputs[0] == "client");
        if (permission >= 0 && !CouldBeValue(inputs, permission)) {
            if (loaded is CliLaunchOptions single) single.Shared.EnableUnsafeDllLoading();
            if (loaded is ServerGroupOptions group)
                foreach (var server in group.Servers) server.Options.Shared.EnableUnsafeDllLoading();
        }
        return loaded;
    }

    private static bool IsSelector(string token) => token == Selector || token.StartsWith(Selector + "=", StringComparison.Ordinal);

    // An ignored bare option may need a value. Do not guess its arity.
    private static bool CouldBeValue(string[] inputs, int index) =>
        index > 1 && inputs[index - 1].StartsWith('-') && !inputs[index - 1].Contains('=') && inputs[index - 1] != UnsafeDllLoading.FlagName;
}