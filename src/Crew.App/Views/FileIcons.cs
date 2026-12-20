using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// A file's icon by its type, as an IDE's file icons: the languages and documents people know by their mark get a
/// letter badge in their colour (Py, JS, TS, TSX, &lt;&gt;, PDF, W, P, X, J2: Segoe has no such marks), the rest a
/// Segoe Fluent glyph in the colour that tells the type at a glance. All colours are the theme's. The one icon for a
/// file everywhere: the Files tree, the changed-file rows, the tabs and the search results.
/// </summary>
internal static class FileIcons
{
    /// <summary>The width every file icon takes, badge or glyph, so names line up.</summary>
    public const double Width = 20;

    public static FrameworkElement Icon(string path, double size = 13)
    {
        FrameworkElement mark = BadgeOf(path) is var (text, color)
            ? Badge(text, color, size)
            : new FontIcon { Glyph = Glyph(path), FontSize = size, Foreground = Theme.B(Tint(path)), VerticalAlignment = VerticalAlignment.Center };
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        return new Grid { Width = Width, VerticalAlignment = VerticalAlignment.Center, Children = { mark } };
    }

    /// <summary>
    /// A badge of one to three letters on a soft round-cornered tile of <paramref name="color"/> (a file type's, or the
    /// search's C for a class and f for a function; <paramref name="round"/>: a circle).
    /// </summary>
    public static Border Badge(string text, string color, double size = 13, bool round = false)
    {
        var height = size + 4;
        var wide = text.Length >= 3;
        return new Border
        {
            Width = round ? height : wide ? height + 3 : height,
            Height = height,
            CornerRadius = new CornerRadius(round ? height / 2 : 4),
            Background = Theme.Soft(color),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = wide ? size * 0.56 : size * 0.68,
                FontWeight = FontWeights.Bold,
                CharacterSpacing = wide ? -40 : 0,
                Foreground = Theme.B(color),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    /// <summary>The letters and colour of a type that shows a badge, or null for one that shows a glyph.</summary>
    public static (string Text, string Color)? BadgeOf(string path)
    {
        var p = Theme.Current;
        return System.IO.Path.GetExtension(RepoFileOps.NameOf(path)).ToLowerInvariant() switch
        {
            ".py" or ".pyi" or ".pyw" => ("Py", p.InfoText),
            ".js" or ".mjs" or ".cjs" => ("JS", p.WarningText),
            ".jsx" => ("JSX", p.WarningText),
            ".ts" or ".mts" or ".cts" => ("TS", p.AccentText),
            ".tsx" => ("TSX", p.AccentText),
            ".html" or ".htm" or ".xhtml" => ("<>", p.CriticalText),
            ".pdf" => ("PDF", p.CriticalText),
            ".doc" or ".docx" or ".odt" or ".rtf" => ("W", p.InfoText),
            ".ppt" or ".pptx" or ".odp" => ("P", p.CriticalText),
            ".xls" or ".xlsx" or ".ods" or ".csv" or ".tsv" => ("X", p.SuccessText),
            ".j2" or ".jinja" or ".jinja2" => ("J2", p.ReviewText),
            _ => null,
        };
    }

    /// <summary>A file's glyph by its kind: code, document, picture, sound, video, archive, data … (a badge's type too).</summary>
    public static string Glyph(string path)
    {
        var name = RepoFileOps.NameOf(path).ToLowerInvariant();
        var ext = System.IO.Path.GetExtension(name);
        if (name is "dockerfile" or "makefile" or ".gitignore" or ".gitattributes" or ".editorconfig" || name.StartsWith(".env")) return "\uE713";
        return ext switch
        {
            ".md" or ".markdown" or ".txt" or ".rst" or ".adoc" or ".doc" or ".docx" or ".odt" or ".rtf" => "\uE8A5",
            ".pdf" => "\uEA90",
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".ico" or ".svg" or ".tif" or ".tiff" or ".avif" => "\uEB9F",
            ".mp3" or ".wav" or ".ogg" or ".flac" or ".m4a" or ".aac" => "\uE8D6",
            ".mp4" or ".webm" or ".mov" or ".mkv" or ".avi" => "\uE714",
            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".tgz" or ".nupkg" or ".jar" => "\uF012",
            ".csv" or ".tsv" or ".xlsx" or ".xls" or ".ods" => "\uE80A",
            ".ppt" or ".pptx" or ".odp" => "\uE8A1",
            ".json" or ".yaml" or ".yml" or ".toml" or ".xml" or ".ini" or ".cfg" or ".conf" or ".config" or ".props" or ".csproj" or ".sln" => "\uE713",
            ".ttf" or ".otf" or ".woff" or ".woff2" => "\uE8D2",
            ".html" or ".htm" => "\uE774",
            ".exe" or ".dll" or ".so" or ".dylib" or ".bin" => "\uE7B8",
            ".sh" or ".bash" or ".zsh" or ".ps1" or ".psm1" or ".bat" or ".cmd" => "\uE756",
            "" => "\uE8A5",
            _ => "\uE943",
        };
    }

    /// <summary>A glyph's colour, from the theme, by the file's type (a badge's is its own).</summary>
    public static string Tint(string path)
    {
        if (BadgeOf(path) is var (_, color)) return color;
        var p = Theme.Current;
        var name = RepoFileOps.NameOf(path).ToLowerInvariant();
        var ext = System.IO.Path.GetExtension(name);
        if (name is "dockerfile" or "makefile") return p.InfoText;
        if (name.StartsWith('.')) return p.Text3;
        return ext switch
        {
            ".ipynb" => p.InfoText,
            ".vue" or ".svelte" => p.WarningText,
            ".css" or ".scss" or ".sass" or ".less" => p.CriticalText,
            ".json" or ".yaml" or ".yml" or ".toml" or ".xml" or ".ini" or ".cfg" or ".conf" or ".config" or ".props" or ".csproj" or ".sln" or ".lock" => p.AccentText,
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".ico" or ".svg" or ".tif" or ".tiff" or ".avif"
                or ".sh" or ".bash" or ".zsh" or ".ps1" or ".psm1" or ".bat" or ".cmd" => p.SuccessText,
            ".md" or ".markdown" or ".txt" or ".rst" or ".adoc" or "" => p.Text2,
            ".mp3" or ".wav" or ".ogg" or ".flac" or ".m4a" or ".aac" or ".mp4" or ".webm" or ".mov" or ".mkv" or ".avi"
                or ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".tgz" or ".nupkg" or ".jar" => p.ReviewText,
            ".ttf" or ".otf" or ".woff" or ".woff2" or ".exe" or ".dll" or ".so" or ".dylib" or ".bin" => p.Text3,
            _ => p.ReviewText,
        };
    }
}
