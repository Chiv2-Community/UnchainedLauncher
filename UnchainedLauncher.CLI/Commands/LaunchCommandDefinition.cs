using System.CommandLine;
using UnchainedLauncher.CLI.Configuration;
using UnchainedLauncher.CLI.Registries;
using UnchainedLauncher.Core.JsonModels;

namespace UnchainedLauncher.CLI.Commands;

internal abstract class LaunchCommandDefinition(string name, string description, LaunchConfiguration configuration) {
    public Command Command { get; } = new(name, description);
    private readonly List<Action<ParseResult>> _bindings = [];

    protected void AddSharedOptions(string suffix, Action<string> setSuffix, ModSetupConfiguration setup) {
        Add<string?>("--chivalry2-path", "Game installation directory.", null, value => configuration.Chiv2Path = value, required: true);
        var platform = new Option<InstallationType?>("--platform") {
            Description = "Steam or EGS (EpicGamesStore); EGS auth must be forwarded after --.",
            Arity = ArgumentArity.ExactlyOne,
            Required = true,
            CustomParser = result => {
                if (result.Tokens.Count != 1) { result.AddError("Specify --platform once."); return null; }
                var value = result.Tokens[0].Value;
                if (value.Equals("Steam", StringComparison.OrdinalIgnoreCase)) return InstallationType.Steam;
                if (value.Equals("EGS", StringComparison.OrdinalIgnoreCase)
                    || value.Equals("EpicGamesStore", StringComparison.OrdinalIgnoreCase)) return InstallationType.EpicGamesStore;
                result.AddError("Platform must be Steam or EGS (EpicGamesStore).");
                return null;
            }
        };
        Command.Options.Add(platform);
        _bindings.Add(result => configuration.Platform = result.GetValue(platform));
        Add("--saved-dir-suffix", "Saved profile suffix.", suffix, setSuffix);
        Add("--server-browser-backend", "HTTP(S) server-browser backend URL.", configuration.ServerBrowserBackend, value => configuration.ServerBrowserBackend = value);
        Flag("--no-plugin-update", "Disable DLL downloads; required registered versions must be installed or cached (use --dll to pin).", value => configuration.UpdatePlugin = !value);
        var proton = new ProtonConfiguration();
        configuration.Proton = proton;
        Add<string?>("--proton-path", "Linux: Proton executable or installation directory; EGS can use Heroic's selected Proton.", null, value => proton.Path = value);
        Add<string?>("--compat-data-path", "Linux: Proton compat-data directory containing pfx.", null, value => proton.CompatDataPath = value);
        Add<string?>("--steam-path", "Linux: Steam client directory (not required for EGS).", null, value => proton.SteamPath = value);
        Add<string?>("--proton-helper", "Linux: Windows launch helper executable (normally bundled).", null, value => proton.HelperPath = value);
        Flag("--allow-unstable-plugin", "Allow prerelease plugin updates.", value => configuration.AllowUnstablePlugin = value);
        var registries = RegistryOptions.AddOption(Command);
        _bindings.Add(result => setup.Registries = [.. result.GetValue(registries) ?? []]);
        Many("--mod", "Install organization/id:version (exact release tag).", value => setup.Mods = value);
        Many("--dll", "Select a registry DLL release: organization/id:version (exact release tag).", value => setup.Dlls = value);
        // Only tokens following -- are game arguments, never misspelled options.
        var gameArgs = new Argument<string[]>("game-args") { Arity = ArgumentArity.ZeroOrMore };
        Command.Arguments.Add(gameArgs);
        Command.Validators.Add(result => {
            if (result.GetResult(gameArgs) is { Tokens.Count: > 0 })
                result.AddError("Pass game arguments after --.");
        });
    }

    protected void Add<T>(string name, string description, T defaultValue, Action<T> bind, bool required = false) {
        var option = new Option<T>(name) {
            Description = description,
            Arity = ArgumentArity.ExactlyOne,
            DefaultValueFactory = _ => defaultValue,
            Required = required
        };
        option.Validators.Add(result => {
            if (result.Tokens.Count > 1) result.AddError($"Duplicate option: {name}");
            if (result.Tokens.Any(token => string.IsNullOrWhiteSpace(token.Value))) result.AddError($"Empty value for {name}.");
        });
        Command.Options.Add(option);
        _bindings.Add(result => bind(result.GetValue(option)!));
    }

    protected void Flag(string name, string description, Action<bool> bind) {
        var option = new Option<bool>(name) { Description = description, Arity = ArgumentArity.Zero };
        option.Validators.Add(result => {
            if (result.IdentifierTokenCount > 1) result.AddError($"Duplicate option: {name}");
        });
        Command.Options.Add(option);
        _bindings.Add(result => bind(result.GetValue(option)));
    }

    protected void Many(string name, string description, Action<List<string>> bind) {
        var option = new Option<string[]>(name) { Description = description, Arity = ArgumentArity.OneOrMore, AllowMultipleArgumentsPerToken = false };
        Command.Options.Add(option);
        _bindings.Add(result => bind([.. result.GetValue(option) ?? []]));
    }

    public CliLaunchOptions ToOptions(ParseResult parsed, string[] gameArgs) {
        foreach (var bind in _bindings) bind(parsed);
        configuration.GameArgs = [.. gameArgs];
        try { configuration.Validate(); }
        catch (System.ComponentModel.DataAnnotations.ValidationException ex) { throw new ArgumentException(ex.Message); }
        return CliLaunchOptions.FromConfiguration(configuration, Directory.GetCurrentDirectory());
    }
}