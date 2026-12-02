namespace UnchainedLauncher.CLI.Configuration;

internal static class IniArrayCommands {
    internal static IEnumerable<KeyValuePair<string, string>> Replace(string key, IEnumerable<string> values) =>
        new[] { KeyValuePair.Create("!" + key, "ClearArray") }
            .Concat(values.Select(value => KeyValuePair.Create("." + key, value)));
}