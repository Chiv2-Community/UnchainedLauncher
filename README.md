# Chivalry 2 Unchained Launcher

Use the Windows launcher to play the original game, join community servers,
manage mods or host a server. For scripts and Linux/Proton, see the
[standalone CLI](UnchainedLauncher.CLI/README.md). The v1.0.2 Windows installer
doesn't include the CLI.

## Installation

1. Install Chivalry 2 through Steam or Epic Games and close the game.
2. Download **UnchainedLauncher.exe** from the [latest release](https://github.com/Chiv2-Community/UnchainedLauncher/releases/latest).
   Run it from Downloads. If the source is unexpected or security software
   reports a threat, stop and check with [support](#troubleshooting).
3. Select the installation you use and click **Continue**. If it is missing,
   choose **Scan for Installations** or **Browse for other installation...**
    and select `Chivalry2Launcher.exe` in the game folder. For a manually
    added Epic installation, change **Steam** to **Epic Games Store**.
4. Keep the latest stable version selected, click **Install** and check the
    result for each installation. Click **Finish** once all selections succeed.
5. Start Chivalry 2 through the same store. The launcher should open.

## Play or host

- **Home → Chivalry 2** starts the unmodified game for official servers.
- **Home → Chivalry 2 Unchained** starts the game with community servers and
  the mods you enabled in **Mod Manager**. The server browser is in the game.
- **Servers** configures a host. Choose a name and map, check **Advanced →
  Show in Server Browser**, then choose **Launch Headless Server**.
  See the [hosting guide](https://unchained.wiki/server-hosting/setup-guide/).

**Settings → Advanced Settings → CLI Arguments** contains game arguments for
this launcher session. For one host, use **Servers → Advanced → Additional CLI
Arguments**. These fields take game or plugin arguments such as
`--mod-map-batch 64`. Leave the existing store arguments intact and private.
The [CLI commands](UnchainedLauncher.CLI/README.md#launch) `client` and `server`
run in a terminal with a separate executable.

## Troubleshooting

- **Installer failed:** Read **Installation Log**, then use **Back** to retry
  the affected installation. Confirm the selected store and folder.
- **The game exits after a scan:** If the plugin says “Build info saved.
  Please restart the application,” launch again through the store.
- **Mod missing:** Check the enabled version in **Mod Manager** and launch
  **Chivalry 2 Unchained** again. Hosts also select any required **Server Mod
  Actors**. If you don't recognize files in a removal prompt, choose **Cancel**
  and back them up before continuing.
- **Need help:** Check **Help → Check for Updates** and **Help → Open Launcher
  Directory** for `unchained-launcher.log`. Include the store, launcher and
  plugin versions, steps and a redacted log excerpt on
  [Discord](https://discord.gg/chiv2unchained) or in a [bug report](https://github.com/Chiv2-Community/UnchainedLauncher/issues).
  Remove tokens, passwords, personal paths and authentication arguments.

See the [wiki](https://unchained.wiki/), [contributor guide](CONTRIBUTING.md)
and [license](LICENSE).
