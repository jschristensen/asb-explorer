using System.Drawing;
using Terminal.Gui;
using AsbExplorer.Models;

namespace AsbExplorer.Views;

public class ExportDialog : Dialog
{
    private readonly RadioGroup _scopeRadio;
    private readonly List<CheckBox> _columnCheckboxes = [];
    private readonly List<ColumnConfig> _columns;

    public ExportOptions? Result { get; private set; }

    public ExportDialog(ExportSnapshot snapshot, List<ColumnConfig> columns)
    {
        Title = "Export to SQLite";
        Width = Dim.Percent(90);

        Height = Math.Min(columns.Count + 10, 30);

        _columns = columns;

        // Scope selection
        var scopeLabel = new Label
        {
            Text = $"Source: {snapshot.Source.ConnectionName} / {snapshot.Source.DisplayName}",
            X = 1,
            Y = 1
        };

        var scopeOptions = new List<string> { $"All loaded messages ({snapshot.Loaded.Count})" };
        if (snapshot.Selected.Count > 0) scopeOptions.Add($"Selected messages ({snapshot.Selected.Count})");

        _scopeRadio = new RadioGroup
        {
            X = 1,
            Y = 2,
            RadioLabels = scopeOptions.ToArray()
        };

        var bodyNotice = new Label
        {
            Text = "Message bodies are always included.",
            X = 1,
            Y = 4
        };

        // Columns section
        var columnsLabel = new Label
        {
            Text = "Additional columns to export:",
            X = 1,
            Y = 5
        };

        // Scrollable container for checkboxes
        var checkboxContainer = new ScrollableView
        {
            X = 1,
            Y = 6,
            Width = Dim.Fill(1),
            Height = Dim.Fill(3),
            CanFocus = true
        };
        checkboxContainer.VerticalScrollBar.AutoShow = true;
        checkboxContainer.SetContentSize(new Size(45, columns.Count));

        for (var i = 0; i < columns.Count; i++)
        {
            var name = columns[i].Name;
            var isAppProp = columns[i].IsApplicationProperty;
            var suffix = isAppProp ? " (app)" : "";

            var cb = new CheckBox
            {
                Text = $"{name}{suffix}",
                X = 0,
                Y = i,
                CheckedState = CheckState.Checked
            };
            _columnCheckboxes.Add(cb);
            checkboxContainer.Add(cb);
        }

        // Buttons
        var exportButton = new Button
        {
            Text = "Export",
            X = Pos.Center() - 10,
            Y = Pos.AnchorEnd(1)
        };
        exportButton.Accepting += (s, e) => DoExport();

        var cancelButton = new Button
        {
            Text = "Cancel",
            X = Pos.Center() + 2,
            Y = Pos.AnchorEnd(1)
        };
        cancelButton.Accepting += (s, e) => Application.RequestStop();

        Add(scopeLabel, _scopeRadio, bodyNotice, columnsLabel, checkboxContainer, exportButton, cancelButton);
    }

    private void DoExport()
    {
        var selectedColumns = new List<ColumnConfig>();
        for (var i = 0; i < _columnCheckboxes.Count; i++)
        {
            if (_columnCheckboxes[i].CheckedState == CheckState.Checked)
            {
                selectedColumns.Add(_columns[i]);
            }
        }

        Result = new ExportOptions(
            ExportAll: _scopeRadio.SelectedItem == 0,
            SelectedColumns: selectedColumns
        );
        Application.RequestStop();
    }

    protected override bool OnKeyDown(Key key)
    {
        // Enter triggers export from anywhere
        if (key.KeyCode == KeyCode.Enter)
        {
            DoExport();
            return true;
        }
        // Escape cancels from anywhere
        if (key.KeyCode == KeyCode.Esc)
        {
            Application.RequestStop();
            return true;
        }
        return base.OnKeyDown(key);
    }
}
