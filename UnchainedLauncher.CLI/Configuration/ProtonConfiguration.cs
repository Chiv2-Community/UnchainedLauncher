namespace UnchainedLauncher.CLI.Configuration;

public sealed record ProtonConfiguration(string? Path, string? CompatDataPath, string? SteamPath, string? HelperPath) {
    public ProtonConfiguration() : this(null, null, null, null) { }
}