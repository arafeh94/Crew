using Crew.App.Services;
using Crew.Core.Jira;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Crew's picture viewer: one window, looking like the main one (tabs in the title bar), each opened picture a tab.
/// A picture is fitted, zoomable (Ctrl+wheel), steps through the row it came from (arrows), and goes full screen
/// (F11). A marker and a text tool draw on top; the result can be copied (paste in a comment or chat) or saved.
/// Esc leaves full screen, then closes the tab. Other attachments open in their own program, not here.
/// </summary>
public sealed class ImageViewer
{
    private static ImageViewer? _open;

    /// <summary>Shows <paramref name="images"/>[<paramref name="index"/>]: in its tab if open, else a new tab of the one viewer.</summary>
    public static void Show(IReadOnlyList<JiraAttachment> images, int index, string? issueKey = null)
    {
        if (images.Count == 0) return;
        _open ??= new ImageViewer();
        var viewer = _open;
        viewer.OpenTab(images.ToList(), Math.Clamp(index, 0, images.Count - 1), issueKey);
        BringToFront(viewer._window);
        // Shown from a click in the main window, which can take focus back as that click finishes and leave the
        // viewer behind it: raise it again once the click is done.
        viewer._window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => BringToFront(viewer._window));
        _ = Task.Delay(150).ContinueWith(_ => viewer._window.DispatcherQueue.TryEnqueue(() => { if (_open == viewer) BringToFront(viewer._window); }));
    }

    private enum Tool { View, Marker, Text }

    /// <summary>One picture tab: its own row of pictures, zoom and marks.</summary>
    private sealed class Pic
    {
        public required List<JiraAttachment> Images;
        /// <summary>The issue the pictures are attached to: Post comments there.</summary>
        public string? IssueKey;
        public int Index;
        public readonly ScrollViewer Scroll = new()
        {
            ZoomMode = ZoomMode.Enabled,
            MinZoomFactor = 0.1f,
            MaxZoomFactor = 8f,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            VerticalScrollMode = ScrollMode.Auto,
        };
        public readonly Grid Stage = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        public readonly Image Image = new() { Stretch = Stretch.Fill };
        public readonly Canvas Ink = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        public bool UserZoomed, Fitting;
        public JiraAttachment File => Images[Index];
        /// <summary>The tab's page: the picture, with the versions card over its top-right corner.</summary>
        public readonly Grid Page = new();
        public readonly Border VersionsHost = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 12, 16, 0) };
        /// <summary>Each picture's versions (by attachment id): the original first, then each AI one.</summary>
        public readonly Dictionary<string, List<Version>> Versions = [];
        public List<Version> Mine => Versions.TryGetValue(File.Id, out var v) ? v : Versions[File.Id] = [];
        public string? Shown; // the path on screen
        public bool Working, Collapsed;
    }

    private sealed record Version(string Path, string Title, string? Note, DateTimeOffset At);

    /// <summary>
    /// The AI versions of one attachment, kept with it for good (not in the temp download folder): reopening the
    /// picture, even after a restart, brings them back in the versions card. LocalState\image-versions\{id}\.
    /// </summary>
    private static class Kept
    {
        private sealed record Entry(string File, string Title, string? Note, DateTimeOffset At);

        private static string Dir(string attachmentId)
        {
            var safe = string.Concat(attachmentId.Where(char.IsLetterOrDigit));
            return System.IO.Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "image-versions", safe);
        }

        public static List<Version> Load(string attachmentId)
        {
            try
            {
                var index = System.IO.Path.Combine(Dir(attachmentId), "versions.json");
                if (!System.IO.File.Exists(index)) return [];
                var entries = System.Text.Json.JsonSerializer.Deserialize<List<Entry>>(System.IO.File.ReadAllText(index)) ?? [];
                return entries.Select(e => new Version(System.IO.Path.Combine(Dir(attachmentId), e.File), e.Title, e.Note, e.At))
                    .Where(v => System.IO.File.Exists(v.Path)).ToList();
            }
            catch (Exception ex) { Log.Error("image versions: load", ex); return []; }
        }

        /// <summary>Copies the AI picture in and records it; returns where it now lives.</summary>
        public static string Add(string attachmentId, string path, string title, string? note, DateTimeOffset at)
        {
            var dir = Dir(attachmentId);
            System.IO.Directory.CreateDirectory(dir);
            var name = $"v-{at:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}{System.IO.Path.GetExtension(path)}";
            var kept = System.IO.Path.Combine(dir, name);
            System.IO.File.Copy(path, kept, overwrite: true);
            var index = System.IO.Path.Combine(dir, "versions.json");
            var entries = System.IO.File.Exists(index)
                ? System.Text.Json.JsonSerializer.Deserialize<List<Entry>>(System.IO.File.ReadAllText(index)) ?? []
                : [];
            entries.Add(new Entry(name, title, note, at));
            System.IO.File.WriteAllText(index, System.Text.Json.JsonSerializer.Serialize(entries));
            return kept;
        }
    }

    private readonly Window _window = new();
    private readonly TabView _tabs = new() { IsAddTabButtonVisible = false, VerticalAlignment = VerticalAlignment.Top };
    private readonly Grid _pages = new();
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _prev, _next, _markerButton, _textButton, _fullButton, _ai, _post;
    private readonly StackPanel _colors = new() { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };

    private Tool _tool = Tool.View;
    private Windows.UI.Color _color;
    private Polyline? _stroke;

    private Pic? Current => (_tabs.SelectedItem as TabViewItem)?.Tag as Pic;

    private ImageViewer()
    {
        Setup(_window, "Crew · Images", 1280, 860);
        _color = Theme.B(Theme.Current.Critical).Color;
        _window.Closed += (_, _) => _open = null;

        _prev = IconButton("", "Previous image");
        _next = IconButton("", "Next image");
        _prev.Click += (_, _) => Step(-1);
        _next.Click += (_, _) => Step(1);
        _markerButton = IconButton("", "Marker");
        _textButton = IconButton("", "Add text");
        _markerButton.Click += (_, _) => Use(_tool == Tool.Marker ? Tool.View : Tool.Marker);
        _textButton.Click += (_, _) => Use(_tool == Tool.Text ? Tool.View : Tool.Text);
        foreach (var hex in new[] { Theme.Current.Critical, Theme.Current.Warning, Theme.Current.Success, Theme.Current.Info, "#FFFFFF" }) // not a theme colour: ink drawn into the picture (white is one of the pens)
        {
            var dot = new Button
            {
                Width = 22, Height = 22, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
                CornerRadius = new CornerRadius(11),
                Background = Theme.B(hex),
                BorderThickness = new Thickness(2),
            };
            dot.Click += (_, _) => { _color = Theme.B(hex).Color; PaintColors(); if (_tool == Tool.View) Use(Tool.Marker); };
            _colors.Children.Add(dot);
        }
        var undo = IconButton("", "Undo");
        undo.Click += (_, _) => { if (Current?.Ink.Children is { Count: > 0 } marks) marks.RemoveAt(marks.Count - 1); };
        var clear = IconButton("", "Clear marks"); // an eraser: it wipes the marks, the picture stays
        clear.Click += (_, _) => Current?.Ink.Children.Clear();
        var copy = CrewButton("", "Copy");
        copy.Click += async (_, _) => await CopyAsync();
        var save = CrewButton("", "Save");
        save.Click += async (_, _) => await SaveAsync();
        _post = CrewButton("\uE724", "Post");
        _post.Click += async (_, _) => await PostAsync();
        _ai = CrewButton("\uE945", "AI");
        _ai.Click += async (_, _) => await AiAsync();
        var fit = IconButton("", "Fit to window");
        fit.Click += (_, _) => { if (Current is { } p) Fit(p); };
        _fullButton = IconButton("", "Full screen");
        _fullButton.Click += (_, _) => ToggleFullScreen();

        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _prev, _count, _next } };
        var tools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { _markerButton, _textButton, _colors, undo, clear, Divider(), _ai, copy, save, _post, Divider(), fit, _fullButton },
        };
        // Any button clears the last "Copied"/"Saved" line.
        foreach (var b in tools.Children.OfType<Button>().Concat(_colors.Children.OfType<Button>()).Concat([_prev, _next]))
            b.Click += (_, _) => { if (!ReferenceEquals(b, copy) && !ReferenceEquals(b, save) && !ReferenceEquals(b, _ai) && !ReferenceEquals(b, _post)) _status.Text = ""; };
        var bar = new Grid { Padding = new Thickness(16, 8, 16, 8), ColumnSpacing = 12, Background = Brush("CrewPageBackground") };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_status, 1);
        Grid.SetColumn(tools, 2);
        bar.Children.Add(left);
        bar.Children.Add(_status);
        bar.Children.Add(tools);

        // Tabs in the title bar, as in the main window; the empty strip right of them drags the window.
        _tabs.Background = Brush("CrewStripBackground");
        _tabs.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        _tabs.TabCloseRequested += (_, e) => CloseTab(e.Tab);
        _tabs.SelectionChanged += (_, _) => ShowSelected();
        var drag = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), MinWidth = 180 };
        _tabs.TabStripFooter = drag;
        _window.ExtendsContentIntoTitleBar = true;
        _window.SetTitleBar(drag);
        ThemeCaptionButtons(_window);

        var root = new Grid { Background = Theme.B(Theme.Current.Page), RequestedTheme = Theme.ElementTheme };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(bar, 1);
        Grid.SetRow(_pages, 2);
        root.Children.Add(_tabs);
        root.Children.Add(bar);
        root.Children.Add(_pages);
        _window.Content = root;
        PaintColors();

        root.KeyDown += (_, e) =>
        {
            if (e.OriginalSource is TextBox) return; // typing a label
            switch (e.Key)
            {
                case Windows.System.VirtualKey.Escape:
                    if (_window.AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen) ToggleFullScreen();
                    else if (_tabs.SelectedItem is TabViewItem t) CloseTab(t);
                    break;
                case Windows.System.VirtualKey.F11: ToggleFullScreen(); break;
                case Windows.System.VirtualKey.Left: Step(-1); break;
                case Windows.System.VirtualKey.Right: Step(1); break;
                default: return;
            }
            e.Handled = true;
        };
    }

    private static Border Divider() => new() { Width = 1, Height = 22, Margin = new Thickness(4, 0, 4, 0), Background = Brush("CrewDivider"), VerticalAlignment = VerticalAlignment.Center };

    private static TextBlock TabTitle(string text) => new() { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 220 };

    private void CloseTab(TabViewItem tab)
    {
        _tabs.TabItems.Remove(tab);
        if (tab.Tag is Pic p) _pages.Children.Remove(p.Page);
        if (_tabs.TabItems.Count == 0) _window.Close();
    }

    private void OpenTab(List<JiraAttachment> images, int index, string? issueKey)
    {
        var file = images[index];
        var existing = _tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(t => t.Tag is Pic p && p.File.Id == file.Id);
        if (existing is not null) { _tabs.SelectedItem = existing; return; }

        var pic = new Pic { Images = images, Index = index, IssueKey = issueKey };
        pic.Stage.Children.Add(pic.Image);
        pic.Stage.Children.Add(pic.Ink);
        pic.Scroll.Content = pic.Stage;
        pic.Page.Children.Add(pic.Scroll);
        pic.Page.Children.Add(pic.VersionsHost);
        pic.Scroll.SizeChanged += (_, _) => { if (!pic.UserZoomed) Fit(pic); };
        pic.Scroll.ViewChanged += (_, e) => { if (!e.IsIntermediate && !pic.Fitting) pic.UserZoomed = true; };
        pic.Ink.PointerPressed += (_, e) => InkPressed(pic, e);
        pic.Ink.PointerMoved += (_, e) => InkMoved(pic, e);
        pic.Ink.PointerReleased += (_, e) => { _stroke = null; pic.Ink.ReleasePointerCapture(e.Pointer); };
        _pages.Children.Add(pic.Page);
        var item = new TabViewItem
        {
            Header = TabTitle(file.FileName),
            Tag = pic,
            IconSource = new SymbolIconSource { Symbol = Symbol.Pictures },
            KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden,
        };
        _tabs.TabItems.Add(item);
        _tabs.SelectedItem = item;
        Load(pic);
    }

    /// <summary>Shows the selected tab's picture and its place in the row.</summary>
    private void ShowSelected()
    {
        var current = Current;
        foreach (var page in _pages.Children) page.Visibility = current is not null && ReferenceEquals(page, current.Page) ? Visibility.Visible : Visibility.Collapsed;
        if (current is null) return;
        _window.Title = "Crew · " + current.File.FileName;
        _count.Text = current.Images.Count > 1 ? $"{current.Index + 1} / {current.Images.Count}" : "";
        _prev.Visibility = _next.Visibility = current.Images.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _ai.IsEnabled = !current.Working;
        _post.Visibility = current.IssueKey is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Previous/next picture of the row, in the same tab (marks belong to one picture and are cleared).</summary>
    private void Step(int by)
    {
        if (Current is not { } pic || pic.Images.Count < 2 || _tabs.SelectedItem is not TabViewItem item) return;
        pic.Index = (pic.Index + by + pic.Images.Count) % pic.Images.Count;
        item.Header = TabTitle(pic.File.FileName);
        Load(pic);
    }

    private async void Load(Pic pic)
    {
        var file = pic.File;
        pic.Ink.Children.Clear();
        ShowSelected();
        RenderVersions(pic);
        if (pic.Mine.Count > 0) { ShowPath(pic, pic.Mine[^1].Path); return; } // back to its latest version
        try
        {
            var path = await Images.DownloadAsync(file, CancellationToken.None);
            if (!ReferenceEquals(file, pic.File)) return; // stepped on meanwhile
            if (pic.Mine.Count == 0)
            {
                pic.Mine.Add(new Version(path, "Original", file.FileName, DateTimeOffset.Now));
                pic.Mine.AddRange(Kept.Load(file.Id)); // AI versions made before, kept with the picture
            }
            ShowPath(pic, path); // the original first; the versions card lists the AI ones
        }
        catch (Exception ex) { _status.Text = "Couldn't load it: " + ex.Message; }
    }

    /// <summary>Puts the picture at <paramref name="path"/> on the stage (marks are cleared: they belong to one picture).</summary>
    private void ShowPath(Pic pic, string path)
    {
        pic.Ink.Children.Clear();
        pic.Shown = path;
        var bitmap = new BitmapImage();
        bitmap.ImageOpened += (_, _) =>
        {
            if (!ReferenceEquals(pic.Image.Source, bitmap)) return; // another picture was put up meanwhile
            // The stage is the picture's own size, so marks are in picture pixels whatever the zoom.
            pic.Stage.Width = pic.Ink.Width = bitmap.PixelWidth;
            pic.Stage.Height = pic.Ink.Height = bitmap.PixelHeight;
            pic.UserZoomed = false;
            Fit(pic);
        };
        bitmap.ImageFailed += (_, e) => _status.Text = "Couldn't show it: " + e.ErrorMessage;
        bitmap.UriSource = new Uri(path);
        pic.Image.Source = bitmap;
        RenderVersions(pic);
    }

    /// <summary>
    /// The AI button: the picture with its marks goes to Vision AI (Settings → Models), which applies what they ask
    /// for. The new picture replaces the one on screen and joins the versions card.
    /// </summary>
    private async Task AiAsync()
    {
        if (Current is not { } pic || pic.Working || pic.Shown is null) return;
        if (pic.Ink.Children.Count == 0) { Fail("Mark or write on the picture what to change first", bell: false); return; }
        pic.Working = true;
        _ai.IsEnabled = false;
        _status.Text = "";
        var file = pic.File;
        RenderVersions(pic);
        try
        {
            var dir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(pic.Shown)!, "marked");
            System.IO.Directory.CreateDirectory(dir);
            var marked = System.IO.Path.Combine(dir, Guid.NewGuid().ToString("N")[..8] + ".png");
            using (var stream = await RenderAsync(pic))
            using (var output = System.IO.File.Create(marked))
                await stream.AsStreamForRead().CopyToAsync(output);
            var (path, note, error) = await AppHost.Instance.EditImageAsync(pic.Shown!, marked, Marks(pic), CancellationToken.None);
            if (path is null) { Fail(error ?? "The AI made no picture"); return; }
            var list = pic.Versions[file.Id];
            var at = DateTimeOffset.Now;
            var title = $"Version {list.Count}";
            path = Kept.Add(file.Id, path, title, note, at); // kept with the picture for next time
            list.Add(new Version(path, title, note, at));
            if (ReferenceEquals(file, pic.File)) ShowPath(pic, path); // still on that picture: show the new one
        }
        catch (Exception ex) { Fail(ex.Message); }
        finally
        {
            pic.Working = false;
            RenderVersions(pic);
            if (ReferenceEquals(Current, pic)) _ai.IsEnabled = true;
        }
    }

    /// <summary>
    /// An AI error: in red in the toolbar, where it stays until the next button, and in the notification bell, so
    /// it is seen even when the viewer is closed or behind the app by then.
    /// </summary>
    private void Fail(string message, bool bell = true)
    {
        _status.Text = message;
        _status.Foreground = Theme.B(Theme.Current.Critical);
        _status.Opacity = 1;
        if (!bell) return;
        Log.Write("image AI: " + message);
        Toasts.Keep("Image AI failed", message, null);
    }

    /// <summary>
    /// The versions card over the picture's top-right corner: a header with the count (click folds it) and the
    /// versions two to a row, each a preview with its title, the model's note and when. Hidden until the AI made one.
    /// </summary>
    private void RenderVersions(Pic pic)
    {
        var list = pic.Mine;
        if (list.Count < 2 && !pic.Working) { pic.VersionsHost.Child = null; return; }
        var count = new Border
        {
            Background = Theme.Soft(Theme.Current.Accent),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 1, 8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = Math.Max(0, list.Count - 1).ToString(), FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Theme.B(Theme.Current.Accent) },
        };
        var head = new Grid { Padding = new Thickness(16, 12, 12, 12) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children = { new TextBlock { Text = "AI VERSIONS", FontSize = 12.5, FontWeight = FontWeights.SemiBold, CharacterSpacing = 60, VerticalAlignment = VerticalAlignment.Center }, count },
        });
        var chevron = new FontIcon { Glyph = pic.Collapsed ? "" : "", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(chevron, 1);
        head.Children.Add(chevron);
        var headBox = new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Child = head, CornerRadius = new CornerRadius(10, 10, 0, 0) };
        Pressable(headBox, () => { pic.Collapsed = !pic.Collapsed; RenderVersions(pic); });

        var body = new StackPanel();
        body.Children.Add(headBox);
        if (!pic.Collapsed)
        {
            var grid = new Grid { ColumnSpacing = 10, RowSpacing = 10, Padding = new Thickness(12, 0, 12, 12) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            var cards = list.AsEnumerable().Reverse().Select(v => (UIElement)VersionCard(pic, v)).ToList(); // newest first
            if (pic.Working) cards.Insert(0, WorkingCard());
            for (var i = 0; i < cards.Count; i++)
            {
                if (i % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow((FrameworkElement)cards[i], i / 2);
                Grid.SetColumn((FrameworkElement)cards[i], i % 2);
                grid.Children.Add(cards[i]);
            }
            body.Children.Add(new ScrollViewer { Content = grid, MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        }
        pic.VersionsHost.Child = new Border
        {
            Background = Brush("CrewPageBackground"),
            BorderBrush = Theme.B(Theme.Current.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Width = 336,
            Child = body,
        };
    }

    private Border VersionCard(Pic pic, Version v)
    {
        var on = v.Path == pic.Shown;
        var thumb = new Image
        {
            Source = new BitmapImage(new Uri(v.Path)) { DecodePixelWidth = 300 },
            Stretch = Stretch.UniformToFill,
            VerticalAlignment = VerticalAlignment.Top,
        };
        var note = new TextBlock { Text = v.Note ?? "", FontSize = 12, Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis };
        if (string.IsNullOrWhiteSpace(v.Note)) note.Visibility = Visibility.Collapsed;
        var text = new StackPanel
        {
            Padding = new Thickness(10, 8, 10, 10),
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = v.Title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                note,
                new TextBlock { Text = Ago(v.At), FontSize = 12, Opacity = 0.6 },
            },
        };
        var stack = new StackPanel { Children = { new Border { Height = 90, Child = thumb, CornerRadius = new CornerRadius(9, 9, 0, 0) }, text } };
        var card = new Border
        {
            Background = Brush("CrewChipBackground"),
            BorderBrush = on ? Theme.B(Theme.Current.Accent) : Theme.B(Theme.Current.Border),
            BorderThickness = new Thickness(on ? 2 : 1),
            CornerRadius = new CornerRadius(10),
            Child = stack,
        };
        Pressable(card, () => ShowPath(pic, v.Path));
        return card;
    }

    private static Border WorkingCard() => new()
    {
        Background = Brush("CrewChipBackground"),
        BorderBrush = Theme.B(Theme.Current.Border),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(10),
        Child = new StackPanel
        {
            Children =
            {
                new Border { Height = 90, CornerRadius = new CornerRadius(9, 9, 0, 0), Child = Bone(0, 90, 0) },
                new StackPanel { Padding = new Thickness(10, 8, 10, 10), Spacing = 6, Children = { Bone(90, 12), Bone(60, 10) } },
            },
        },
    };

    private static string Ago(DateTimeOffset at)
    {
        var d = DateTimeOffset.Now - at;
        return d.TotalMinutes < 1 ? "just now" : d.TotalHours < 1 ? $"{(int)d.TotalMinutes}m ago" : d.TotalDays < 1 ? $"{(int)d.TotalHours}h ago" : at.ToString("d MMM");
    }

    /// <summary>Zooms so the whole picture fits (never above 100%).</summary>
    private static void Fit(Pic pic)
    {
        if (double.IsNaN(pic.Stage.Width) || pic.Stage.Width <= 0 || pic.Scroll.ActualWidth <= 0) return;
        var zoom = (float)Math.Min(1, Math.Min((pic.Scroll.ActualWidth - 24) / pic.Stage.Width, (pic.Scroll.ActualHeight - 24) / pic.Stage.Height));
        pic.Fitting = true;
        pic.Scroll.ChangeView(0, 0, Math.Max(zoom, 0.1f), disableAnimation: true);
        pic.Fitting = false;
        pic.UserZoomed = false;
    }

    private void ToggleFullScreen()
    {
        var full = _window.AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;
        _window.AppWindow.SetPresenter(full ? AppWindowPresenterKind.Default : AppWindowPresenterKind.FullScreen);
        if (_fullButton.Content is FontIcon icon) icon.Glyph = full ? "" : "";
    }

    /// <summary>Picks a tool; its button stays lit while it is on (no hint text).</summary>
    private void Use(Tool tool)
    {
        _tool = tool;
        Select(_markerButton, tool == Tool.Marker);
        Select(_textButton, tool == Tool.Text);
    }

    private static void Select(Button b, bool on) =>
        b.Background = on ? Theme.Soft(Theme.Current.Accent) : new SolidColorBrush(Microsoft.UI.Colors.Transparent);

    private void PaintColors()
    {
        foreach (var dot in _colors.Children.OfType<Button>())
            dot.BorderBrush = ((SolidColorBrush)dot.Background).Color == _color ? Theme.B(Theme.Current.Text1) : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    /// <summary>Sizes on screen stay the same at any zoom: marks are made in picture pixels.</summary>
    private static double Scaled(Pic pic, double screen) => screen / Math.Max(pic.Scroll.ZoomFactor, 0.1);

    private void InkPressed(Pic pic, PointerRoutedEventArgs e)
    {
        var at = e.GetCurrentPoint(pic.Ink).Position;
        if (_tool == Tool.Marker)
        {
            _stroke = new Polyline
            {
                Stroke = new SolidColorBrush(_color),
                StrokeThickness = Scaled(pic, 4),
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
            };
            _stroke.Points.Add(at);
            pic.Ink.Children.Add(_stroke);
            pic.Ink.CapturePointer(e.Pointer);
            e.Handled = true;
        }
        else if (_tool == Tool.Text)
        {
            var shade = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0, 0, 0)); // not a theme colour: the text's backing, part of the picture's copy
            var box = new TextBox
            {
                FontSize = Scaled(pic, 22),
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(_color),
                Background = shade,
                BorderThickness = new Thickness(0),
                MinWidth = Scaled(pic, 40),
                Padding = new Thickness(Scaled(pic, 6), Scaled(pic, 2), Scaled(pic, 6), Scaled(pic, 2)),
                PlaceholderText = "Text",
            };
            // The control's own focus look would show in a copy: keep it plain.
            box.Resources["TextControlBackgroundFocused"] = shade;
            box.Resources["TextControlBackgroundPointerOver"] = shade;
            box.Resources["TextControlForegroundFocused"] = new SolidColorBrush(_color);
            box.Resources["TextControlBorderBrushFocused"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            Canvas.SetLeft(box, at.X);
            Canvas.SetTop(box, at.Y);
            box.LostFocus += (_, _) => { if (box.Text.Trim().Length == 0) pic.Ink.Children.Remove(box); };
            box.KeyDown += (_, k) => { if (k.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Escape) { k.Handled = true; pic.Scroll.Focus(FocusState.Programmatic); } };
            pic.Ink.Children.Add(box);
            box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
            e.Handled = true;
        }
    }

    private void InkMoved(Pic pic, PointerRoutedEventArgs e)
    {
        if (_stroke is null) return;
        foreach (var p in e.GetIntermediatePoints(pic.Ink).Reverse()) _stroke.Points.Add(p.Position);
    }

    /// <summary>The marks on the picture, in its pixels: each stroke's points and each note's text and corner.</summary>
    private static List<Crew.Core.Ai.ImageMark> Marks(Pic pic)
    {
        var marks = new List<Crew.Core.Ai.ImageMark>();
        foreach (var child in pic.Ink.Children)
            if (child is Polyline line && line.Points.Count > 0)
                marks.Add(new(line.Points.Select(p => (p.X, p.Y)).ToList()));
            else if (child is TextBox box && box.Text.Trim().Length > 0)
                marks.Add(new([(Canvas.GetLeft(box), Canvas.GetTop(box))], box.Text));
        return marks;
    }

    /// <summary>The picture with its marks, at the picture's size, as PNG.</summary>
    private static async Task<InMemoryRandomAccessStream> RenderAsync(Pic pic)
    {
        pic.Scroll.Focus(FocusState.Programmatic); // finish a label being typed (no caret in the copy)
        var rtb = new RenderTargetBitmap();
        await rtb.RenderAsync(pic.Stage);
        var pixels = await rtb.GetPixelsAsync();
        var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)rtb.PixelWidth, (uint)rtb.PixelHeight, 96, 96, System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(pixels));
        await encoder.FlushAsync();
        stream.Seek(0);
        return stream;
    }

    private async Task CopyAsync()
    {
        if (Current is not { } pic) return;
        try
        {
            var stream = await RenderAsync(pic);
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
            _status.Foreground = Theme.B(Theme.Current.Text1);
            _status.Text = "✓ Copied";
        }
        catch (Exception ex) { _status.Text = "Couldn't copy: " + ex.Message; }
    }

    /// <summary>
    /// Post: the picture on screen (with its marks, or the AI version shown) goes to the issue as a new comment,
    /// uploaded as an attachment and shown inside the comment.
    /// </summary>
    private async Task PostAsync()
    {
        if (Current is not { } pic || pic.Shown is null || pic.IssueKey is not { } key) return;
        _post.IsEnabled = false;
        _status.Foreground = Theme.B(Theme.Current.Text2);
        _status.Text = "Posting…";
        try
        {
            byte[] data;
            using (var stream = await RenderAsync(pic))
            using (var memory = new MemoryStream())
            {
                await stream.AsStreamForRead().CopyToAsync(memory);
                data = memory.ToArray();
            }
            var name = System.IO.Path.GetFileNameWithoutExtension(pic.File.FileName) + (pic.Mine.Count > 0 && pic.Shown != pic.Mine[0].Path ? "-ai" : "-marked") + ".png";
            var posted = await AppHost.Instance.PostCommentAsync(key, "", CancellationToken.None, [new UploadFile(name, data, "image/png")]);
            _status.Foreground = Theme.B(Theme.Current.Text2);
            _status.Text = $"✓ Posted on {posted.IssueKey}";
        }
        catch (Exception ex) { Fail("Couldn't post it: " + ex.Message, bell: false); }
        finally { _post.IsEnabled = true; }
    }

    private async Task SaveAsync()
    {
        if (Current is not { } pic) return;
        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = System.IO.Path.GetFileNameWithoutExtension(pic.File.FileName) + "-marked" };
            picker.FileTypeChoices.Add("PNG image", [".png"]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(_window));
            if (await picker.PickSaveFileAsync() is not { } file) return;
            using var stream = await RenderAsync(pic);
            using var output = await file.OpenAsync(Windows.Storage.FileAccessMode.ReadWrite);
            output.Size = 0;
            await RandomAccessStream.CopyAsync(stream, output);
            _status.Foreground = Theme.B(Theme.Current.Text1);
            _status.Text = "✓ Saved " + file.Name;
        }
        catch (Exception ex) { _status.Text = "Couldn't save: " + ex.Message; }
    }
}
