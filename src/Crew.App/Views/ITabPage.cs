namespace Crew.App.Views;

/// <summary>
/// A page that opens as a tab among the Git tab's open files without being a file: a file's Run configuration
/// (<see cref="RunConfigView"/>) or a repo's Project settings (<see cref="ProjectSettingsView"/>). One kind of tab:
/// it shows over the editor, keeps its edits until Save (● on the tab, Ctrl+S; closing saves them), and isn't kept
/// across restarts.
/// </summary>
internal interface ITabPage
{
    /// <summary>Edits not saved yet.</summary>
    bool Dirty { get; }

    event Action? DirtyChanged;

    /// <summary>Puts the edits where they're kept. False: they couldn't be (said).</summary>
    bool Save();

    /// <summary>
    /// The tab closes: its edits are saved. False: they couldn't be, and the tab stays with why in its header, Discard
    /// (<paramref name="discard"/>: closes it without them) and Cancel (<see cref="InlineConfirm"/>).
    /// </summary>
    bool SaveOnClose(Action discard);

    /// <summary>The tab shows (what it reads from disk is read the first time).</summary>
    void Shown();

    /// <summary>The tab closed.</summary>
    void Closed();
}
