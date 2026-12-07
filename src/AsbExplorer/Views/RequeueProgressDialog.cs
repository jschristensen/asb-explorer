using Terminal.Gui;
using AsbExplorer.Helpers;
using AsbExplorer.Models;

namespace AsbExplorer.Views;

public class RequeueProgressDialog : Dialog
{
    public bool Confirmed { get; private set; }

    public RequeueProgressDialog(string confirmation, Func<bool, Task<IReadOnlyList<ReplayOutcome>>> replay)
    {
        Title = "Review replay";
        Width = Dim.Percent(90);
        Height = Dim.Percent(80);

        var details = new TextView
        {
            X = 1, Y = 1, Width = Dim.Fill(1), Height = Dim.Fill(3),
            ReadOnly = true, WordWrap = true, Text = confirmation
        };
        Add(details);
        var cancel = new Button { Text = "Cancel" };
        var keep = new Button { Text = "Publish + keep" };
        var remove = new Button { Text = "Publish + remove" };
        var ok = new Button { Text = "OK", Visible = false };
        foreach (var button in new[] { cancel, keep, remove, ok }) AddButton(button);

        var processing = false;
        Closing += (_, e) => { if (processing) e.Cancel = true; };
        cancel.Accepting += (_, _) => Application.RequestStop();
        ok.Accepting += (_, _) => Application.RequestStop();
        keep.Accepting += async (_, e) => { e.Cancel = true; await RunReplay(false); };
        remove.Accepting += async (_, e) => { e.Cancel = true; await RunReplay(true); };
        AddCommand(Command.Cancel, () =>
        {
            if (!processing) RequestStop();
            return true;
        });
        KeyBindings.Add(Key.Esc, Command.Cancel);
        cancel.SetFocus();

        async Task RunReplay(bool removeOriginals)
        {
            if (Confirmed) return;
            Confirmed = processing = true;
            keep.Visible = remove.Visible = cancel.Visible = false;
            Title = "Replaying";
            details.Text = "Waiting for broker outcomes...";
            string report;
            try
            {
                var outcomes = await replay(removeOriginals);
                report = ReplayPresentation.Results(outcomes, removeOriginals);
            }
            catch (Exception ex)
            {
                report = $"Replay outcomes unavailable: {ex.Message}\nInvestigate before retrying.";
            }
            Application.Invoke(() =>
            {
                processing = false;
                Title = "Replay results";
                details.Text = report;
                ok.Visible = true;
                details.SetFocus(); // Allow scrolling through individual sequence numbers.
            });
        }
    }
}
