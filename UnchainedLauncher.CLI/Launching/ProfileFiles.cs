using UnchainedLauncher.Core.Services.Mods;

namespace UnchainedLauncher.CLI.Launching;

internal static class ProfileFiles {
    extension(ProfileAssetPaths profile) {
        // Retain the old path so Core can migrate existing profile snapshots in place.
        public string PakInventory => Path.Combine(profile.Root, "cli_mod_manager.json");
        public string Logging => Path.Combine(profile.Root, "logging.yaml");
    }
}