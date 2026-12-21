using System.Windows;
using System.Windows.Controls;
using PcTuner.Core;
using PcTuner.Core.Fixes;
using PcTuner.Core.Store;

namespace PcTuner.App;

/// <summary>
/// The list of changes in the setup view: what PcTuner has changed (with undo), what it could change, what
/// it only advises, and what it will not do. Nothing is written without two presses of the same button: the
/// first runs the change dry and shows exactly what would be written, the second makes it.
///
/// Demo and capture runs get a pretend PC and a journal in a temporary folder, so they can never touch the
/// real one.
/// </summary>
public partial class MainWindow
{
    private const int HistoryShown = 6;

    private readonly Dictionary<string, FixRow> _fixRows = [];
    private FixEngine? _fixEngine;
    private string? _fixEngineProblem;
    private bool _pretendFixes;
    private bool _fixesStale = true;
    private string _armed = "";       // the command whose dry run is on screen, waiting for the second press
    private string _armedText = "";
    private string _fixMessage = "";  // what the last real change or refusal said

    private FixEngine? FixEngineOrNull()
    {
        if (_fixEngine is not null || _fixEngineProblem is not null) return _fixEngine;
        try
        {
            _pretendFixes = _options.Demo || _options.Unattended;
            if (_pretendFixes)
            {
                var pretend = new FakeFixTarget { ActiveScheme = PowerSchemes.PowerSaver };
                string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PcTuner-demo-" + Environment.ProcessId);
                _fixEngine = new FixEngine(pretend, new FixJournal(System.IO.Path.Combine(folder, "fixes.json")));
            }
            else
            {
                _fixEngine = new FixEngine(new WindowsFixTarget(), new FixJournal(DataFolder.PathOf("fixes.json")));
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The rest of the dashboard does not depend on this list.
            Log.Error("the list of changes could not be set up", e);
            _fixEngineProblem = "The list of changes is unavailable: its log could not be opened, and nothing is changed without a log.";
        }
        return _fixEngine;
    }

    /// <summary>Reads the PC again and redraws the list. Only when something may have changed: a preview must not shift under the pointer.</summary>
    private void ShowFixes()
    {
        if (!_fixesStale) return;
        _fixesStale = false;

        if (FixEngineOrNull() is not { } engine)
        {
            FixNote.Text = _fixEngineProblem ?? "";
            return;
        }

        IReadOnlyList<FixProposal> proposals;
        try
        {
            proposals = engine.Propose();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Error("reading the PC's settings for the list of changes failed", e);
            FixNote.Text = "The current settings could not be read, so no changes are offered.";
            return;
        }

        var keys = new List<string>();
        FixRow Row(string key)
        {
            keys.Add(key);
            if (!_fixRows.TryGetValue(key, out var row)) _fixRows[key] = row = new FixRow();
            return row;
        }

        foreach (var entry in engine.History.Take(HistoryShown))
        {
            var row = Row("j:" + entry.Id);
            bool canUndo = entry.State is JournalState.Applied or JournalState.Interrupted
                           || (entry.State == JournalState.Failed && entry.Steps.Exists(s => s.Outcome is StepOutcome.Written or StepOutcome.LeftChanged));
            (row.Label, row.Color) = entry.State switch
            {
                JournalState.Applied => ("CHANGED BY PCTUNER", FixRow.Done),
                JournalState.Undone => ("PUT BACK", FixRow.Advice),
                JournalState.Interrupted => ("INTERRUPTED", FixRow.Refused),
                JournalState.Failed => ("DID NOT COMPLETE", FixRow.Refused),
                _ => ("PENDING", FixRow.Refused),
            };
            row.Title = entry.Title;
            row.State = entry.Time.ToLocalTime().ToString("d MMM HH:mm");
            row.Why = entry.UndoneAt is { } undone ? $"Put back {undone.ToLocalTime():d MMM HH:mm}." : "";
            row.Steps = string.Join("\n", entry.Steps.Select(s => $"{s.Location}: {s.Before.Display()} -> {s.After.Display()}  ({Words(s.Outcome)})"));
            row.Note = entry.Note;
            Button(row, canUndo ? "undo:" + entry.Id : "", "Put it back…", "Confirm: put it back");
        }

        // What can be changed first, then advice, then what is already right.
        foreach (var p in proposals.OrderBy(p => p.Applicable ? 0 : p.Reason == NotApplicableReason.AlreadySet ? 2 : 1))
        {
            var row = Row("f:" + p.Fix.Id);
            row.Title = p.Fix.Title;
            if (p.Applicable)
            {
                (row.Label, row.Color, row.State) = ("CAN CHANGE", FixRow.Can, p.Fix.NeedsRestart ? "needs a restart" : p.Fix.NeedsSignOut ? "needs signing out" : "takes effect at once");
                row.Why = $"{p.Fix.Why} {p.Fix.WhenItDoesNotHelp}".Trim();
                row.Steps = string.Join("\n", p.Steps);
                row.Note = string.Join(" ", new[] { p.Fix.Risk, "To undo: " + p.Fix.HowToUndo, p.Note }.Where(t => t.Length > 0 && t != "To undo: "));
                Button(row, "apply:" + p.Fix.Id, "Show what this would change…", "Confirm: make this change");
            }
            else if (p.Reason == NotApplicableReason.AlreadySet)
            {
                (row.Label, row.Color, row.State) = ("ALREADY SET", FixRow.Done, "");
                row.Why = p.ReasonText;
                row.Steps = string.Join("\n", p.Observed);
                row.Note = "";
                Button(row, "", "", "");
            }
            else
            {
                (row.Label, row.Color, row.State) = (p.Reason == NotApplicableReason.Unreadable ? "COULD NOT READ" : "ADVICE", FixRow.Advice, p.Reason == NotApplicableReason.NeedsElevation ? "needs an administrator" : "");
                row.Why = string.Join(" ", new[] { p.Fix.Why, p.Fix.WhenItDoesNotHelp, p.ReasonText }.Where(t => t.Length > 0));
                row.Steps = string.Join("\n", p.Fix.ManualSteps.Select((step, i) => $"{i + 1}. {step}").Concat(p.Observed));
                row.Note = p.Fix.Risk;
                Button(row, "", "", "");
            }
        }

        foreach (var lever in engine.Catalog.Rejected)
        {
            var row = Row("r:" + lever.Id);
            (row.Label, row.Color, row.State) = ("PCTUNER WILL NOT DO THIS", FixRow.Refused, "");
            row.Title = lever.Title;
            row.Why = lever.Reason;
            row.Steps = "";
            row.Note = "";
            Button(row, "", "", "");
        }

        foreach (var gone in _fixRows.Keys.Where(k => !keys.Contains(k)).ToList()) _fixRows.Remove(gone);
        Fixes.Sync(keys, key => Present(_fixRows[key], "FixTemplate"));

        int can = proposals.Count(p => p.Applicable);
        string lead = can switch
        {
            0 => "Nothing here needs changing by PcTuner.",
            1 => "PcTuner can make 1 change. It shows exactly what it would write first, logs it, and can put it back.",
            _ => $"PcTuner can make {can} changes. It shows exactly what it would write first, logs each one, and can put them back.",
        };
        FixNote.Text = string.Join("  ", new[] { _pretendFixes ? "Demo or capture run: these act on a pretend PC, never this one." : "", _fixMessage.Length > 0 ? _fixMessage : lead }.Where(t => t.Length > 0));
    }

    private void Button(FixRow row, string command, string ask, string confirm)
    {
        row.Command = command;
        row.ButtonVisibility = command.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool armed = command.Length > 0 && command == _armed;
        row.Action = armed ? confirm : ask;
        if (armed) row.Note = _armedText;
    }

    private static string Words(StepOutcome outcome) => outcome switch
    {
        StepOutcome.Written => "written",
        StepOutcome.RolledBack => "written, then put back",
        StepOutcome.LeftChanged => "written and not put back",
        StepOutcome.Undone => "put back",
        _ => "not written",
    };

    private void FixButtonClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: FixRow { Command: { Length: > 0 } command } } || _fixEngine is not { } engine) return;

        bool undo = command.StartsWith("undo:", StringComparison.Ordinal);
        string id = command[(command.IndexOf(':') + 1)..];
        bool confirmed = command == _armed;

        FixResult result;
        try
        {
            result = undo ? engine.Undo(id, dryRun: !confirmed) : engine.Apply(id, dryRun: !confirmed);
        }
        catch (Exception x) when (x is not OutOfMemoryException)
        {
            Log.Error($"{command} failed", x);
            result = new FixResult { Message = "That did not work, and PcTuner cannot say how far it got. The log has the detail." };
        }

        if (!confirmed && result.Outcome is FixOutcome.WouldApply or FixOutcome.WouldUndo && result.DryRun)
        {
            // First press: nothing was written. Show what the second press would write.
            _armed = command;
            _armedText = $"{result.Message}\n{string.Join("\n", result.Steps)}\nNothing has been changed yet. Press again to do it.".Trim();
            _fixMessage = "";
        }
        else
        {
            _armed = "";
            _armedText = "";
            _fixMessage = result.Message;
            if (!result.DryRun) Log.Info($"{command}: {result.Outcome}. {result.Message}");
        }

        _fixesStale = true;
        ShowFixes();
    }

    /// <summary>For capture runs: presses the first button in the list, as a click would.</summary>
    private void PressFirstFix()
    {
        if (!_pretendFixes) return; // never against the real PC without a person pressing
        if (_fixRows.Values.FirstOrDefault(r => r.Command.Length > 0) is { } row)
            FixButtonClicked(new Button { Tag = row }, new RoutedEventArgs());
    }

    /// <summary>Leaving the view drops a half-given confirmation, and coming back reads the PC afresh.</summary>
    private void ForgetFixPreview()
    {
        _armed = "";
        _armedText = "";
        _fixesStale = true;
    }
}
