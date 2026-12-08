namespace Crew.App.Views;

/// <summary>
/// Editing a posted comment in the issue's comment box (<see cref="ActionControls.Build"/>): the page starts it from a
/// comment's pencil; the box takes the comment's text, Send becomes Save, Cancel or Esc ends it. The page hears when it
/// ends to take the tint off the comment.
/// </summary>
public sealed class CommentEdit
{
    private Action<string, string, IReadOnlyCollection<string>>? _load;
    private Action? _cancel;

    /// <summary>The comment being edited, by its Jira id; null when the box writes a new comment.</summary>
    public string? Id { get; private set; }

    /// <summary>The edit ended (saved or cancelled).</summary>
    public event Action? Changed;

    /// <summary>The box hands over how to load a comment into it and how to cancel.</summary>
    internal void Bind(Action<string, string, IReadOnlyCollection<string>> load, Action cancel)
    {
        _load = load;
        _cancel = cancel;
    }

    /// <param name="text">The comment as Crew shows it (its markup, with [image: name] tokens).</param>
    /// <param name="attachments">The issue's attachment names: the pictures and files the comment shows stay.</param>
    public void Start(string id, string text, IReadOnlyCollection<string> attachments)
    {
        if (_load is null) return;
        Id = id;
        _load(id, text, attachments);
        Changed?.Invoke();
    }

    public void Cancel() => _cancel?.Invoke();

    /// <summary>The box: the edit is over.</summary>
    internal void Ended()
    {
        Id = null;
        Changed?.Invoke();
    }
}
