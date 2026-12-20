using Crew.App.Services;
using Crew.Core.Git;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// A file's icon by its type (Segoe Fluent) and the theme colour that tells the type at a glance, as an IDE's file
/// icons do: Python blue, JavaScript and TypeScript amber, other code purple, web pages red, data and settings in the
/// accent, pictures and tables green. The one icon for a file everywhere: the Files tree, the changed-file rows, the
/// tabs and the search results.
/// </summary>
internal static class FileIcons
{
    public static FontIcon Icon(string path, double size = 13) => new()
    {
        Glyph = Glyph(path),
        FontSize = size,
        Foreground = Theme.B(Tint(path)),
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>A file's icon by its kind: code, document, picture, sound, video, archive, data …</summary>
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
            ".json" or ".yaml" or ".yml" or ".toml" or ".xml" or ".ini" or ".cfg" or ".conf" or ".config" or ".props" or ".csproj" or ".sln" => "\uE713",
            ".ttf" or ".otf" or ".woff" or ".woff2" => "\uE8D2",
            ".html" or ".htm" => "\uE774",
            ".exe" or ".dll" or ".so" or ".dylib" or ".bin" => "\uE7B8",
            ".sh" or ".bash" or ".zsh" or ".ps1" or ".psm1" or ".bat" or ".cmd" => "\uE756",
            "" => "\uE8A5",
            _ => "\uE943",
        };
    }

    /// <summary>The icon's colour, from the theme, by the file's type.</summary>
    public static string Tint(string path)
    {
        var p = Theme.Current;
        var name = RepoFileOps.NameOf(path).ToLowerInvariant();
        var ext = System.IO.Path.GetExtension(name);
        if (name is "dockerfile" or "makefile") return p.InfoText;
        if (name.StartsWith('.')) return p.Text3;
        return ext switch
        {
            ".py" or ".pyi" or ".pyw" or ".ipynb" => p.InfoText,
            ".js" or ".jsx" or ".mjs" or ".cjs" or ".ts" or ".tsx" or ".vue" or ".svelte" => p.WarningText,
            ".html" or ".htm" or ".css" or ".scss" or ".sass" or ".less" or ".pdf" => p.CriticalText,
            ".json" or ".yaml" or ".yml" or ".toml" or ".xml" or ".ini" or ".cfg" or ".conf" or ".config" or ".props" or ".csproj" or ".sln" or ".lock" => p.AccentText,
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".ico" or ".svg" or ".tif" or ".tiff" or ".avif"
                or ".csv" or ".tsv" or ".xlsx" or ".xls" or ".ods" or ".sh" or ".bash" or ".zsh" or ".ps1" or ".psm1" or ".bat" or ".cmd" => p.SuccessText,
            ".md" or ".markdown" or ".txt" or ".rst" or ".adoc" or ".doc" or ".docx" or ".odt" or ".rtf" or "" => p.Text2,
            ".mp3" or ".wav" or ".ogg" or ".flac" or ".m4a" or ".aac" or ".mp4" or ".webm" or ".mov" or ".mkv" or ".avi"
                or ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".tgz" or ".nupkg" or ".jar" => p.ReviewText,
            ".ttf" or ".otf" or ".woff" or ".woff2" or ".exe" or ".dll" or ".so" or ".dylib" or ".bin" => p.Text3,
            _ => p.ReviewText,
        };
    }
}
