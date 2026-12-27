# Contributing to Unchained Launcher

Start from `main` and use the .NET 10 SDK. Test a change in the smallest
project that owns it. A game installation is needed for a real launch.

## Follow an option through a launch

For example, compare the GUI's **Show in Server Browser** with CLI `--register`:

1. The [server configuration](UnchainedLauncher.GUI/ViewModels/ServersTab/ServerConfigurationVM.cs)
   stores the GUI choice. [ServersTabVM](UnchainedLauncher.GUI/ViewModels/ServersTab/ServersTabVM.cs)
   builds a launch request. The CLI reads its own inputs in
   [ServerVerb](UnchainedLauncher.CLI/Commands/ServerVerb.cs). Their defaults differ.
2. Both pass data to Core. [ServerLaunchOptions.ToCLIArgs](UnchainedLauncher.Core/Services/Processes/Chivalry/IChivalry2Launcher.cs)
   emits `--register` when requested. Keep shared validation, dependency
   resolution and argument construction in Core. Check the
   [plugin parser](https://github.com/Chiv2-Community/UnchainedPlugin/blob/main/unchained-plugin/src/unchained/tools/cli_args.rs)
   and the deployed DLL version before promising a new option takes effect.
3. Prepare game files in [launch preparers](UnchainedLauncher.Core/Services/Processes/Chivalry/LaunchPreparers/).
   For example, [Chivalry2IniPreparer](UnchainedLauncher.Core/Services/Processes/Chivalry/LaunchPreparers/Chivalry2IniPreparer.cs)
   applies INI changes. Building options should leave game files untouched.
   Stop launch on preparation failure or cancellation.
4. Use portable interfaces for prompts and platform operations. Test consent
   with fakes, including cancellation, changed files and different profiles.
   Keep pak and native DLL approvals separate.

## Build and test

Run from the repository root. On Windows:

```powershell
dotnet build UnchainedLauncher.sln -c Release
dotnet test UnchainedLauncher.Core.Tests.Unit -c Release
dotnet test UnchainedLauncher.GUI.Tests.Unit -c Release
dotnet test UnchainedLauncher.Installer.Tests -c Release
dotnet test UnchainedLauncher.CLI.Tests -c Release
```

On Linux, the portable Core suite needs only .NET. For CLI work first install
the [Linux helper prerequisites](UnchainedLauncher.CLI/README.md#build).

```sh
dotnet test UnchainedLauncher.Core.Tests.Unit -c Release -p:PortableBuild=true
dotnet test UnchainedLauncher.CLI.Tests -c Release
cargo test --locked --manifest-path UnchainedLauncher.ProtonHelper/Cargo.toml
```

See [CI](.github/workflows/ci.yml) for the full matrix. Include a focused
regression test, any changed [CLI examples](UnchainedLauncher.CLI/README.md)
and the checks you ran in your pull request. Identify which Windows or Proton
launches you tested, including the store, and omit credentials from logs.
