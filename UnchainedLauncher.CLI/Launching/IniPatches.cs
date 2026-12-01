using StructuredINI;
using UnchainedLauncher.Core.INIModels;

namespace UnchainedLauncher.CLI.Launching;

internal static class IniPatches {
    internal static IEnumerable<KeyValuePair<string, string>> Array(string key, IEnumerable<string> values) =>
        new[] { KeyValuePair.Create("!" + key, "ClearArray") }
            .Concat(values.Select(value => KeyValuePair.Create("." + key, value)));

    internal static void Write(string directory, Dictionary<string, StructuredINIWriter> files) {
        IniPreparation.Apply(new(directory,
            files.Select(file => new IniFilePreparation(file.Key + ".ini", file.Value.ToDocument())).ToArray(),
            IsConfigRoot: false));
    }
}
