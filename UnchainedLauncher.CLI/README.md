# Launcher CLI

Launch a Chivalry 2 client or server without WPF. Windows launches directly;
Linux uses Proton and a bundled Windows helper. Both reuse Core's mod,
plugin, signature and launch services.

Build the CLI from this checkout. The Windows GUI installer in v1.0.2 does
not include it. This CLI takes command-line options; `logging.yaml` configures
plugin logging only.

Use `--help` for the command list. Append `--help` to a command or query operation:
`server --help`, `mod-query --help`, or `dll-query get --help`. Query operations are verbs,
not switches. Put query options after the operation and package ID. For multiple
registries, use one `--add-registry` followed by space-separated specifications.
Use `--version=--example` for an option-shaped tag. Launch list options also take multiple values after one flag.

## Build

Install the .NET 10 SDK. Run commands from the repository root. Only a game
launch needs a Chivalry 2 installation. On Windows:

```powershell
dotnet build UnchainedLauncher.CLI
dotnet publish UnchainedLauncher.CLI -c Release -r win-x64 -o out-cli
.\out-cli\UnchainedLauncher.CLI.exe server --help
```

On Linux, install Rust via rustup, `uv` (for `uvx`), Clang and LLD. Linux
builds and tests use `uvx cargo-xwin` to build the bundled Windows helper.

```bash
rustup target add x86_64-pc-windows-msvc
dotnet publish UnchainedLauncher.CLI -c Release -r linux-x64 --self-contained true -o out-cli
./out-cli/UnchainedLauncher.CLI server --help
```

## Launch

Give `--chivalry2-path` the installation **containing** `TBL`. Replace the
example path. These examples use Steam. For Epic on Windows, launch through
the Epic Games Store with the GUI so it passes fresh store arguments.
The launcher selects the default plugin and stable Unchained-Mods framework.
Leave these unpinned for a first launch.

Before choosing **Remove** at a file prompt, check the folder: clients also
check the shared game installation. [Cancel and back up unfamiliar files](#pak-recovery).

**Before hosting an unlisted server:** With [signed admission](https://github.com/Chiv2-Community/UnchainedPlugin/blob/main/docs/signed-admission.md)
enabled, the plugin still registers the server. Confirm the backend runs
1.4.0 or later. Older backends publish the server even if you omit `--register`.
Plugin v1.0.1 predates signed admission.

```powershell
.\out-cli\UnchainedLauncher.CLI.exe client `
  --chivalry2-path "C:\Games\Chivalry 2" --platform Steam

.\out-cli\UnchainedLauncher.CLI.exe server `
  --chivalry2-path "C:\Games\Chivalry 2" --platform Steam `
  --saved-dir-suffix MyServer --name "My Server" `
  --starting-map FFA_Courtyard --description "Welcome" `
  -- --mod-map-batch 64
```

Use `client --help` or `server --help` for all supported options. Launcher
options precede `--`; everything after it is forwarded literally to the game.
Response-file expansion is disabled. Above, `--description` supplies the
plugin's `--motd`; only the batch size needs forwarding. Don't repeat options
that the launcher already supplies. The GUI's **CLI Arguments** and
**Additional CLI Arguments** fields take only the game arguments, without
the separator or launcher verb. See the [plugin option reference](https://github.com/Chiv2-Community/UnchainedPlugin/blob/e9ac8789fcf31fad964eb007760adc65da026386/docs/launch-options.md)
for the development DLL's defaults and version differences.

| Launcher input | Game command line |
| --- | --- |
| `--saved-dir-suffix Practice` | `-saveddirsuffix=Practice` |
| `--game-port 7777` | `Port=7777` |
| `--ping-port 3075` | `GameServerPingPort=3075` |
| `--query-port 7071` | `GameServerQueryPort=7071` |
| `--rcon-port 9001` | `-rcon 9001` (selects plugin server mode) |
| `--starting-map FFA_Courtyard` | `--next-map-name FFA_Courtyard` |
| `--server-mod A B` | `--server-mods A,B` (replace A and B with class paths) |

- `--platform`: `Steam`, `EGS` or `EpicGamesStore`. Choosing Epic alone
  doesn't supply launch credentials. The plugin detects Epic from the exact
  `-epicapp=Peppermint` game argument. Only [Proton](#linux-and-proton)
  has automatic Epic argument retrieval in the CLI.
- `--saved-dir-suffix`: defaults to `unchained` for clients and `UnchainedCLI`
  for servers. Use distinct names with ASCII letters, digits and underscores.
  `Test-1` and `Test1` share launcher assets and a lock, but plugin `main`
  preserves hyphens in log and default ban-list paths. If a profile is
  locked, stop the other launch or choose a different suffix.
- `--server-browser-backend`: defaults to `https://servers.polehammer.net`.
  For signed admission use the same HTTPS issuer on client and host
  (HTTP is allowed on loopback). Leave credentials, queries and fragments out.
- Supply each list option once: `--mod org/mod-a:v1 org/mod-b:v2`. The same
  syntax applies to `--dll`, `--server-mod`, and `--add-registry`.
- `--no-plugin-update` disables downloads; required registered DLLs must already
  be installed or cached. `--allow-unstable-plugin` permits prerelease updates.
- The CLI stays attached for clients and servers. Game stdout and stderr go to
  their respective streams; launch, retry and exit messages go to stderr. Press
  Ctrl+C to stop the game. If the plugin reports “Build info saved. Please
  restart the application,” rerun the command. Proton clients automatically
  retry once on game exit code `-67`.

### Linux and Proton

Game launches require `setsid` (from `util-linux`) on `PATH` so the CLI can
handle Ctrl+C and stop its game before exiting. Start the game once through
Steam or Heroic to initialize its Proton prefix, then exit the game.

Use `--proton-path`, `--compat-data-path`, `--steam-path` and `--proton-helper`
to override discovery. Paths supplied through flags resolve against the current
directory. A compat-data directory must contain the Wine prefix (`pfx`).

```bash
./out-cli/UnchainedLauncher.CLI server \
  --chivalry2-path "/games/Chivalry 2" --platform Steam \
  --proton-path "/tools/Proton/proton" \
  --compat-data-path "/steamapps/compatdata/1824220"
```

For Epic on Proton, sign in through Heroic or Legendary. Install Legendary or
use Flatpak Heroic. The CLI can use Heroic's selected Proton and prefix and
obtain fresh launch arguments automatically. Supplying even one `AUTH_`
argument after `--` skips that step. Remove stale arguments before retrying.
This helper runs only on Proton. Keep authentication arguments private.

The Windows helper creates the game suspended, injects the selected DLLs, then
resumes its main thread. Injection failure terminates the child. The native
CLI remains outside Wine.

## Server options

Server launch options describe INI changes without writing game files. After mod
preparation, the shared Core preparer applies startup defaults in the selected
Saved profile, preserving unrelated keys. INI preparation failure cancels launch.

- Identity: `--name` (default `Unchained Server`), `--description`, `--password`,
  `--starting-map` (default `FFA_Courtyard`). `--password` sends `ServerPassword=…`
  to the game. The plugin's `--server-password` field is separate. Check
  access from another client before sharing an address. `--description` sets
  the welcome message; avoid `=` in the message. The CLI supplies `--motd`
  even when the description is empty. Plugin `main` builds the listing from A2S status.
- `--local-ip` takes a local IPv4 address; omitted, the launcher detects one.
  Check the selected interface on a VPN or multi-adapter host. The CLI always
  passes this IPv4 address, so forwarding `--use-ipv6` cannot trigger the
  plugin's automatic IPv6 source selection.
- For internet play, allow UDP `--game-port` (7777) and `--ping-port` (3075)
  and forward them to the host if behind NAT. Keep UDP `--query-port` (7071,
  A2S) and TCP `--rcon-port` (9001) private. Use four distinct ports in 1–65535.
- Add `--register` before `--` for a public listing. For a direct connection,
  players type `open IP:port` in the game console, using the host's reachable
  address and game port.
- Servers default to headless mode (`-nullrhi -unattended -nosound`) with
  `--desync-patch`. Use `--headless false --no-desync-patch` to enable rendering.
- `--no-spawn-console` is already applied for CLI launches.
- Discord requires `--discord-bot-token` and at least one channel:
  `--discord-admin-channel-id`, `--discord-general-channel-id`,
  `--discord-dashboard-channel-id` or `--discord-event-log-channel-id`.
  `--discord-mention-admins false` disables mentions. Keep tokens and
  passwords out of shared command history, screenshots and issue reports.
- First-run profile settings accept the TOS and mark first load complete,
  avoiding interactive server startup screens.

**Plugin compatibility:** `--no-backend-banlist` suppresses the legacy
`--use-backend-banlist` flag. Plugin builds with host-managed bans ignore that
flag and still enforce local bans. The CLI accepts `--censor-mode` (`none`,
`standard`, `sex`, `zealous`) and `--discord-admin-role-id`, but plugin
`main` no longer reads either. For newer builds see
[Discord role mappings](https://github.com/Chiv2-Community/UnchainedPlugin/blob/main/docs/discord-delivery.md)
and [host permissions](https://github.com/Chiv2-Community/UnchainedPlugin/blob/main/docs/permissions.md).
Use these only with a DLL that supports them.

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

```powershell
.\out-cli\UnchainedLauncher.CLI.exe mod-query list
.\out-cli\UnchainedLauncher.CLI.exe mod-query get Chiv2-Community/Unchained-Mods
.\out-cli\UnchainedLauncher.CLI.exe mod-query versions Chiv2-Community/Unchained-Mods
.\out-cli\UnchainedLauncher.CLI.exe dll-query get Chiv2-Community/UnchainedPlugin --version v1.0.1
```

Use `list` to find the package ID, `versions` for exact tags, and `get` for
dependencies and assets. For a pak, pass `--mod owner/repository:tag` on
each launch. To activate a server actor from that pak, copy the class path
from **Blueprints** in `mod-query get` and pass it with `--server-mod`.
For a native plugin use `--dll owner/repository:tag`. A registry query alone
doesn't select anything.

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
Check the [recovery prompt](#pak-recovery) before authorizing changes.

`Saved_<suffix>/unchained/cli_mod_manager.json` contains only pak inventory:
directory attribution, managed files, pending publications and filename/SHA-512
Keep approvals. Its historical filename is retained for migration. Old manager
snapshots are backed up and rewritten in place. Catalog metadata and launch
selections are neither saved nor restored; each invocation supplies its own.

**Clients also check `TBL/Content/Paks` in the game installation.** Review
the directory and filenames in each prompt. **Remove** can delete unmanaged
paks and matching `.sig` files there as well as in the selected profile.
If unsure, choose **Cancel** and back up the listed files.

Registered DLL selections are validated before injection; native code still executes in the game.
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
abstraction as the GUI. The dialogue lists filenames and known release details.

- **Keep** approves the listed filenames and bytes. In an isolated profile,
  recognized paks in the resolved request and confirmed pending publications
  can become managed. Other unrequested paks stay unmanaged. In the shared
  installation, the launcher can adopt recognized paks even if you didn't
  request them and create missing signatures. Managed files can later be
  replaced or removed. Keep does not add `--mod` selections.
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
