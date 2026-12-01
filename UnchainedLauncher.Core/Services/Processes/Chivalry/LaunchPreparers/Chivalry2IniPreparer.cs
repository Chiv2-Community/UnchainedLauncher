using LanguageExt;
using UnchainedLauncher.Core.INIModels;

namespace UnchainedLauncher.Core.Services.Processes.Chivalry.LaunchPreparers;

public sealed class Chivalry2IniPreparer(IUserDialogueSpawner dialogue) : IChivalry2LaunchPreparer<LaunchOptions> {
    public Task<LaunchOptions> PrepareAsync(LaunchOptions options, CancellationToken cancellationToken = default) =>
        Task.FromResult(IniPreparation.Prepare(options, cancellationToken));

    public async Task<Option<LaunchOptions>> PrepareLaunch(LaunchOptions options) {
        try { return Option<LaunchOptions>.Some(await PrepareAsync(options)); }
        catch (Exception error) {
            dialogue.DisplayMessage($"Could not prepare game configuration. Launch cancelled.\n{error.Message}");
            return Option<LaunchOptions>.None;
        }
    }
}