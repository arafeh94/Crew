using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Spec 8: Share (the thread's summary posted on its issue, or copied as Markdown).
/// </summary>
internal sealed partial class GitPage
{
    /// <summary>The header's Share: the thread's summary, posted on its issue or copied as Markdown.</summary>
    private Button ShareButton()
    {
        var button = IconButton("\uE72D", "Share");
        button.Click += (_, _) =>
        {
            if (Thread(ChatRepo, _threadId) is not { Turns.Count: > 0 } thread) { Toast(_root, "Nothing to share yet."); return; }
            ShareThread(button, ChatRepo, _threadId, thread.IssueKey);
        };
        return button;
    }
}
