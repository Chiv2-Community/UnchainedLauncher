using UnchainedLauncher.Core.Services;
using UnchainedLauncher.Core.Utilities;

namespace UnchainedLauncher.CLI.Terminal;

// Normal updates retain their existing policy; file recovery requires consent.
public sealed class ConsoleDialogue : IUserDialogueSpawner {
    private readonly TextReader _input;
    private readonly TextWriter _output;
    private readonly Func<bool> _isInteractive;

    private readonly CancellationToken _token;
    public ConsoleDialogue(CancellationToken token = default) : this(Console.In, Console.Error,
        () => !Console.IsInputRedirected && !Console.IsOutputRedirected && !Console.IsErrorRedirected) {
        _token = token;
    }

    internal ConsoleDialogue(TextReader input, TextWriter output, Func<bool> isInteractive) {
        _input = input;
        _output = output;
        _isInteractive = isInteractive;
    }

    public void DisplayMessage(string message) => _output.WriteLine(message);

    public UserDialogueChoice DisplayYesNoMessage(string message, string caption) {
        DisplayMessage($"{caption}: {message}");
        return caption == "Refresh pak file?" ? UserDialogueChoice.Yes : UserDialogueChoice.No;
    }

    public UserDialogueChoice? DisplayUpdateMessage(string titleText, string messageText,
        string yesButtonText, string noButtonText, string? cancelButtonText, IEnumerable<DependencyUpdate> updates) {
        if (yesButtonText == "Keep" && noButtonText is "Remove" or "Ignore") {
            return RecoverFiles(titleText, messageText, updates, noButtonText);
        }
        foreach (var update in updates) DisplayMessage($"Updating {update.Name} to {update.LatestVersion}.");
        return UserDialogueChoice.Yes;
    }

    private UserDialogueChoice RecoverFiles(string title, string message, IEnumerable<DependencyUpdate> updates, string alternative) {
        var installation = alternative == "Ignore";
        DisplayMessage($"{title}: {message}");
        DisplayMessage("----------------------------------------");
        _output.WriteLine();
        DisplayMessage(installation ? "Affected files in the installation Paks directory:" :
            "Affected files in the command-selected profile's Paks directory (filenames relative to that directory):");
        foreach (var update in updates)
            DisplayMessage($"  {update.Name} | version: {update.LatestVersion} | {update.Reason}"
                + (string.IsNullOrEmpty(update.ReleaseUrl) ? "" : $" | {update.ReleaseUrl}"));
        _output.WriteLine();
        if (installation) {
            DisplayMessage("[K]eep: Keep track of these paks and create .sig files for them.");
            DisplayMessage("[I]gnore: Leave these files unmanaged and launch the game.");
        }
        else {
            DisplayMessage("Keep: remember approval for these bytes. Unrequested files remain unmanaged;"
            + " recognized releases in this command's resolved mod set can be adopted as managed files.");
            DisplayMessage("Adopted files may later be replaced or removed to match this command's requested mods; Keep does not add CLI --mod selections.");
            DisplayMessage("Remove: authorize deletion of the listed pak files and their matching .sig files.");
        }
        DisplayMessage((installation ? "[C]ancel" : "Cancel") + ": Stop the launch and exit");
        _output.WriteLine();
        if (!_isInteractive()) {
            DisplayMessage("Recovery cancelled; no recovery was authorized. Rerun the same launch command with the same profile"
                + " (--saved-dir-suffix, if supplied) in an interactive terminal, without redirecting stdin, stdout or stderr,"
                + $" then choose Keep, {alternative} or Cancel for the files above.");
            return UserDialogueChoice.Cancel;
        }
        while (true) {
            _output.Write(installation ? "[K]eep/[I]gnore/[C]ancel: " : "Choose Keep / Remove / Cancel: ");
            _output.Flush();
            // Console.In.ReadLineAsync can block synchronously. Let SIGINT unwind
            // preparation without waiting for Enter on the terminal reader.
            var answer = _token.CanBeCanceled
                ? Task.Run(_input.ReadLine, _token).WaitAsync(_token).GetAwaiter().GetResult()
                : _input.ReadLine();
            _token.ThrowIfCancellationRequested();
            if (answer == null) {
                DisplayMessage("End of input; recovery cancelled.");
                return UserDialogueChoice.Cancel;
            }
            switch (answer.Trim().ToLowerInvariant()) {
                case "k" when installation:
                case "keep": return UserDialogueChoice.Yes;
                case "remove" when !installation:
                case "i" when installation:
                case "ignore" when installation: return UserDialogueChoice.No;
                case "c" when installation:
                case "cancel": return UserDialogueChoice.Cancel;
                default: DisplayMessage($"Enter Keep, {alternative} or Cancel. No default choice."); break;
            }
        }
    }

    public Action DisplayProgress(MemoryProgress progress) {
        DisplayMessage("Preparing mod files...");
        return () => { };
    }
}