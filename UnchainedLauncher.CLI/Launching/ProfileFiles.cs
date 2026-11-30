using UnchainedLauncher.Core.Services.Mods;

namespace UnchainedLauncher.CLI.Launching;

internal static class ProfileFiles {
    extension(ProfileAssetPaths profile) {
        public string ModMetadata => Path.Combine(profile.Root, "cli_mod_manager.json");
        public string Logging => Path.Combine(profile.Root, "logging.yaml");
    }
}