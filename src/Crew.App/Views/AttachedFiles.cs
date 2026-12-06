using Crew.App.Services;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Files attached to a box before it is sent (a Jira comment, a request to the widget builder, Self heal or Idea!):
/// listed under the box as clickable names (an image opens in the image viewer) with an ×. One row per file, built
/// when it is added and removed alone; nothing else is redrawn.
/// </summary>
internal sealed class AttachedFiles
{
    /// <summary>The line before the attached files' paths in a request to an agent.</summary>
    private const string Heading = "Attached files (open and read each one; images are screenshots from the user):";

    private readonly List<UploadFile> _files = [];
    private readonly Dictionary<UploadFile, FrameworkElement> _rows = new(ReferenceEqualityComparer.Instance);
    private readonly Action<string> _error;

    public StackPanel Root { get; } = new() { Spacing = 2, Visibility = Visibility.Collapsed };
    public IReadOnlyList<UploadFile> Files => _files;
    public int Count => _files.Count;
    /// <summary>A file was added or removed.</summary>
    public event Action? Changed;

    /// <param name="error">Shows a failure (a file that won't open), the way the box around it shows errors.</param>
    public AttachedFiles(Action<string> error) => _error = error;

    /// <summary>Adds files at the end, or at <paramref name="at"/> (0: back in front, after a failed send).</summary>
    public void Add(IEnumerable<UploadFile> files, int at = -1)
    {
        var added = files.ToList();
        if (added.Count == 0) return;
        var index = at < 0 ? _files.Count : Math.Min(at, _files.Count);
        _files.InsertRange(index, added);
        for (var i = 0; i < added.Count; i++) Root.Children.Insert(index + i, Row(added[i]));
        Shown();
    }

    /// <summary>Empties the list and gives what it held (to send).</summary>
    public List<UploadFile> Take()
    {
        var taken = _files.ToList();
        Clear();
        return taken;
    }

    public void Clear()
    {
        if (_files.Count == 0) return;
        _files.Clear();
        _rows.Clear();
        Root.Children.Clear();
        Shown();
    }

    private void Remove(UploadFile file)
    {
        if (!_rows.Remove(file, out var row)) return;
        _files.Remove(file);
        Root.Children.Remove(row);
        Shown();
    }

    private void Shown()
    {
        Root.Visibility = _files.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Changed?.Invoke();
    }

    private FrameworkElement Row(UploadFile file)
    {
        var open = new HyperlinkButton
        {
            Padding = new Thickness(0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Children =
                {
                    new FontIcon { Glyph = CommentService.IsImage(file.FileName) ? "" : "", FontSize = 12 },
                    new TextBlock { Text = file.FileName, FontSize = 12 },
                },
            },
        };
        open.Click += async (_, _) =>
        {
            try { await Images.OpenAsync(file.FileName, file.Data); }
            catch (Exception ex) { _error("Couldn't open the file: " + ex.Message); }
        };
        var remove = IconButton("", "Remove " + file.FileName);
        remove.Width = remove.Height = 24;
        ((FontIcon)remove.Content).FontSize = 10;
        remove.Click += (_, _) => Remove(file);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { open, remove } };
        _rows[file] = row;
        return row;
    }

    /// <summary>
    /// A paste into an agent's box: screenshots, copied files and image paths attach; anything else goes in as text
    /// at the caret.
    /// </summary>
    public void AcceptPaste(TextBox box)
    {
        box.Paste += async (_, e) =>
        {
            e.Handled = true;
            try
            {
                var (pasted, plain) = await Images.ReadPasteAsync(Clipboard.GetContent(), anyFile: true);
                if (pasted.Count > 0) { Add(pasted); return; }
                if (!string.IsNullOrEmpty(plain)) box.SelectedText = plain;
                box.SelectionStart += box.SelectionLength;
                box.SelectionLength = 0;
            }
            catch (Exception ex) { _error("Couldn't paste: " + ex.Message); }
        };
    }

    /// <summary>Asks for files to attach (any type).</summary>
    public async Task PickAsync()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
        picker.FileTypeFilter.Add("*");
        try
        {
            var files = await picker.PickMultipleFilesAsync();
            if (files.Count > 0) Add(await Images.FromItemsAsync(files, anyFile: true));
        }
        catch (Exception ex) { _error("Couldn't attach: " + ex.Message); }
    }

    /// <summary>
    /// The request with the files for an agent: each is saved under LocalState\attachments (an agent reads files, not
    /// clipboard data) and its path is listed after the request.
    /// </summary>
    public static string ForAgent(string request, IReadOnlyList<UploadFile> files)
    {
        if (files.Count == 0) return request;
        var folder = Path.Combine(Paths.LocalState, "attachments", DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        Directory.CreateDirectory(folder);
        var paths = new List<string>();
        foreach (var file in files)
        {
            var name = string.Join("_", Path.GetFileName(file.FileName).Split(Path.GetInvalidFileNameChars()));
            var path = Path.Combine(folder, name.Length > 0 ? name : "file");
            for (var n = 2; File.Exists(path); n++) path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)}-{n}{Path.GetExtension(name)}");
            File.WriteAllBytes(path, file.Data);
            paths.Add(path);
        }
        var list = string.Join("\n", paths.Select(p => "- " + p));
        return (request.Length > 0 ? request + "\n\n" : "") + Heading + "\n" + list;
    }

    /// <summary>A request made by <see cref="ForAgent"/>, split back for people: the words, and the attached files' names.</summary>
    public static (string Text, IReadOnlyList<string> Files) Split(string request)
    {
        var at = request.IndexOf(Heading, StringComparison.Ordinal);
        if (at < 0) return (request, []);
        var files = request[(at + Heading.Length)..].Split('\n')
            .Select(l => l.Trim()).Where(l => l.StartsWith("- ")).Select(l => Path.GetFileName(l[2..].Trim())).ToList();
        return (request[..at].Trim(), files);
    }
}
