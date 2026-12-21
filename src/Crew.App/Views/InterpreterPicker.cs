using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// Picking what runs code (a Python interpreter, a node runner): the choices found (the project's venvs, PATH's), the
/// one set even when it isn't among them, and Browse for any program. A run configuration's Interpreter / Runner and
/// Project settings' defaults are this one picker. Also the file and folder pickers and the Browse button they share.
/// </summary>
internal static class InterpreterPicker
{
    /// <summary>What can run a node file: a run configuration's Runner and Project settings' default offer these.</summary>
    public static readonly IReadOnlyList<SearchPicker.Choice> NodeRunners =
        [new("node", "node", Sub: "Node.js"), new("tsx", "tsx", Sub: "TypeScript, through npx")];

    /// <summary>
    /// The picker: <paramref name="found"/> gives the choices (read each time it's refilled), <paramref name="current"/>
    /// the value set ("" picks a choice tagged "", an Auto), <paramref name="set"/> gets a pick or a browsed program.
    /// Refresh fills it again (call it after the found list is read, and to show the value again). <paramref name="looking"/>:
    /// true while the found list is still being read (a skeleton row where its choices will show).
    /// </summary>
    public static (UIElement Root, Action Refresh) Create(string glyph, string fallback, Func<List<SearchPicker.Choice>> found, Func<string> current, Action<string> set,
        Func<bool>? looking = null)
    {
        var picker = new SearchPicker(glyph, "Search") { Placeholder = fallback, GroupInLabel = false, MoreCloses = true };
        void Refresh()
        {
            picker.Loading(looking?.Invoke() == true);
            var list = found();
            var now = current().Trim();
            if (now.Length > 0 && list.All(x => !x.Tag.Equals(now, StringComparison.OrdinalIgnoreCase)))
                list.Insert(0, new SearchPicker.Choice(now, Name(now, fallback), Sub: now));
            picker.Set(list, now);
        }
        picker.Changed += tag => set(tag);
        picker.More = ("Browse", async () =>
        {
            if (await PickFileAsync([".exe", ".cmd", ".bat"]) is not { } path) return;
            set(path);
            Refresh();
        });
        Refresh();
        return (picker.Root, Refresh);
    }

    /// <summary>A program's short name: a venv's folder (.venv), else the file's name without .exe.</summary>
    public static string Name(string program, string fallback)
    {
        var p = program.Trim();
        if (p.Length == 0) return fallback;
        var dir = Path.GetDirectoryName(p);
        if (dir is { Length: > 0 } && Path.GetFileName(dir) is "Scripts" or "bin" && Path.GetFileName(Path.GetDirectoryName(dir)) is { Length: > 0 } venv) return venv;
        return Path.GetFileNameWithoutExtension(p);
    }

    /// <summary>A small folder button that runs <paramref name="pick"/> (a form's Browse beside its box): a <see cref="ToolButton"/>.</summary>
    public static Button BrowseButton(string name, Func<Task> pick)
    {
        var b = ToolButton("\uE838", name);
        b.VerticalAlignment = VerticalAlignment.Center;
        b.Click += async (_, _) => await pick();
        return b;
    }

    public static async Task<string?> PickFileAsync(IReadOnlyList<string> types)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
        foreach (var t in types) picker.FileTypeFilter.Add(t);
        try { return (await picker.PickSingleFileAsync())?.Path; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { return null; }
    }

    public static async Task<string?> PickFolderAsync()
    {
        var picker = new Windows.Storage.Pickers.FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
        picker.FileTypeFilter.Add("*");
        try { return (await picker.PickSingleFolderAsync())?.Path; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { return null; }
    }
}
