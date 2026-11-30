using UnchainedLauncher.Core.Services;
using UnchainedLauncher.Core.Utilities;
namespace UnchainedLauncher.Core.Tests.Unit.Portable.Paks;

internal sealed class InventoryDialogue(bool allowRecovery = false) : IUserDialogueSpawner {
    public List<string> Messages { get; } = [];
    public void DisplayMessage(string message) => Messages.Add(message);
    public UserDialogueChoice DisplayYesNoMessage(string message, string caption) =>
        caption == "Refresh pak file?" ? UserDialogueChoice.Yes : UserDialogueChoice.No;
    public UserDialogueChoice? DisplayUpdateMessage(string title, string message, string yes, string no,
        string? cancel, IEnumerable<DependencyUpdate> updates) =>
        yes == "Keep" && !allowRecovery ? UserDialogueChoice.Cancel : UserDialogueChoice.Yes;
    public Action DisplayProgress(MemoryProgress progress) => () => { };
}