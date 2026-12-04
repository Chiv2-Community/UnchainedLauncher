# Launcher CLI

Launch a Chivalry 2 client or server without WPF. Windows launches directly;
Linux uses Proton and a bundled Windows helper. Both reuse Core's mod,
plugin, signature and launch services.

This branch supports command-line launch options. YAML launch configuration,
multi-server groups, map profiles and typed INI overrides are provided by the
separate `feature/server-yaml` branch.

Use `--help` for the command list. Append `--help` to a command or query operation:
`server --help`, `mod-query --help`, or `dll-query get --help`. Query operations are verbs,
not switches. Put query options after the operation and package ID. For multiple
registries, use one `--add-registry` followed by space-separated specifications.
Use `--version=--example` for an option-shaped tag. Launch list options also take multiple values after one flag.

## Build

Requires the .NET 10 SDK and an existing game installation containing `TBL`.
Run commands from the repository root.

```powershell
dotnet build UnchainedLauncher.CLI
dotnet publish UnchainedLauncher.CLI -c Release -r win-x64 -o out-cli
```

Linux publishing also requires Rust and `uvx`/`cargo-xwin` to build the Windows
helper. The MSBuild target builds and bundles that helper.

```bash
dotnet publish UnchainedLauncher.CLI -c Release -r linux-x64 -o out-cli
```

## Launch

Replace paths and release tags with registered versions for your installation.
Installing a pak does not enable its server blueprint actors; use `--server-mod`.

```powershell
.\out-cli\UnchainedLauncher.CLI.exe client `
  --chivalry2-path "C:\Games\Chivalry 2" --platform Steam `
  --dll Chiv2-Community/UnchainedPlugin:v1.0.0-RC3 `
  --mod Chiv2-Community/Unchained-Mods:v0.1.0

.\out-cli\UnchainedLauncher.CLI.exe server `
  --chivalry2-path "C:\Games\Chivalry 2" --platform Steam `
  --saved-dir-suffix MyServer --name "My Server" `
  --starting-map FFA_Courtyard
```

Use `client --help` or `server --help` for all supported options. Launcher
options precede `--`; everything after it is forwarded literally to the game.
Response-file expansion is disabled.

- `--platform`: `Steam`, `EGS` or `EpicGamesStore`.
- Supply each list option once: `--mod org/mod-a:v1 org/mod-b:v2`. The same
  syntax applies to `--dll`, `--server-mod`, and `--add-registry`.
- `--no-plugin-update` disables downloads; required registered DLLs must already
  be installed or cached. `--allow-unstable-plugin` permits prerelease updates.
- The CLI stays attached for clients and servers. Game stdout and stderr go to
  their respective streams; launch, retry and exit messages go to stderr. Press
  Ctrl+C to stop the game. Proton clients retry once on game exit code `-67`.

### Linux and Proton

Game launches require `setsid` (from `util-linux`) on `PATH` so the CLI can
handle Ctrl+C and stop its game before exiting.

Use `--proton-path`, `--compat-data-path`, `--steam-path` and `--proton-helper`
to override discovery. Paths supplied through flags resolve against the current
directory. A compat-data directory must contain the Wine prefix (`pfx`).

```bash
./out-cli/UnchainedLauncher.CLI server \
  --chivalry2-path "/games/Chivalry 2" --platform Steam \
  --proton-path "/tools/Proton/proton" \
  --compat-data-path "/steamapps/compatdata/1824220"
```

Epic installations can use Heroic's selected Proton and prefix. Authenticate
through Heroic/Legendary and forward the current Epic authentication arguments
after `--`; Steam authentication is not a substitute. Do not publish tokens.

The Windows helper creates the game suspended, injects the selected DLLs, then
resumes its main thread. Injection failure terminates the child. The native
CLI remains outside Wine.

## Server options

Server launch options describe INI changes without writing game files. After mod
preparation, the shared Core preparer applies startup defaults in the selected
Saved profile, preserving unrelated keys. INI preparation failure cancels launch.

- Identity: `--name`, `--description`, `--password`, `--starting-map`.
- Network: `--local-ip`, `--game-port`, `--ping-port`, `--query-port`, `--rcon-port`.
  The four ports must differ. Open the required ports in your firewall.
- `--register` lists the server in the browser.
- `--headless false` enables rendering and requires `--no-desync-patch`.
- `--no-backend-banlist` disables the default backend banlist.
- `--censor-mode`: `none`, `standard`, `sex` or `zealous`.
- Discord: `--discord-bot-token` plus at least one `--discord-*-channel-id`;
  optional `--discord-admin-role-id` and `--discord-mention-admins`.
- First-run profile settings accept the TOS and mark first load complete,
  avoiding interactive server startup screens.

Servers attach stdout/stderr with `--attach-stdio`. The launcher generates
profile-local `logging.yaml` for the plugin's log4rs protocol when missing.
That logging file is not a launcher configuration. Existing logging edits and
explicit forwarded `--log4rs-yaml` settings are preserved.
CLI clients and servers suppress the separate plugin console by default while retaining output.

With a plugin build containing UnchainedPlugin #59, an interactive CLI requests
ANSI colors for styled stdout logs. Redirected stdout stays plain by default.
Pass `--no-color` or set `NO_COLOR` to disable automatic color.
Existing logging profiles keep their configured patterns.

Server stdout streams directly to stdout, including when piped. Child stderr and launcher diagnostics go to stderr. Ctrl+C stops the owned server; a normal exit returns its exit code.

## Registry queries

Queries need no game installation and do not install packages or execute DLLs.
The official registry is always included.

```text
UnchainedLauncher.CLI mod-query list
UnchainedLauncher.CLI mod-query get organization/mod --version v1.0.0
UnchainedLauncher.CLI mod-query versions organization/mod
UnchainedLauncher.CLI dll-query list --add-registry local:./registry
```

Registry specifications:

- `github:owner/repository`
- `local:/path/to/registry`
- `config:/path/to/registry_config.json` (the existing Core registry JSON schema)

Registry files use their own directory as the base for relative local paths.
Exact mod/DLL tags are preserved. Mod and native plugin dependencies are
separate; a selected pak does not implicitly grant permission to load arbitrary
DLLs.

## Storage and safety

Each saved profile has its own paks, plugins, ownership and exclusive lease.
Paks use the game's native `Saved_<suffix>/Paks` directory; suffix normalization
matches the game. Shared SHA-512 pak and SHA-256 DLL caches verify bytes and
publish immutable objects. Hard links are preferred; copy fallback is supported.
Unknown destination files are preserved.

`Saved_<suffix>/unchained/cli_mod_manager.json` contains only pak inventory:
directory attribution, managed files, pending publications and filename/SHA-512
Keep approvals. Its historical filename is retained for migration. Old manager
snapshots are backed up and rewritten in place. Catalog metadata and launch
selections are neither saved nor restored; each invocation supplies its own.

The base game and other profiles remain untouched. Registered DLL selections
are validated before injection; native code still executes in the game.
The hidden unsafe DLL-loading permission must be explicitly passed as a
value-less launcher flag, never through forwarded game arguments.
Only unsafe mode prompts for unmanaged DLLs, in a separate **Keep / Remove / Cancel**
dialogue. **Keep** approves the listed filenames and bytes for this launch;
**Remove** deletes those files; **Cancel** stops launch. Pak approvals and
“always keep paks” never authorize DLLs. Changed DLLs fail late validation, and
files added after consent are not injected.

### Pak recovery

Unmanaged paks and ambiguous publications from an interrupted ownership checkpoint
prompt for **Keep / Remove / Cancel** before launch through the same Core dialogue
abstraction as the GUI. The dialogue lists filenames relative to the
command-selected profile's Paks directory, with known release details.

- **Keep** remembers approval for those filenames and bytes. Unrequested files
  remain unmanaged, even when recognized by a registry. Recognized files in the
  resolved request, and confirmed pending publications, can become managed.
  Managed files can subsequently be replaced or removed to match the request.
  Keep does not add `--mod` selections.
- **Remove** authorizes deleting the listed paks and their matching `.sig` files.
- **Cancel** or end of input stops preparation without authorizing recovery.
  Invalid input prompts again; there is no default.

Unchanged approved unmanaged paks do not prompt again. Renamed or changed files
require new consent; pending publications always require confirmation.

New consent requires interactive stdin, stdout and stderr. Redirected or unattended
launches cancel rather than accept piped answers. Rerun the same launch command
in a terminal, with the same `--saved-dir-suffix` if supplied, and choose explicitly.
Normal update and bad-hash refresh policies are unchanged.

## Source organization

Directories match namespaces under `UnchainedLauncher.CLI`; only `Program` stays
at the root:

- `Commands`: command binding and query definitions.
- `Configuration`: typed launch requests and configuration models.
- `Registries`: registry specifications and query execution.
- `Launching`: launch orchestration, lifecycle, arguments and plugin logging.
  `Launching/Proton` owns Linux runtime discovery and helper hosting.
- `Terminal`: preparation and recovery dialogue.

Core owns dependency resolution, durable inventory, caches and DLL validation/injection.
`Launching/PluginLogging.cs` writes the game's log4rs `logging.yaml`
protocol; it is not a launch-YAML parser.

## Tests and limits

```text
dotnet test UnchainedLauncher.CLI.Tests
dotnet test UnchainedLauncher.Core.Tests.Unit -p:PortableBuild=true
```

CLI tests cover command binding, registry query output, profile selection,
Core launch wiring, server streams and Proton. The portable Core suite covers
pak planning, cache publication, ownership recovery and DLL resolution. The
default Windows Core suite also includes those tests.
Portable tests and cross-builds are not proof of native Windows game behavior.
Windows may require stopping peers before changing linked assets.
