using System.Windows;
using PcTuner.Core;
using PcTuner.Core.Health;

namespace PcTuner.App;

/// <summary>
/// The health view: things that are not working as they should, from the collector's notebook. It reports and
/// suggests; it changes nothing.
/// </summary>
public partial class MainWindow
{
    private readonly Dictionary<string, IssueRow> _issueRows = [];
    private HealthInfo? _health;
    private bool _healthEverything;

    private void ShowHealthView(object sender, RoutedEventArgs e) => ShowView(View.Health);

    private void HealthScopePicked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized) return;
        _healthEverything = HealthAll.IsChecked == true;
        ShowHealth();
    }

    /// <summary>Keeps the newest list, whichever view is showing, and the count on the tab.</summary>
    private void TakeHealth(Snapshot s)
    {
        if (s.Health is null) return; // sent when it changes and every few seconds, not every time
        _health = s.Health;
        var now = s.Time;
        int serious = _health.Issues.Count(i => i.IsRecentAt(now) && i.Severity >= Severity.Warning);
        HealthTab.Content = serious > 0 ? $"Health  {serious}" : "Health";
        if (_view == View.Health) ShowHealth();
    }

    private void ShowHealth()
    {
        if (_health is not { } health) return;
        var now = _latest?.Time ?? DateTimeOffset.Now;
        var recent = health.Issues.Where(i => i.IsRecentAt(now)).ToList();
        int serious = recent.Count(i => i.Severity >= Severity.Warning);
        int minor = recent.Count - serious;

        HealthTitle.Text = serious switch
        {
            0 => "Nothing serious in the last 24 hours",
            1 => "1 thing is not working properly",
            _ => $"{serious} things are not working properly",
        };
        HealthDetail.Text = $"{(minor == 0 ? "No" : minor)} smaller {(minor == 1 ? "thing" : "things")} noted in the last 24 hours, {health.Issues.Count} in all.";
        HealthWatching.Text = $"Watching since {health.WatchingSince.LocalDateTime:d MMM HH:mm}: Windows' error logs, services, devices, programs that keep restarting, and slow leaks. "
            + "Programs that fail without Windows noticing are only caught while PcTuner is running.";

        var shown = _healthEverything ? health.Issues : recent;
        foreach (var gone in _issueRows.Keys.Where(id => !shown.Exists(i => i.Id == id)).ToList()) _issueRows.Remove(gone);
        foreach (var issue in shown)
        {
            if (!_issueRows.TryGetValue(issue.Id, out var row)) _issueRows[issue.Id] = row = new IssueRow();
            row.Update(issue, now);
        }
        Issues.Sync(shown.ConvertAll(i => i.Id), id => Present(_issueRows[id], "IssueTemplate"));
        NoIssues.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
