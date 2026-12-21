using Crew.App.Services;
using Crew.Core.Git;
using Crew.Core.Handlers;
using Microsoft.UI.Xaml;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

/// <summary>
/// What a file viewer in the Files tabs asks of the page (crew-handler.js): write its own file's bytes (a comment kept
/// in a .figcraft), a file beside it named after it (a .fig's comments), an export where the user picks, and Ask
/// Claude with a request in the box (not sent). A viewer writes only what its meta.json's "writes" declares
/// (<see cref="ViewerWrites.Allows"/>: "self" its file, "sidecar" the file beside it); a refusal is logged, without the
/// content. Every write is whole (<see cref="ViewerWrites.WriteAtomic(string, byte[])"/>) and goes only to the tab's own
/// file or the file beside it; the tab keeps the new stamp, so the folder's watcher doesn't read it again.
/// </summary>
internal sealed partial class GitPage
{
    private void ViewerRequestsIn()
    {
        _fileCode.ViewerSaveBytes += (req, key, bytes) => _ = ViewerSaveBytesAsync(req, key, bytes);
        _fileCode.ViewerSidecar += (req, key, suffix, text) => _ = ViewerSidecarAsync(req, key, suffix, text);
        _fileCode.ViewerSaveAs += (req, name, bytes) => _ = ViewerSaveAsAsync(req, name, bytes);
        _fileCode.ViewerAsk += ViewerAsk;
    }

    /// <summary>The Crew user's name, a comment's author: Microsoft's, else Jira's, else Windows'.</summary>
    private string ViewerUser()
    {
        var jira = _host.Settings.Me()?.DisplayName ?? _host.Settings.MyDisplayName;
        return TeamsClock.Instance.MyName ?? (jira is { Length: > 0 } && jira != "You" ? jira : Environment.UserName);
    }

    /// <summary>A viewer's tab (an open file of a repo, not a diff), by the page's key for it.</summary>
    private FileTab? ViewerTab(string key) => TabOf(key) is { IsFile: true, Viewer: not null } t ? t : null;

    /// <summary>A write the tab's viewer didn't declare: logged (no content), and why for the page.</summary>
    private static string ViewerRefused(FileTab t, string kind)
    {
        Log.Write(ViewerWrites.RefusedLine(t.Viewer?.Slug, kind, t.Path));
        return ViewerWrites.Refused(kind);
    }

    private async Task ViewerSaveBytesAsync(int req, string key, byte[] bytes)
    {
        string? error = null;
        try
        {
            if (ViewerTab(key) is not { } t) { error = "That file isn't open any more."; return; }
            if (!ViewerWrites.Allows(t.Viewer, ViewerWrites.Self)) { error = ViewerRefused(t, ViewerWrites.Self); return; }
            if (ViewerWrites.Refuse(bytes.LongLength) is { } why) { error = why; return; }
            var full = RepoFileOps.Full(t.Repo, t.Path);
            if (!File.Exists(full)) { error = $"{RepoFileOps.NameOf(t.Path)} isn't in the folder any more."; return; }
            await Task.Run(() => ViewerWrites.WriteAtomic(full, bytes));
            // The page has the file as written: the watcher's read finds the same stamp and leaves it.
            (t.Stamp, t.Size) = (File.GetLastWriteTimeUtc(full), bytes.LongLength);
            if (t.Repo == _repo) _ = LoadDirAsync(); // its status letter
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = "Couldn't save: " + First(ex.Message);
        }
        finally
        {
            _fileCode.ViewerReply(req, error is null, error);
        }
    }

    private async Task ViewerSidecarAsync(int req, string key, string suffix, string text)
    {
        string? error = null;
        try
        {
            if (ViewerTab(key) is not { } t) { error = "That file isn't open any more."; return; }
            if (!ViewerWrites.Allows(t.Viewer, ViewerWrites.Sidecar)) { error = ViewerRefused(t, ViewerWrites.Sidecar); return; }
            if (text.Length > ViewerWrites.MaxSidecarChars) { error = "That's too big to save here."; return; }
            var full = RepoFileOps.Full(t.Repo, t.Path);
            if (ViewerWrites.SidecarOf(full, suffix) is not { } side) { error = "Not a file name."; return; }
            await Task.Run(() => ViewerWrites.WriteAtomic(side, text));
            if (t.Repo == _repo) _ = LoadDirAsync(); // the new file shows in the tree
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = "Couldn't save: " + First(ex.Message);
        }
        finally
        {
            _fileCode.ViewerReply(req, error is null, error);
        }
    }

    private async Task ViewerSaveAsAsync(int req, string name, byte[] bytes)
    {
        string? error = null, saved = null;
        try
        {
            if (ViewerWrites.Refuse(bytes.LongLength) is { } why) { error = why; return; }
            var file = ViewerWrites.SafeName(name);
            var ext = System.IO.Path.GetExtension(file);
            var picker = new Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = System.IO.Path.GetFileNameWithoutExtension(file) };
            picker.FileTypeChoices.Add(ext.Length > 1 ? ext[1..].ToUpperInvariant() : "File", [ext.Length > 1 ? ext : ".bin"]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
            if (await picker.PickSaveFileAsync() is not { } target) return; // cancelled: ok, not saved
            await Windows.Storage.FileIO.WriteBytesAsync(target, bytes);
            saved = target.Name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            error = "Couldn't save: " + First(ex.Message);
        }
        finally
        {
            _fileCode.ViewerReply(req, error is null, error, saved is not null, saved);
        }
    }

    /// <summary>A viewer's Ask Claude: the request goes in the box (after what's typed there), for the user to read and send.</summary>
    private void ViewerAsk(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || _repo.Length == 0) return;
        if (_aiFolded) { FoldAssistant(false); AiFolded.Save(0); }
        _dropFile = null; // the file on screen goes on the box's chip
        ShowAskContext();
        _ask.Input.Text = _ask.Input.Text.Trim().Length == 0 ? text : _ask.Input.Text.TrimEnd() + "\n\n" + text;
        _ask.Input.SelectionStart = _ask.Input.Text.Length;
        _ask.Focus();
    }
}
