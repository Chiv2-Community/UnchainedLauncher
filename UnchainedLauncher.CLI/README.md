# Launcher CLI

This project launches an Unchained Chivalry 2 **client or server**, without the WPF GUI.
On Windows, the shared game launcher creates the game suspended, injects DLLs,
then resumes its main thread. Failed injection terminates the suspended game.
On Linux, the native CLI invokes Proton with a bundled Windows launch helper.
Steam and Epic Games Store/Heroic installations are supported; Epic authentication
comes from the existing Heroic/Legendary login flow, not Steam.
The native Rust helper uses Windows suspended launch and injection APIs; the TUI stays in
the invoking Linux terminal. Only the game and helper run under Proton.
CLI servers also pass TOS-acceptance and first-load-completed INI overrides to
avoid interactive first-run screens. The CLI also initializes the game's saved profile.
Profile-local paks use the game's native `Saved_<suffix>/Paks` search directory.
It uses Core for mod installation, plugin updates, signature preparation,
process launching, DLL injection, and A2S queries.

Use `--help` for the command list. Append `--help` to a command or query operation:
`server --help`, `mod-query --help`, or `dll-query get --help`. Query operations are verbs,
not switches. Put query options after the operation and package ID. For multiple
registries, use one `--add-registry` followed by space-separated specifications.
Use `--version=--example` for an option-shaped tag. Supply each launch list option once, followed by its values:
`--mod org/mod-a:v1 org/mod-b:v2`. The same syntax applies to `--dll`, `--server-mod`, and `--add-registry`.

## Build and run

Install the .NET 10 SDK. From the repository root:

```powershell
dotnet build UnchainedLauncher.CLI -c Release
dotnet run --project UnchainedLauncher.CLI -c Release -- server --help
```

Launch on **Windows** with an existing Chivalry 2 installation:

```powershell
dotnet run --project UnchainedLauncher.CLI -c Release -- server `
  --chivalry2-path "C:\Games\Chivalry 2" `
  --platform Steam `
  --saved-dir-suffix MyServer `
  --name "My Unchained Server" `
  --starting-map FFA_Courtyard `
  --dll Chiv2-Community/UnchainedPlugin:v1.0.0-RC3 `
  --mod Chiv2-Community/Unchained-Mods:v0.1.0 `
        Chiv2-Community/Chiv2Turbo:v0.0.4 `
  --server-mod /Game/Mods/AgMods/Chiv2Turbo/Chiv2Turbo.Chiv2Turbo_C
```

The path is the installation root containing `TBL`, not the Win64 directory.
The example pins registered releases.
The server is headless by default (`-nullrhi -unattended -nosound`); use
`--headless false --no-desync-patch` to render it (the desync patch only supports
headless servers). The plugin is installed
or updated from the latest stable UnchainedPlugin release by default. Use
`--no-plugin-update` to disable DLL downloads, not version selection; all required
registered DLL versions must already be installed or cached. To retain a desired
registered plugin version, pin its exact tag with
`--dll Chiv2-Community/UnchainedPlugin:<tag>`.
`--allow-unstable-plugin` permits automatic prerelease selection.

For deployment without a .NET runtime:

```powershell
dotnet publish UnchainedLauncher.CLI -c Release -r win-x64 --self-contained true -o out-cli
.\out-cli\UnchainedLauncher.CLI.exe server --help
```

### Linux with Proton

Use x86-64 Linux and publish the native CLI with its Windows helper. The example
below is for **Steam**: keep Steam running and launch through Steam once to
initialize its prefix. Epic users use the same published bundle but follow
[Epic/Heroic setup](#epic-games-store-and-heroic-on-linux) instead; Steam is not a
prerequisite for that store.

Building on Linux also requires Rust, the `x86_64-pc-windows-msvc` target
(`rustup target add x86_64-pc-windows-msvc`), Clang/LLD, and `uv`.
The build invokes `uvx cargo-xwin` to cross-compile the helper; its first run
downloads the Windows SDK/CRT. The helper links the CRT statically and has no
.NET runtime dependency. Published binaries do not require these build tools.

```bash
dotnet publish UnchainedLauncher.CLI -c Release -r linux-x64 --self-contained true -o out-cli-linux
./out-cli-linux/UnchainedLauncher.CLI server \
  --chivalry2-path "$HOME/.local/share/Steam/steamapps/common/Chivalry 2" \
  --platform Steam \
  --saved-dir-suffix MyServer \
  --name 'My Unchained Server' \
  --starting-map FFA_Courtyard
```

Linux publication produces one executable, including the Linux .NET runtime and
native Windows helper; .NET extracts its contents automatically at startup. Updated
bundles extract into their own content-specific directories. Ordinary Linux builds
copy the helper beside the CLI. Do not run the Windows CLI under Proton. Press `Q`
or Ctrl+C in the native terminal to stop a server. Client launches leave the game
running independently.

Discovery uses Steam's `libraryfolders.vdf` and game app manifest to locate the
game library and its `steamapps/compatdata/1824220` directory. Tool selection
honors `STEAM_COMPAT_TOOL_PATHS` or Steam's configured compatibility-tool name.
Ambiguous or unknown tools require an explicit `--proton-path`; the CLI does not
silently pick a different installed Proton version.

Overrides for nonstandard installations:

- `--proton-path`: Proton executable or its containing directory.
- `--compat-data-path`: compatibility-data directory **containing `pfx`**, not
  `pfx` itself. Also honors `STEAM_COMPAT_DATA_PATH` and standard `WINEPREFIX`
  pointing to a Proton `pfx` directory.
- `--steam-path`: Steam client directory, also read from
  `STEAM_COMPAT_CLIENT_INSTALL_PATH`. Standard and Flatpak Steam locations are searched.
- `--proton-helper`: helper executable for development; published builds locate
  their bundled helper automatically.

The same settings are available under root-level `proton` in YAML:

```yaml
proton:
  path: /path/to/Proton/proton
  compat-data-path: /path/to/steamapps/compatdata/1824220
  steam-path: /path/to/Steam
```

YAML paths resolve relative to the configuration file. Wine's known-folder API
provides `LocalAppData`; `winepath` translates paths between the native host and
the selected prefix. The CLI never assumes a Windows username or constructs
`drive_c/users/steamuser` paths. Profile paks, plugins, INI files, and caches use
the same `Saved_<suffix>` layout as Windows inside that prefix.

On Linux, selected DLLs are injected directly from content-addressed cache paths
outside `Plugins`; inventories remain per-profile. Switching versions or
deselecting a DLL does not delete old installed files or cache objects. Only the
selected descriptors are injected (unless unsafe loading is explicitly enabled).
Windows retains managed installation and handle-protected archival.

DLLs are registry-validated natively, then hash/size-checked again and held open
by the helper before injection. Per-launch IPC is private and never puts game
credentials on the helper's command line. The native monitor uses the game's
Unix PID for resource metrics and the helper for exit status. Cancellation stops
only the owned game, never the prefix-wide wineserver. If a server's CLI dies
unexpectedly, the helper stops its game after the heartbeat expires.

For Linux Epic/Heroic launches, see below. macOS game launching is unsupported.
Registry queries remain portable and do not require Proton.

### Epic Games Store and Heroic on Linux

Both `server` and `client` accept `--platform EGS` (`EpicGamesStore` is equivalent).
Use the Heroic-installed game directory for `--chivalry2-path`; the CLI does not
download the game, sign in to Epic, or select a Heroic account.

1. Install and launch the game through Heroic once using a **Proton** runner.
   This initializes its compatibility-data directory containing `pfx/system.reg`.
   Wine-only/Wine-GE prefixes are not supported by the CLI's Proton backend.
2. Sign in through Heroic/Legendary. Native Heroic/Legendary requires a compatible
   `legendary` command on `PATH`; matching Flatpak Heroic installations use their
   bundled Legendary through `flatpak`, without a native Legendary installation.
3. Launch the native CLI with `--platform EGS`. When the installed game path
   matches Heroic's `Peppermint` entry, the CLI reuses its selected Proton executable
   and prefix. Discovery reads native `$XDG_CONFIG_HOME/heroic` (default
   `~/.config/heroic`) and Flatpak
   `~/.var/app/com.heroicgameslauncher.hgl/config/heroic` settings.

For custom locations, stale Heroic settings, or a separate initialized server
prefix, override both `--proton-path` and `--compat-data-path`. The latter is the
directory **containing `pfx`**, not `pfx` itself. `WINEPREFIX` pointing at that
`pfx` also works. Explicit flags and Proton environment overrides take precedence
over Heroic settings. Do not substitute an uninitialized directory or a different
runner into an active prefix.

Steam installation, Steam login, and Steam game manifests are **not required for
EGS**. The CLI does not assign Chivalry 2's Steam app ID to Epic launches or choose
Epic's runner from Steam's game settings. An explicitly selected Proton build may
still require its normal host/runtime dependencies. Both stores use the same
plugin injection, stdio capture, and `--no-spawn-console`
paths.

On each Linux EGS launch, the CLI automatically obtains fresh launch arguments
noninteractively from Legendary using the matching Heroic login directory, or
Legendary's default login when no Heroic installation matches. Authentication is
cancellable and times out after 60 seconds. `LEGENDARY_CONFIG_PATH` overrides the
login directory; use the account associated with the installed game.

Explicit `AUTH_*` game arguments (after `--`, or in YAML `game-args`) bypass
automatic authentication. Native Windows EGS launches still require fresh arguments
from an external Epic launch flow. Missing or expired credentials can leave the
game at Frontend without a working server.

The CLI does not store credentials or add an Epic login client. Do not save launch
tokens in YAML, shell history, screenshots, or shared logs; game arguments can
still be visible to local process inspection.

### Captured server output

Server launches capture stdout and stderr and pass the plugin's `--attach-stdio`
argument automatically. The launcher creates `<saveddir>/unchained/logging.yaml`
if missing and passes its path through `--log4rs-yaml`. It selects native log4rs
JSON on stdout and retains normal text file logs and filters. Existing YAML is
preserved; edit it to customize logging, or pass an explicit `--log4rs-yaml` game
argument to use another file. Proton receives the Windows-mapped path.
`--no-spawn-console` independently
suppresses its console window. Captured stdin is EOF, not the TUI's keyboard.

Windows supplies ordinary redirected stdio with an explicit handle inheritance
list. Linux passes redirected handles through the bundled Windows helper using Proton
`runinprefix`, avoiding the Steam.exe wrapper that discards inherited streams.

The helper is supplied by UnchainedLauncher, not Proton. Its request/heartbeat
protocol is private and version-coupled to the CLI; deploy the matching bundle.
For JSON output and integration details, see the plugin's
[structured logging guide](https://github.com/Chiv2-Community/UnchainedPlugin/blob/feature/console-forwarding/docs/logging.md#structured-logging).

Press **L** to switch between the dashboard and full console, **Page Up/Page Down**
to scroll, and **End** to resume following new output. Each server has its own
512-line history; the dashboard also shows a short preview. Plain/no-TUI mode
prints received lines. Native log4rs JSON records are displayed as timestamp,
level, module (or target), and message. Other output, including non-JSON startup
diagnostics and malformed records, remains plain text.

Retained history and displayed lines are bounded; terminal controls are neutralized.
Output includes game and other DLL output, not just plugin logs. Slow readers can
block writers. Configure a log4rs JSON file appender for a separate machine-readable
log with all structured attributes. File appenders remain independent. Interactive
console commands are not supported.

UE logging switches are not added. Chivalry 2's shipping build does not provide
UE log output.

## Mod registry queries

Query metadata without installing mods, changing the game profile, or launching
the game. These commands work on Linux as well as Windows and require no game
installation or platform selection:

```text
UnchainedLauncher.CLI mod-query list
UnchainedLauncher.CLI mod-query get Chiv2-Community/Unchained-Mods
UnchainedLauncher.CLI mod-query get organization/mod-id --version v1.2.3
UnchainedLauncher.CLI mod-query versions organization/mod-id
UnchainedLauncher.CLI mod-query list --add-registry local:./registry
UnchainedLauncher.CLI mod-query get organization/mod-id --config-path ./registry-query.yaml
```

The official registry is always included. Use `--add-registry SPEC [SPEC ...]` to include
GitHub, local, or Core JSON-config registries, using the same formats as launch
commands. For queries, `--config-path` reads root `mod-setup.registries` from a
query or client YAML file and cannot be combined with `--add-registry`. It does not
select or merge the per-server registries in server YAML. YAML-relative paths resolve
relative to that file. Only registry configuration is used: installation,
platform, client/server settings, mod selections, and plugin policies are not
required or applied. Query operands and `--version` remain command-line inputs.

`list` displays mod ID (`organization/id`), name, and latest version. `get`
defaults to Core's latest stable semantic version; if none is stable it shows
the newest release by date. `--version` selects an exact release tag, including
prereleases. `versions` lists all tags, release dates, and stable/prerelease status.

Details include release-specific description/authors, repository/homepage,
release date/notes, pak filename, SHA-512 hash, size in bytes, declared dependency
ranges, map count/names/paths/modes, blueprints, and other manifest asset counts.
Local size is read from the filesystem; GitHub size uses an HTTP HEAD request,
never a pak download. An inaccessible pak or missing length is reported as
`unknown`, not zero. Declared dependencies are displayed, not installed or resolved.

Exit status is 0 for success, 2 for invalid arguments/configuration, and 1 for
registry/runtime errors or a missing mod/version. A failed registry during
`list` leaves the available rows visible but reports errors and exits 1 rather
than presenting a partial catalog as complete. Game arguments after `--` are
not accepted by `mod-query`. Use `mod-query <subcommand> --help` for details.

Each saved profile has its own paks, plugins, ownership and exclusive lease.
Paks use the game's native `Saved_<suffix>/Paks` directory; suffix normalization
matches the game. Shared SHA-512 pak and SHA-256 DLL caches verify bytes and
publish immutable objects. Hard links are preferred; copy fallback is supported.
Unknown destination files are preserved.

The base game and other profiles remain untouched. Registered DLL selections
are validated before injection; native code still executes in the game.
The hidden unsafe DLL-loading permission must be explicitly passed as a
value-less launcher flag, never through forwarded game arguments.

### Pak recovery

Pending ambiguous pak publications from an interrupted ownership checkpoint
prompt for **Keep / Remove / Cancel** before launch. Ordinary unmanaged profile
files remain preserved; the CLI does not offer generic unmanaged-file adoption.
The dialogue lists pending filenames relative to the command-selected profile's
Paks directory, with known release details.

- **Keep** retains unrecognized files and authorizes adoption of recognized
  releases as managed files. Those files can subsequently be replaced or removed
  to match the command's requested mods; Keep does not add `--mod` selections.
- **Remove** authorizes deleting the listed paks and their matching `.sig` files.
- **Cancel** or end of input stops preparation without authorizing recovery.
  Invalid input prompts again; there is no default.

Recovery requires interactive stdin, stdout and stderr. Redirected or unattended
launches cancel rather than accept piped answers. Rerun the same launch command
in a terminal, with the same `--saved-dir-suffix` if supplied, and choose explicitly.
Normal update and bad-hash refresh policies are unchanged.

## DLL registry queries

```text
UnchainedLauncher.CLI dll-query list
UnchainedLauncher.CLI dll-query get Chiv2-Community/UnchainedPlugin
UnchainedLauncher.CLI dll-query get Chiv2-Community/UnchainedPlugin --version v1.0.0-RC2
UnchainedLauncher.CLI dll-query versions Chiv2-Community/UnchainedPlugin
UnchainedLauncher.CLI dll-query list --config-path ./server.yaml
```

DLL queries share the mod-query command definitions, configured registry object,
and `--add-registry`/`--config-path` behavior. They use the existing
[zero-infra plugin schema](https://github.com/Chiv2-Community/zero-infra-mod-registry/blob/prepare-v1/schemas/plugin.schema.json)
and live C2ModRegistry `dll_db`: `plugin_list_index.txt` and
`packages/<organization>/<id>.json`. Local registries use
`<local-directory>/dll_db/packages/...`. Pak-only registries without a DLL
database contribute no DLL packages.

Details show release-specific name/description/authors, execution target
(`client`, `server`, or `shared`), filename, **SHA-256** hash, recorded size,
download URL, plugin dependencies separately from pak mod dependencies, and
release notes. Versions include prereleases; defaults choose latest stable,
falling back to the newest dated release when no stable exists. Queries do not
download, install, or execute DLLs. Recorded hashes/sizes are registry metadata,
not a claim that an installed file has been verified.

## YAML configuration

CLI options and command-specific help are defined with System.CommandLine.
Use `server --help` or `client --help` to list the options for that command.
CLI input and typed YAML configurations share the same models and validation.
Client and server launch requests compose `SharedLaunchOptions` for installation,
platform, profile, registry/mod selection, plugin-update policy, and common game
arguments. Server-only settings are carried only by `ServerOptions`; there is no
client/server mode flag on a launch request. Platforms use Core's `InstallationType`;
`EGS` remains an alias for `EpicGamesStore` in both CLI and YAML input.

Use a configuration file instead of individual arguments:

```powershell
.\out-cli\UnchainedLauncher.CLI.exe server --config-path "C:\Configs\server.yaml"
.\out-cli\UnchainedLauncher.CLI.exe client --config-path "C:\Configs\client.yaml"
# From the repository root:
dotnet run --project UnchainedLauncher.CLI -- server --config-path "C:\Configs\server.yaml"
```

`--config-path` (or `--config-path=...`) replaces **all other launcher and game
arguments except the required `client`/`server` subcommand**. There are no CLI
overrides or merging. This includes `--help`: use `server --help` or `client --help`
without the selector to inspect usage without loading the file. Place the selector directly
after the subcommand to avoid ambiguity with values of ignored options. A `--config-path`
token after the game-argument separator `--` is just a game argument, not a
configuration selector. Relative installation and local/config registry paths
in YAML are resolved relative to the YAML file, not the caller's working directory.

Launcher response-file expansion (`@file`) is deliberately disabled: `@`-prefixed
option values are literal strings, and bare `@file` launcher arguments are rejected
like other unexpected positional arguments. This prevents file reads from ignored
CLI values when YAML is authoritative and keeps one library parse per invocation.
Put reusable launcher settings in YAML instead. Arguments after `--`, including
`@file`, are forwarded unchanged to the game (or ignored when YAML is selected).

`chiv2-path` and `platform` (`Steam` or `EGS`) are required. See the complete
[server example](examples/server.yaml) and [client example](examples/client.yaml).

### Including YAML files

Use `!load` to substitute another file's YAML at any active configuration node:

```yaml
servers:
  my-server: !load ./servers/my-server.yaml
```

```yaml
# servers/my-server.yaml
ini:
  Engine: !load ../ini/engine.yaml
```

- Each file contains one YAML document; included content must match the target schema.
- Nested `!load` paths resolve relative to the file containing the reference.
- Includes substitute content; they do not introduce another merge layer.
- Only local files are supported; cycles and excessive expansion are rejected.
- YAML anchors are local to each file; `!load` itself cannot declare an anchor.
- Inactive client/server sections are skipped without reading their includes.
- INI, installation, Proton, and local/config registry paths resolve against their containing file.

### Configuration example

```yaml
chiv2-path: 'C:\Games\Chivalry 2'
platform: Steam
global-settings:
  registries: [] # Official registry remains enabled.
  mods: []       # organization/mod-id:exact-release-tag
  plugins: []    # dll_db coordinates: organization/id:version
servers:
  server:
    saved-dir-suffix: MyServer
    name: My Server
    description: My server description
    game-port: 7777
    ping-port: 3075
    query-port: 7071
    rcon-port: 9001
    starting-map: FFA_Courtyard
    mod-actors: [] # Explicit blueprint class paths to activate.
    desync-patch: true
    use-backend-banlist: true
```

Separate mode-specific schemas:
- The **subcommand**, not the document's contents, always determines mode.
- `server --config-path ...` requires a nonempty `servers` mapping of named server settings and completely ignores `client`. The singular `server` key is rejected.
- `client --config-path ...` reads the `client` mapping and completely ignores server settings,
  including actors, Discord, and server-only arguments; ignored blocks are not schema-validated.
- A missing `client` block uses client defaults. Server launches require explicit named entries, even when all settings come from `global-settings`. `client` is a mapping, not a boolean mode switch.
- Client launches omit `-server`, headless flags, and server-specific options,
  do not create a server dashboard, and return after launching without stopping the game.

Common root options are `server-browser-backend`, `update-plugin` (default true),
`allow-unstable-plugin` (default false), and `game-args` (list of strings).
The root `no-tui` option (default false) is server-only.
`servers.<name>.game-args` or `client.game-args` is appended to the
common list only for the matching command. The client schema currently supports
`game-args`; client installation, platform, plugin, mod, and saved-profile options remain at the root.
Server packages belong under `global-settings` or individual servers as `mods`,
`plugins`, and `registries`, never directly at the root. `saved-dir-suffix` belongs
to each server and defaults to its key. Ordinary non-YAML CLI server launches still default to `UnchainedCLI`.

Each `servers` entry supports name, description/MOTD, password, `starting-map`, local IP,
all four ports, `headless`, `register`, `mod-actors`, `desync-patch`,
`use-backend-banlist`, and `censor-mode` (`none`, `standard`, `sex`, `zealous`).
Desync patch and backend banlist **default to true in server mode**; set their
YAML values to false, or pass `--no-desync-patch` / `--no-backend-banlist`, to disable.
Rendered servers require `headless: false` **and** `desync-patch: false` in YAML,
or `--headless false --no-desync-patch` on the command line. Incompatible settings
are rejected before launch preparation; neither default is silently changed.
Local IPv4 is automatically detected from active non-loopback/non-tunnel interfaces,
preferring one with a default gateway; it falls back to another usable IPv4 or loopback.
Set `local-ip` only to override this choice (for example, with a VPN or multiple adapters).
Time/score/ticket limits, player bot count, and warmup are **INI settings**, not
dedicated launcher flags; configure them in the selected saved profile or `servers.<name>.ini`.
Use `starting-map` / `--starting-map`; the former `map` / `--map` names are rejected.
Before a server launch, the CLI initializes the selected profile's `Game.ini` with
`bSavedHasAgreedToTOS=True` and `FirstLoadCompleted=True`, matching the GUI's startup
defaults so first-run screens do not block unattended startup. Other existing INI
settings are preserved. Client launches do not initialize or rewrite INI files.
Chivalry removes hyphens from the suffix in its `Saved_<suffix>` directory;
the CLI initializes that directory. Plugin log paths retain the original suffix.

### Layered settings and match presets

```yaml
global-settings:
  mod-actors: [/Game/Mods/AgMods/Common.Common_C]
  ini:
    Engine:
      /Game/Mods/AgMods/Example.Example_C:
        RoundLimit: 10
  map-settings:
    'FFA_~':
      ini:
        Engine:
          /Game/Mods/AgMods/Example.Example_C:
            RoundLimit: 8
  match-presets:
    courtyard:
      name: Courtyard FFA
      map: FFA_Courtyard
      mod-actors: [/Game/Mods/AgMods/Example.Example_C]
servers:
  server:
    map-rotation:
      - courtyard
      - preset: courtyard
        name: Courtyard reprise
        ini:
          Engine:
            /Game/Mods/AgMods/Example.Example_C:
              RoundLimit: 5
      - {map: FFA_Wardenglade}
```

- `global-settings` and each server accept always-on `ini`, `mod-actors`, `mods`, and `plugins`.
- Both scopes also accept ordered `map-settings` and named `match-presets`.
- A server rule replaces the complete same-named global rule, case-insensitively.
- Preset keys may be patterns such as `'duel-~'`. All matches apply from least to most specific; a server definition replaces the complete global definition with the identical key.
- Rotation entries are preset strings or mappings with optional `preset`, `map`, `name`, and setting overrides.
- Each rotation entry must resolve to one concrete map after matching presets and inline overrides; unresolved maps fail before generation with the slot number and preset reference.
- Rule keys support an exact name or one trailing `~` for a prefix match, including an empty suffix. `?`, middle/multiple `~`, and `*` are rejected. Quote a lone `'~'` so YAML does not treat it as null.
- Map rules match the final map's leaf identifier; preset rules match concrete profile references. Both use case-insensitive names, matching the plugin. Rotation entries do not expand wildcards.
- The last matching preset that sets `map` supplies the map, unless the inline entry overrides it. Map rules then match that final map.
- Precedence, low to high: global always-on → server always-on → matching map rules → matching presets → inline entry. The plugin merges each group broadest prefix first, exact name last. Specificity takes precedence over scope; a global exact rule beats a server-wide wildcard.
- INI merges category/section/key case-insensitively; later arrays replace earlier arrays.
- Actor metadata combines in order without duplicates; no layer can remove an always-on actor. The native-hierarchy plugin treats per-slot `mod-actors` as metadata, not spawn instructions; only always-on actors are passed as launch arguments.
- Mod and plugin packages combine across always-on settings and used rotation slots; conflicting versions are rejected before installation.
- Unused presets and unmatched rules do not install packages; DLLs are staged before launch, not hot-loaded on travel.
- Missing names derive from the preset key or the map's name: `foo-bar` → `Foo bar`, `ffa-courtyard` → `FFA Courtyard`.
- Explicit names preserve capitalization; names must be nonblank, without surrounding whitespace or control characters.
- Names must be unique per server rotation, case-insensitively; repeated presets are allowed with distinct inline names.
- The first entry is the default start; `starting-map` selects the first matching map, case-insensitively.
- Without explicit `starting-map`, reuse the existing profile's `Game.ini` `MapListIndex`; a missing index or Core's unset value `-1` uses the first entry.
- Invalid or out-of-range saved indices require an explicit `starting-map` before launch.
- Rotation INI uses StructuredINI's array replacement operations: `!MapList=ClearArray`, then `+MapList=...` for first occurrences and `.MapList=...` for duplicates.
- Map names accept short identifiers or package paths without travel options.
- Always-on settings without a rotation preserve the saved profile's rotation; wildcard map rules require an explicit `map-rotation`.
- `MapList` and `MapListIndex` are launcher-owned; do not set them in layered INI.
- Every map-dependent field needs an explicit always-on INI baseline for restoration on later maps.
- Arrays changed per map need an always-on replacement baseline (an unprefixed YAML array or imported `!Key=ClearArray`). Conditional files contain only their own commands; the plugin applies them over the baseline through UE's native merge.
- Standalone `Config/WindowsNoEditor/*.ini` files never contain array operators: serialization resolves commands and writes repeated plain keys, preserving order and duplicates; empty arrays omit the key. Native `maps/`, `profiles/`, and `indices/` files retain operators. StructuredINI serialization requires an explicit `isConfigRoot` boolean.
- Layered settings reject raw command-line INI overrides; imported INI files retain their literal values.
- Requires the companion plugin's native configuration hierarchy support (`map-config-hierarchy`); no `map_profiles` build feature is needed.
- The plugin merges private copies of loaded native INI through Unreal's dynamic-layer API and reimports config class defaults before destination GameMode creation. Persistent objects and startup-only systems may still need explicit game support or restart.
- The launcher preserves native layers under `<saveddir>/unchained/map-config/<hash>/ini-overrides/`: `map-settings` becomes `maps/<rule>/`, preset INI becomes `profiles/<rule>/`, and inline rotation INI becomes `indices/<zero-based-slot>/`. Always-on INI stays in the saved profile baseline. No conditional file contains copies of lower layers.
- Rule/reference folder names must be portable ASCII letters, digits, `_`, `-`, or `.`, at most 128 characters, without reserved device names or trailing dots. Rule folders may additionally have a trailing `~`.
- The plugin requires unique profile references. The first use retains its preset name; later uses receive a suffix such as `.slot-1` and a copy of only the exact preset's INI. Prefix-wildcard files remain shared; generated aliases cannot add wildcard matches. If no safe alias exists, use distinct preset references.
- Slots without a preset use `inline-<slot>` references. Profile wildcard rules, including `profiles/~/`, also match those references; wildcard preset `map` metadata does not override an explicit inline map.
- Generated `<saveddir>/unchained/map-config/<hash>/unchained.yaml` sits beside `ini-overrides/` at the passed `--unchained-profile-location` root. It selects preset layers by slot and keeps concrete maps as display metadata; the native game rotation still controls travel:

  ```yaml
  match-rotation:
    - profile: courtyard
      name: Courtyard FFA
      map: FFA_Courtyard
      mod-actors: [/Game/Mods/AgMods/Common.Common_C, /Game/Mods/AgMods/Example.Example_C]
    - profile: courtyard.slot-1
      name: Courtyard reprise
      map: FFA_Courtyard
      mod-actors: [/Game/Mods/AgMods/Common.Common_C, /Game/Mods/AgMods/Example.Example_C]
    - profile: inline-2
      name: FFA Wardenglade
      map: FFA_Wardenglade
      mod-actors: [/Game/Mods/AgMods/Common.Common_C]
  ```

- Native index folders are named `indices/`, not `map-indices/`; the generated root is translated for Proton.
- At startup or unmatched manual travel, the current plugin can select only map layers when no accepted rotation slot is available. Do not assume profile/index settings have applied without checking live values.
- Content changes select a new generation; old generations remain and must not be edited.
- Do not supply a manual `unchained-profile-location` argument with generated profiles.

#### Migration

- Move server `mod-setup.mods` to `mods`, `mod-setup.dlls` to `plugins`, and `mod-setup.registries` to `registries`.
- Put shared selections under `global-settings`; leave server-specific additions under each server.
- Move root `map-profiles` to `global-settings.match-presets`, rename `map-name` to `map`, and use `preset` for dictionary references.
- Move a singular `server` block under `servers` with an explicit key. Unmixed legacy settings inside named entries remain supported; mixing legacy `mod-setup`/`map-profiles` with layered settings is rejected.
- Client and registry-query schemas are unchanged; queries still read root `mod-setup.registries`, not server `global-settings`.

### INI overrides

Every settings block accepts `ini`. Inline mappings use the shape
`file category -> section -> field -> value`:

```yaml
servers:
  server:
    ini:
      Game:
        /Script/TBL.TBLGameMode:
          BotBackfillEnabled: true
          ClassLimits:
            - Class: Poleman
              ClassLimitPercent: 10
            - Class: Archer
              ClassLimitPercent: 0
          SomeUnknownOption: example
          MapValue: 0
          Labels: [one, two]
```

- Known fields infer their type from Core's INI models. They also accept
  `{value: ...}` or `{type: Boolean, value: true}`. An explicit known-field type
  must match its definition, unless it is `raw`.
- Unknown fields infer strings, booleans, integers, and finite numbers from YAML: `MapValue: 0` is equivalent to `MapValue: {type: Int, value: 0}`. Explicit wrappers remain supported, including `{value: ...}`.
- Lists infer an array type. Numeric lists can mix integer and fractional values; `[]` clears without needing an element type. Other mixed lists require an explicit conversion type. Nulls and nested INI arrays are rejected; unknown record mappings require an explicit record type.
- Quote numeric/boolean-looking strings to preserve them as strings, e.g. `'001'` and `'true'`. Use an explicit type for unknown enums or records, or to request a particular numeric representation.
- Types are case-insensitive: `String`, `Boolean` (`Bool`), `Int32` (`Int`),
  `Single` (`Float`), `Double`, `Decimal`, `CharacterClass`, `ClassLimit`,
  `AutoBalance`, and `CallbackList`. Append `[]` for an array, for example
  `{type: 'String[]', value: [one, two]}`. Quote array type names in YAML flow mappings.
- Records accept named members or positional lists in constructor order:
  `ClassLimit` uses `[Class, ClassLimitPercent]`; `AutoBalance` uses
  `[MinNumPlayers, MaxNumPlayers, AllowedNumPlayersDifference]`.
  `CallbackList` accepts a list of strings. Numbers use invariant decimal notation;
  enum values must be named members. Values are not rescaled (10 stays 10).
- Typed values patch only selected keys in the server's saved-profile INI files.
  Arrays replace that field's existing entries; `[]` explicitly clears it.
  Other keys and sections are preserved. These changes persist after the server exits;
  omitting a field on a later launch does not undo it.
- Use `map-rotation`, not an INI `MapList` override, to configure maps.
- Legacy, non-layered `raw` requires a string and bypasses type parsing and validation. Its exact value
  is escaped for transport in one `-ini:` argument, not written to the profile.
  It cannot override an array: Unreal's command-line INI overrides do not support arrays.
- File categories have no path or `.ini` extension (`Game`, `Engine`, etc.).
  All overrides are validated before preparation. Explicit INI `ServerName` and
  startup-screen fields take precedence over the launcher's generated defaults.
  Forwarded `game-args` remain explicit user arguments; avoid conflicting INI overrides there.

INI can also reference files, with paths relative to their containing YAML file:

```yaml
global-settings:
  ini: ./ini-defaults # Reads immediate *.ini files in this directory.
servers:
  server:
    ini:
      Engine: ./overrides/Engine.ini
      Game: !load ./game-settings.yaml # YAML mapping, not an INI file.
```

- Category mappings may mix file references and inline section mappings.
- Imported files preserve repeated keys and comments; unchanged conditional layers retain imported bytes and Unreal array directives.
- All INI parsing and serialization use StructuredINI. Unprefixed YAML arrays begin with `!Key=ClearArray` to replace inherited values, then use `+Key=` for first occurrences and `.Key=` for duplicates. Empty arrays emit only the clear operation. Imported array operations, including `-Key=` removals, remain unchanged.
- Files receiving overrides are merged into generated INI, not linked back to the source.
- Conditional-layer files may link immutable cached snapshots; writable root INIs are atomically replaced with independent copies.
- Serialized INIs have no leading blank lines and exactly one blank line between sections.
- Source files are never rewritten; changing a referenced file selects a new generation on the next configuration load.

**Explicit array operations**

Quote prefixed INI field names to apply operations instead of replacing an array:

```yaml
global-settings:
  ini:
    Engine:
      Demo:
        Names: {type: 'String[]', value: [A, B]}
servers:
  server:
    ini:
      Engine:
        Demo:
          '-Names': {type: 'String[]', value: [A]}
          '+Names': {type: 'String[]', value: [C]}
          '.Names': {type: 'String[]', value: [C]}
```

- The result is `[B, C, C]`: `+` adds uniquely, `.` allows duplicates, and each `-` removes one exact matching occurrence. A missing removal target is harmless.
- Operations apply in YAML declaration order and configuration-layer order. Use lists for multiple values under the same operator; do not repeat YAML mapping keys.
- `'!Names': {type: 'String[]', value: []}` explicitly clears the array. A nonempty clear list is rejected.
- Unprefixed arrays still replace the full list. Explicit `+`, `-`, and `.` do not insert an implicit clear; without a configured baseline, they operate on Unreal's inherited values.
- Known array fields infer their type after stripping the operator, e.g. `'-ClassLimits': [{Class: Archer, ClassLimitPercent: 0.25}]`. Unknown primitive arrays infer from YAML too: `'-Names': [A]` and `'+Counts': [1, 2]`. Explicit array types remain available for structured values or conversions.
- Handwritten INI uses the same operators (`-Names=A`, `+Names=C`, `.Names=C`); imported delta-only fields combine with earlier configuration layers rather than replacing them.
- Generation replaces the commands for each configured field in the output file. Existing output INI is not an additional input layer; reference a handwritten INI file explicitly when its values should participate in merging. This prevents operations accumulating on relaunch.
- Operators apply only to INI arrays, not `mod-actors`, mods, or plugins. Raw command-line overrides cannot use array operators.

Discord configuration is nested under the server:

```yaml
servers:
  server:
    discord:
      bot-token: 'your-bot-token'
      general-channel-id: '123456789012345678'
      # Optional: admin-channel-id, dashboard-channel-id, event-log-channel-id,
      #           admin-role-id, mention-admins (default true).
```

Discord requires a token and at least one channel. Keep tokens/passwords private
and restrict access to configuration files; do not commit real credentials.
YAML syntax errors report a location without quoting the configuration contents.
Unknown keys, duplicate keys, invalid types, ports, modes, or coordinates fail
before preparing or launching the game. Lists accept any number of entries.

### Multiple servers

Use the required `servers` dictionary for one or more named servers:

```yaml
chiv2-path: 'C:\Games\Chivalry 2'
platform: Steam
servers:
  courtyard:
    name: Courtyard FFA
    starting-map: FFA_Courtyard
    game-port: 7777
    ping-port: 3075
    query-port: 7071
    rcon-port: 9001
  arena:
    name: Arena FFA
    starting-map: FFA_Courtyard
    game-port: 7778
    ping-port: 3076
    query-port: 7072
    rcon-port: 9002
```

Run `UnchainedLauncher.CLI.exe server --config-path servers.yaml`.
See [the multi-server example](examples/servers.yaml). A dictionary with one entry launches one server; ordinary CLI launch arguments also still launch one server.

- Keys are tab IDs: unique, case-insensitive letters, digits, underscores, and hyphens.
- Each entry accepts server settings, including its own `mod-setup`,
  `ini`, actors, arguments, password, and Discord settings. Installation, platform,
  plugin-update policy, and common arguments remain shared at the root.
  Registries and pak/DLL selections are independent; verified bytes share the cache.
- Profiles default to the server key (`courtyard`, `arena`). Set `saved-dir-suffix` inside an
  entry to override it. Profile names must be distinct, ignoring case and hyphens.
- Active paks live under `%LOCALAPPDATA%/Chivalry 2/Saved_<suffix>/Paks`;
  DLLs remain under `%LOCALAPPDATA%/Chivalry 2/Saved_<suffix>/unchained/plugins`.
  Hyphens are removed from the saved suffix, matching the game. This also applies to
  clients; the default client suffix is `unchained`. A per-profile lock prevents concurrent
  CLI processes from using the same profile. Plugin injection never scans another
  instance's directory, including with the unsafe flag.
- The game discovers profile paks without an additional plugin argument.
  Managed filenames use `<mod>_<order>_P.pak`, using Unreal's native patch priority
  instead of alphabetical prefixes. Orders start at zero in dependency order;
  higher numbers override lower numbers, so dependents override their dependencies
  and all managed mods override vanilla assets. Collision counters stay before
  the order suffix, for example `SomeMod (1)_2_P.pak`.
  Signatures use the installation's base
  signature as a read-only template; no base pak is copied or modified.
- Relaunch with the desired `--mod` selections to install them into `Paks`.
  Old files under `unchained/paks` are not migrated or deleted automatically.
- Profile-local discovery does not suppress game-wide paks
  already present in `TBL/Content/Paks`. Existing global mods may still affect all
  instances. The launcher does not move or delete them during instance setup.
- Shared caches live under `%LOCALAPPDATA%/Chivalry 2/unchained/cache/{paks,dlls}`.
  Pak objects are keyed by SHA-512 and downloaded once under a per-object lock.
  Profiles use hard links when supported, or copies from cache across volumes or
  unsupported filesystems. Cache objects and linked paks must not be edited in place.
  Signatures stay profile-local. Windows may prevent removal or reordering of a
  linked pak while another process holds that file open; stop affected servers first.
- Assign all four ports to each server. Every port must be distinct across the
  entire group, even when local IPs differ. Defaults are not automatically offset.
- All entries are validated before launch. Startup is sequential because Core
  preparation changes the installation and working directory. A startup failure
  stops previously launched servers; it does not leave a partial group running.
- After startup, one server exiting does not stop the others. Its tab retains the
  exit code and last metrics. Once all exit, the CLI returns the first nonzero exit
  code in dictionary order, or zero if all succeeded. Q/Ctrl+C stops the entire group.

The singular `server` key is not supported for YAML server launches. The client command
and registry queries still ignore inactive server settings without validating their schema.

The `client` command also accepts individual common arguments, for example:

```text
UnchainedLauncher.CLI.exe client --chivalry2-path "C:\Games\Chivalry 2" --platform Steam
```

## Registries and mods

The official `github:Chiv2-Community/C2ModRegistry` registry is always included.
Pass additional registries together after one `--add-registry`:

```text
--add-registry github:owner/repository "local:C:\ModRegistry" "config:C:\Configs\registries.json"
```

- `github:` reads the repository's `main/package_db` layout, just like the GUI.
- `local:` points to an existing Core local registry, not a directory of arbitrary paks.
- `config:` reads Core's tagged registry configuration, supporting nested aggregates.
  Relative local paths inside it are resolved against the JSON file's directory.
- Relative command-line paths are resolved against the directory where you run the CLI.

Example aggregate configuration:

```json
{
  "Kind": "AggregateModRegistry",
  "Registries": [
    { "Kind": "GithubModRegistry", "Org": "owner", "RepoName": "repository" },
    { "Kind": "LocalModRegistry", "PakReleaseDir": "../LocalModRegistry" }
  ]
}
```

Request pak releases using their repository identity and **exact release tag**:

```text
--mod organization/mod-id:v1.2.3 organization/another-mod:v2.0.0
```

Display names are not IDs. Core builds one validated, dependency-first pak plan
and includes the latest stable Unchained-Mods automatically. Exact requested tags
stay pinned; transitive stable releases must satisfy all declared version ranges.
The plan follows each selected release's actual dependencies, including older
pins. Missing or incompatible dependencies, conflicting pins, cycles and registry
failures stop preparation before pak mutation. DLL selection and explicit recovery
can change the roots; the plan is revalidated before installation and injection.

Installing a pak does **not** automatically activate all of its server actors.
As in the GUI, choose the actors you want to activate, using their blueprint class
paths from release metadata:

```text
--server-mod /Game/Mods/Example/BP_Example.BP_Example_C
```

Core persists CLI profile ownership and cached metadata in
`unchained/cli_mod_manager.json`. It converts older inventory evidence at startup;
there is no separate live inventory. Pending installs are not confirmed ownership.
Pending ambiguous publications require the Keep/Remove/Cancel recovery above.
The CLI never overwrites GUI configuration or imports cached enabled-mod selections.
GUI ownership remains installation-backed, including installation paks and plugins.
CLI pak and DLL selections remain request-specific and profile-isolated.
CLI profiles need separate saved suffixes/ports; preparation remains sequential
because some Core operations change CWD and metadata.

## DLL compatibility behavior

GUI and CLI share DLL registry validation, managed storage, caching, and injection.
The CLI selects UnchainedPlugin from `dll_db` for each launch; GUI selections stay
in the Plugin Manager's saved profile.
`--dll organization/id:version` (or each server's YAML `mod-setup.dlls`) additionally selects
registry releases in CLI launches. Plugin dependencies are resolved before their
dependents; target mismatches, missing releases, cycles, and conflicting versions
fail preparation. Pak dependencies enter the shared mod manager.

Every selected DLL must match the registry's SHA-256 and size. Downloads are
verified before installation. Active DLLs use
`plugins/Managed/<organization>/<repository>/<dll_file_name>` under the selected
profile's `unchained` directory; inactive registered versions use the shared
`unchained/cache/dlls/<sha256>/<dll_file_name>`. Switching versions restores
validated cached files without downloading again.
Active DLLs use hard links to validated cached bytes where supported, with an atomic
copy fallback across volumes or on unsupported filesystems. Concurrent preparations
serialize downloads per cache object. Never edit cached or linked DLLs in place.
If Windows blocks removal of a DLL linked to a running peer, stop that peer before
changing versions; preparation fails rather than modifying shared bytes.
Registered files in historical `Managed` hash directories or `.dll-managed`
directories migrate after validation.
Loose DLLs, unknown filenames, and unregistered versions stay untouched and are
not loaded in safe mode. CLI selections never overwrite the GUI plugin profile.
`plugins/dll_manager.json` records the last successful CLI selection.
Safe injection uses only that launch's verified allowlist, not the directory or
the saved inventory. The unsafe load-all option retains other DLLs for injection.
`--no-plugin-update` forbids downloads but permits restoring cached versions.
It does not retain the installed version; pin the desired registered tag with
`--dll Chiv2-Community/UnchainedPlugin:<tag>` and install or cache every required DLL.
Only explicitly pinned prereleases (or `--allow-unstable-plugin` for automatic
selection) are eligible; automatic selection otherwise uses the latest stable.

Other DLLs in the selected profile's `unchained/plugins` directory are not enumerated
for injection unless this exact command-line flag is explicitly supplied. Legacy
installation-wide plugin directories are left untouched and are never scanned:

```text
--unsafe-very-dangerous-load-all-dlls
```

This is a dangerous compatibility escape hatch: it recursively injects **all**
DLLs in Plugins, executing arbitrary native code in the game. For the GUI,
pass it when starting `UnchainedLauncher.GUI.exe`; for the CLI, pass it to a
`client` or `server` command. It is hidden from generated help, has no GUI
checkbox, is never saved in settings, and is not accepted as a YAML property.
It must be explicitly present before `--`, even with `--config-path`; unlike
ordinary YAML-overridden launch settings, this process-local permission is
honored only from the actual command line. With YAML, place it immediately after
the subcommand or config path so it cannot be mistaken for an ignored option’s value. After `--` it is only a game argument
and grants no permission. It is rejected for query commands.

The unsafe escape hatch also includes retained managed releases; it can load
multiple versions and bypass normal selection. Only opt in if you trust every
DLL in this directory. Registry integrity checks establish file identity, not
that native code is safe.

## Server options

Run `server --help` for the full option list. Additional settings include:

| Option | Default / behavior |
| --- | --- |
| `--saved-dir-suffix` | client: `unchained`; server: `UnchainedCLI`; letters, digits, `_`, and `-` only |
| `--name`, `--description`, `--password` | Name, description/MOTD, optional password |
| `--starting-map` | `FFA_Courtyard` |
| `--game-port` | `7777` |
| `--ping-port` | `3075` |
| `--query-port` | `7071` (A2S) |
| `--rcon-port` | `9001` |
| `--local-ip` | Optional override of auto-detected local IPv4; also used for A2S monitoring |
| `--register` | Opt in to server-browser registration; off by default |
| `--server-browser-backend` | `https://servers.polehammer.net` |
| `--no-tui` | Periodic plain-text status instead of the dashboard |
| `--headless true/false` | `true`; rendering requires `--no-desync-patch` |
| `--no-desync-patch`, `--no-backend-banlist` | Disable the default-enabled server features |
| `--censor-mode` | `none`; also `standard`, `sex`, `zealous` |
| `--discord-bot-token` | Requires at least one Discord channel |
| `--discord-admin-channel-id`, `--discord-general-channel-id` | Optional channel IDs |
| `--discord-dashboard-channel-id`, `--discord-event-log-channel-id` | Optional channel IDs |
| `--discord-admin-role-id`, `--discord-mention-admins true/false` | Optional role; mention defaults true |

Ports must be distinct and between 1 and 65535. Configure firewall/port forwarding
for your deployment; this CLI does not change firewall rules. Existing INI files
in the selected saved profile supply settings that are not exposed as flags.

Pass additional game/plugin arguments after `--`; they are forwarded with escaping:

```text
UnchainedLauncher.CLI.exe server --chivalry2-path "C:\Games\Chivalry 2" --platform Steam -- -log
```

`--platform Steam` creates `steam_appid.txt` with Chivalry 2's app ID if it is missing;
Steam must be available for authentication. On Linux, `--platform EGS` obtains
fresh arguments from the existing Heroic/Legendary login unless explicit `AUTH_*`
game arguments are supplied; see [Epic/Heroic setup](#epic-games-store-and-heroic-on-linux).
On native Windows, supply fresh Epic launch/authentication arguments after `--`
from your external EGS launch flow.
Avoid exposing authentication arguments and passwords in shared scripts or process listings.

## Live dashboard and shutdown

While the server is running, the dashboard displays:

- Server name, PID, process uptime, and restart count (zero; no automatic restart).
- Game, query, beacon, and RCON ports, local IP, and configured mod actors.
- CPU use as a percentage of total host logical CPU capacity (0–100%).
- Private process memory and observed peak memory in MiB, plus handle count.
- A2S player/max-player counts, current map, game type, and query availability.
- Bounded rolling CPU/memory/player sparklines and an uptime-state strip
  (up to 12 hours, sampled every ten seconds, scaled to the terminal width).
- A bounded timeline of launch, map/player changes, and query outages/recovery.

Metrics refresh approximately once per second. During startup or query failure,
player count and map are **unknown**, not zero; `?` marks missing chart samples.
The timeline represents observed changes, not per-player join/leave identities or
the full game log. The uptime strip shows `S` until the first successful query,
then `U` while the process runs, including query outages, matching the GUI.
Network throughput and RCON controls are not included yet.

Press **Q** in the TUI or **Ctrl+C** to stop. **Page Up**/**Page Down** scroll wrapped content
and **Home** returns to the top; narrow terminals do not discard long mod lists.
With multiple servers, **Left**/**Right** select tabs, wrapping at either end.
Click a visible tab with the primary mouse button in terminals supporting SGR mouse
reports (including xterm-compatible terminals and Windows Terminal). Keyboard
navigation remains available when mouse reporting is unsupported. Mouse capture
and Windows console modes are restored on exit.
Redirected input/output and dumb terminals
automatically use plain-text status (every ten seconds). The CLI owns its server:
stopping it terminates the game process, matching Core's current stop behavior;
there is no detach mode or automatic restart. Natural exits return the server's
exit code, argument errors return `2`, and launch/monitor failures return `1`.

## Source organization

Directories match namespaces under `UnchainedLauncher.CLI`; only `Program` stays
at the root:

- `Commands`: command binding and query definitions.
- `Configuration`: typed launch requests and configuration models.
  YAML parsing/includes, settings resolution, map rotation and typed INI
  sources/overrides also live here.
- `Registries`: registry specifications and query execution.
- `Launching`: launch orchestration, lifecycle, arguments and plugin logging.
  Group supervision, INI profile publication and `MapProfileIni` generation
  also live here.
  `Launching/Proton` owns Linux runtime discovery and helper hosting.
- `Monitoring`: process and server samples/history.
- `Terminal`: dialogue, console capture, dashboard and input.
  Group tab navigation and terminal mouse support belong to this YAML layer.

Core owns pak plans, durable ownership, caches and DLL validation/injection.
`Launching/PluginLogging.cs` writes the game's log4rs `pluginlogging.yaml`
protocol; it is not a launch-YAML parser.

## Tests

```text
dotnet test UnchainedLauncher.CLI.Tests -c Debug
dotnet test UnchainedLauncher.CLI.Tests -c Release
```

Tests cover parsing, Core option mapping, registry configuration, dependency checks,
bounded history, unavailable telemetry, and monitor cancellation without a game installation.
Proton tests cover Steam metadata, library symlinks, tool/prefix overrides, private
IPC directories, argument boundaries, and separate game/supervisor metrics.
Windows and Linux CI test and publish the CLI separately from the GUI. Linux
artifacts include the Windows Proton helper; CI does not launch the actual game.
