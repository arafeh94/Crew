using Crew.App.Services;
using Crew.Core.Settings;
using Microsoft.UI.Xaml.Controls;
using static Crew.App.Views.WindowHelpers;

namespace Crew.App.Views;

public sealed partial class SettingsPage
{
    /// <summary>
    /// Settings → General → Backup: Export picks a folder (Windows' folder picker) and writes the saved settings there
    /// as crew-settings-&lt;date&gt;.json (SettingsExport), never over another file. It holds the Jeff key, so the toast
    /// says to keep it private.
    /// </summary>
    private SettingRow ExportRow()
    {
        var export = CrewButton("", "Export");
        export.Click += async (_, _) => await ExportAsync(export);
        return SRow("Export settings",
            "Your saved settings in one file, in the folder you pick: everything but the Jira token, Relay key and Teams sign-in. It includes your Jeff key.",
            export);
    }

    private async Task ExportAsync(Button anchor)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FolderPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainHwnd);
            if (await picker.PickSingleFolderAsync() is not { } folder) return;

            var now = DateTimeOffset.Now;
            var icons = Path.Combine(Paths.LocalState, "status-icons.json");
            var jeff = _host.Secrets.Get(SecretNames.Jeff);
            var json = await Task.Run(() => SettingsExport.Build(_host.SettingsStore.Load(), File.Exists(icons) ? File.ReadAllText(icons) : null, jeff, now));
            var file = await folder.CreateFileAsync(SettingsExport.FileName(now), Windows.Storage.CreationCollisionOption.GenerateUniqueName);
            await Windows.Storage.FileIO.WriteTextAsync(file, json);
            Toast(anchor, $"Exported to {file.Path}" + (jeff is null ? "" : ". It holds your Jeff key: keep it private."));
        }
        catch (Exception ex)
        {
            Log.Write("settings export: " + ex.Message);
            Toast(anchor, "Couldn't export: " + ex.Message, error: true);
        }
    }
}
