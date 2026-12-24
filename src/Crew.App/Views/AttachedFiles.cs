using System.Runtime.InteropServices.WindowsRuntime;
using Crew.App.Services;
using Crew.Core.Issues;
using Crew.Core.Jira;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Files attached to a box before it is sent (a Jira comment, a request to the widget builder, Self heal, Idea! or
/// Ask Claude): an image as a thumbnail, any other file as its name, each with an × and a click to open it (an image
/// in the image viewer). One element per file, built when it is added and removed alone; nothing else is redrawn.
/// </summary>
internal sealed class AttachedFiles
{
    /// <summary>The line before the attached files' paths in a request to an agent.</summary>
    private const string Heading = Crew.Core.Ai.AgentAttachments.Heading;

    private readonly List<UploadFile> _files = [];
    private readonly Dictionary<UploadFile, FrameworkElement> _rows = new(ReferenceEqualityComparer.Instance);
    private readonly Action<string> _error;
    private readonly bool _large;

    /// <summary>The largest file taken, in bytes; 0 for any.</summary>
    public long Most { get; init; }

    /// <summary>The most files taken at once; 0 for any number.</summary>
    public int Limit { get; init; }

    public StackPanel Root { get; } = new() { Spacing = 4, Visibility = Visibility.Collapsed };

    /// <summary>The images, side by side, before the other files' names.</summary>
    private readonly StackPanel _tiles = new() { Orientation = Orientation.Horizontal, Spacing = 8, Visibility = Visibility.Collapsed };
    public IReadOnlyList<UploadFile> Files => _files;
    public int Count => _files.Count;
    /// <summary>A file was added or removed.</summary>
    public event Action? Changed;

    /// <param name="error">Shows a failure (a file that won't open), the way the box around it shows errors.</param>
    /// <param name="large">A chat's box: larger pictures, and each file a card beside them with its kind and size.</param>
    public AttachedFiles(Action<string> error, bool large = false)
    {
        _error = error;
        _large = large;
        Root.Children.Add(new ScrollViewer
        {
            Content = _tiles,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled,
            Padding = new Thickness(0, 6, 0, 2), // room for the ×, which stands out over the corner
        });
    }

    private static bool IsImage(UploadFile f) => CommentService.IsImage(f.FileName);

    /// <summary>Adds files at the end, or at <paramref name="at"/> (0: back in front, after a failed send).</summary>
    public void Add(IEnumerable<UploadFile> files, int at = -1)
    {
        var added = files.ToList();
        if (Limit > 0 && _files.Count + added.Count > Limit)
        {
            _error($"{Limit} files at most in one message.");
            added = added.Take(Limit - _files.Count).ToList();
        }
        if (added.Count == 0) return;
        var index = at < 0 ? _files.Count : Math.Min(at, _files.Count);
        _files.InsertRange(index, added);
        foreach (var file in added) Place(file);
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
        _tiles.Children.Clear();
        while (Root.Children.Count > 1) Root.Children.RemoveAt(1);
        Shown();
    }

    private void Remove(UploadFile file)
    {
        if (!_rows.Remove(file, out var row)) return;
        _files.Remove(file);
        if (!_tiles.Children.Remove(row)) Root.Children.Remove(row);
        Shown();
    }

    private void Shown()
    {
        Root.Visibility = _files.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ((FrameworkElement)Root.Children[0]).Visibility = _tiles.Visibility = _files.Any(f => _large || IsImage(f)) ? Visibility.Visible : Visibility.Collapsed;
        Changed?.Invoke();
    }

    /// <summary>The file's element, where its place in the list puts it: among the thumbnails, or the names.</summary>
    private void Place(UploadFile file)
    {
        var before = _files.TakeWhile(f => !ReferenceEquals(f, file)).ToList();
        if (_large) _tiles.Children.Insert(before.Count, IsImage(file) ? Tile(file) : Card(file));
        else if (IsImage(file)) _tiles.Children.Insert(before.Count(IsImage), Tile(file));
        else Root.Children.Insert(1 + before.Count(f => !IsImage(f)), Row(file));
    }

    /// <summary>An image: its thumbnail (a click opens it), with an × at its corner.</summary>
    private FrameworkElement Tile(UploadFile file)
    {
        var p = Theme.Current;
        var picture = new Microsoft.UI.Xaml.Controls.Image { Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill };
        _ = ShowAsync(picture, file.Data);
        var open = Pressable(new Border
        {
            Width = _large ? 98 : 56,
            Height = _large ? 70 : 56,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = Theme.B(p.Border),
            Background = Theme.B(p.Card2),
            Child = new Border { CornerRadius = new CornerRadius(7), Child = picture },
        }, async () =>
        {
            try { await Images.OpenAsync(file.FileName, file.Data); }
            catch (Exception ex) { _error("Couldn't open the file: " + ex.Message); }
        });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open, "Open " + file.FileName);
        return Removable(file, open);
    }

    /// <summary>A file in a chat's box: its icon, name, kind and size, with an × at its corner.</summary>
    private FrameworkElement Card(UploadFile file)
    {
        var card = new ChatFileCard(file.FileName, $"{Crew.Core.Teams.ChatView.FileKind(file.FileName)} · {Crew.Core.Teams.ChatView.Size(file.Data.Length)}", async () =>
        {
            try { await Images.OpenAsync(file.FileName, file.Data); }
            catch (Exception ex) { _error("Couldn't open the file: " + ex.Message); }
        });
        card.Root.Width = 240;
        card.Root.Height = 70;
        return Removable(file, card.Root);
    }

    private FrameworkElement Removable(UploadFile file, FrameworkElement open)
    {
        var p = Theme.Current;
        var remove = IconButton("\uE711", "Remove " + file.FileName);
        remove.Width = remove.Height = 20;
        ((FontIcon)remove.Content).FontSize = 9;
        remove.Click += (_, _) => Remove(file);
        // The × on a disc of its own, so it reads over any picture.
        var corner = new Border
        {
            Background = Theme.B(p.Card2),
            BorderBrush = Theme.B(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(11),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -6, -6, 0),
            Child = remove,
        };
        var tile = new Grid { Margin = new Thickness(0, 0, 6, 0), Children = { open, corner } };
        _rows[file] = tile;
        return tile;
    }

    /// <summary>The picture, decoded small (a thumbnail doesn't need a 4K screenshot's pixels).</summary>
    private static async Task ShowAsync(Microsoft.UI.Xaml.Controls.Image image, byte[] data)
    {
        try
        {
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await stream.WriteAsync(data.AsBuffer());
            stream.Seek(0);
            var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelWidth = 196 };
            await bitmap.SetSourceAsync(stream);
            image.Source = bitmap;
        }
        catch (Exception ex) { Log.Write("attach: no thumbnail: " + ex.Message); }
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
                    new FontIcon { Glyph = CommentService.IsImage(file.FileName) ? "\uEB9F" : "\uE8A5", FontSize = 12 },
                    new TextBlock { Text = file.FileName, FontSize = 12 },
                },
            },
        };
        open.Click += async (_, _) =>
        {
            try { await Images.OpenAsync(file.FileName, file.Data); }
            catch (Exception ex) { _error("Couldn't open the file: " + ex.Message); }
        };
        var remove = IconButton("\uE711", "Remove " + file.FileName);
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
                var (pasted, plain) = await Images.ReadPasteAsync(Clipboard.GetContent(), anyFile: true, Most);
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
            if (files.Count > 0) Add(await Images.FromItemsAsync(files, anyFile: true, Most));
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
        return (request[..at].Trim(), [.. Crew.Core.Ai.AgentAttachments.Paths(request).Select(Path.GetFileName).OfType<string>()]);
    }
}
