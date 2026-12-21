using Crew.App.Services;
using Microsoft.UI.Xaml.Controls;

namespace Crew.App.Views;

/// <summary>
/// SQL results tabs: one per run configuration of a .sql file (<see cref="SqlResultsView"/>), opened in the bottom panel
/// beside the terminals; a run again shows its results in the same tab, in place. Its icon has the database's
/// environment colour (Prod red). Not kept across restarts.
/// </summary>
public sealed partial class MainWindow
{
    private readonly Dictionary<TabViewItem, SqlResultsView> _sqlTabs = [];

    internal void RunSql(SqlJob job)
    {
        var tag = "sql:" + job.Id;
        var item = _tabs.TabItems.OfType<TabViewItem>().FirstOrDefault(t => t.Tag as string == tag);
        if (item is null || !_sqlTabs.TryGetValue(item, out var view))
        {
            view = new SqlResultsView { JumpTo = (j, line) => { OpenGitTab(); j.Jump?.Invoke(line); } };
            item = new TabViewItem
            {
                Header = TabTitle(job.Title),
                Tag = tag,
                IconSource = SqlIcon(job),
                Content = Opening(Page(view.Root)),
            };
            _sqlTabs[item] = view;
            _tabs.TabItems.Add(item);
            DockTab(item);
        }
        else
        {
            item.Header = TabTitle(job.Title);
            item.IconSource = SqlIcon(job);
        }
        _tabs.SelectedItem = item; // in the bottom panel when docked
        view.Start(job);
    }

    private static IconSource SqlIcon(SqlJob job) => new FontIconSource
    {
        Glyph = SqlResultsView.Glyph,
        Foreground = job.Connection.Environment.Length > 0 ? Theme.B(SqlResultsView.EnvColor(job.Connection.Environment)) : null,
    };

    /// <summary>Before a tab closes: a SQL run on its way stops. True: it may close.</summary>
    private bool CloseSqlTab(TabViewItem tab)
    {
        if (_sqlTabs.Remove(tab, out var view)) view.Close();
        return true;
    }

    /// <summary>The window goes (a theme change makes a new one): runs on their way stop; their tabs aren't brought back.</summary>
    private void DetachSql()
    {
        foreach (var view in _sqlTabs.Values) view.Close();
        _sqlTabs.Clear();
    }
}
