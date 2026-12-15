using Terminal.Gui;
using AsbExplorer.Models;
using AsbExplorer.Helpers;
using AsbExplorer.Services;

namespace AsbExplorer.Views;

public class MessageListView : FrameView
{
    private readonly TableView _tableView;
    private readonly CheckBox _autoRefreshCheckbox;
    private readonly Label _countdownLabel;
    private readonly DataTable _dataTable;
    private IReadOnlyList<PeekedMessage> _messages = [];
    private readonly Button _requeueButton;
    private readonly Button _clearAllButton;
    private readonly Button _exportButton;
    private readonly Button _deleteButton;
    private bool _isDeadLetterMode;
    private readonly HashSet<long> _selectedSequenceNumbers = [];
    private string? _currentEntityName;
    private readonly Button _limitButton;
    private int _currentLimitIndex;
    private static readonly int[] LimitOptions = [100, 500, 1000, 2500, 5000, 10000];
    private readonly Label _messageCountLabel;
    private long? _totalMessageCount;
    private readonly SettingsStore _settingsStore;
    private readonly ColumnConfigService _columnConfigService;
    private readonly ApplicationPropertyScanner _propertyScanner;
    private string? _currentNamespace;
    private string? _currentEntityPath;
    private EntityColumnSettings? _currentColumnSettings;
    private FilterState _filterState = FilterState.Empty;
    private IReadOnlyList<PeekedMessage> _allMessages = [];

    public event Action<PeekedMessage>? MessageSelected;
    public event Action<bool>? AutoRefreshToggled;
    public event Action<PeekedMessage>? EditMessageRequested;
    public event Action? RequeueSelectedRequested;
    public event Action<int>? LimitChanged;
    public event Action? ExportRequested;
    public event Action? DeleteSelectedRequested;

    public PeekedMessage? HighlightedMessage => _tableView.SelectedRow >= 0 && _tableView.SelectedRow < _messages.Count
        ? _messages[_tableView.SelectedRow] : null;

    public int CurrentLimit => LimitOptions[_currentLimitIndex];

    public bool IsDeadLetterMode
    {
        get => _isDeadLetterMode;
        set
        {
            _isDeadLetterMode = value;
            UpdateRequeueButtonVisibility();
            // Rebuild the table with/without checkbox wrapper
            SetMessages(_messages);
        }
    }

    public void SetEntityName(string? entityName)
    {
        // Clear filter and selection when switching to a different entity
        if (entityName != _currentEntityName)
        {
            _selectedSequenceNumbers.Clear();
            _filterState = FilterState.Empty;
            RefreshCheckboxDisplay();
            UpdateRequeueButtonVisibility();
        }
        _currentEntityName = entityName;
        UpdateTitle();
    }

    public void SetEntity(string? @namespace, string? entityPath, string? displayName)
    {
        // Clear filter and selection when switching to a different entity
        if (@namespace != _currentNamespace || entityPath != _currentEntityPath)
        {
            _selectedSequenceNumbers.Clear();
            _filterState = FilterState.Empty;
            RefreshCheckboxDisplay();
            UpdateRequeueButtonVisibility();
        }

        _currentNamespace = @namespace;
        _currentEntityPath = entityPath;
        _currentEntityName = displayName;
        UpdateTitle();

        // Load column settings for this entity
        _currentColumnSettings = @namespace != null && entityPath != null
            ? _settingsStore.GetEntityColumns(@namespace, entityPath)
            : null;

        _currentColumnSettings ??= new EntityColumnSettings
        {
            Columns = _columnConfigService.GetDefaultColumns(),
            DiscoveredProperties = []
        };
    }

    public MessageListView(SettingsStore settingsStore, ColumnConfigService columnConfigService, ApplicationPropertyScanner propertyScanner)
    {
        _settingsStore = settingsStore;
        _columnConfigService = columnConfigService;
        _propertyScanner = propertyScanner;

        Title = "Messages";
        CanFocus = true;
        TabStop = TabBehavior.TabGroup;

        _autoRefreshCheckbox = new CheckBox
        {
            Text = "Auto-refresh",
            X = Pos.AnchorEnd(20),
            Y = 0,
            CheckedState = CheckState.UnChecked
        };

        _countdownLabel = new Label
        {
            Text = "",
            X = Pos.Right(_autoRefreshCheckbox),
            Y = 0
        };

        _limitButton = new Button
        {
            Text = $"Limit: {LimitOptions[0]}",
            X = Pos.Left(_autoRefreshCheckbox) - 14,
            Y = 0
        };

        _limitButton.Accepting += (s, e) => ShowLimitDialog();

        _messageCountLabel = new Label
        {
            Text = "",
            X = Pos.Left(_limitButton) - 12,
            Y = 0
        };

        _autoRefreshCheckbox.CheckedStateChanging += (s, e) =>
        {
            AutoRefreshToggled?.Invoke(e.NewValue == CheckState.Checked);
        };

        // Export button - leftmost
        _exportButton = new Button
        {
            Text = "Export",
            X = 0,
            Y = 0,
            Visible = false
        };
        _exportButton.Accepting += (s, e) => ExportRequested?.Invoke();

        // Requeue button - after Export
        _requeueButton = new Button
        {
            Text = "Requeue Selected",
            X = Pos.Right(_exportButton) + 1,
            Y = 0,
            Visible = false
        };
        _requeueButton.Accepting += (s, e) => RequeueSelectedRequested?.Invoke();

        // Clear Selection button - after Requeue
        _clearAllButton = new Button
        {
            Text = "Clear Selection",
            X = Pos.Right(_requeueButton) + 1,
            Y = 0,
            Visible = false
        };
        _clearAllButton.Accepting += (s, e) => ClearSelection();

        // Delete button - after Clear Selection
        _deleteButton = new Button
        {
            Text = "Delete",
            X = Pos.Right(_clearAllButton) + 1,
            Y = 0,
            Visible = false
        };
        _deleteButton.Accepting += (s, e) => DeleteSelectedRequested?.Invoke();

        _dataTable = new DataTable();

        _tableView = new TableView
        {
            X = 0,
            Y = 1,
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            Table = new DataTableSource(_dataTable),
            FullRowSelect = true,
            MultiSelect = false,
            CanFocus = true,
            TabStop = TabBehavior.TabStop,
            CollectionNavigator = null // Disable type-ahead search so letter keys can be used as hotkeys
        };

        _tableView.Style.AlwaysShowHeaders = true;
        _tableView.Style.ShowHorizontalScrollIndicators = true;
        _tableView.Style.SmoothHorizontalScrolling = true;

        // Enable horizontal scroll bar that auto-shows when content overflows
        _tableView.HorizontalScrollBar.AutoShow = true;

        // Handle horizontal mouse wheel scrolling by modifying ColumnOffset directly
        // Shift+WheelUp generates WheeledLeft, Shift+WheelDown generates WheeledRight
        // We swap directions to make it intuitive: Shift+WheelUp=left, Shift+WheelDown=right
        _tableView.MouseEvent += (s, e) =>
        {
            if (e.Flags.HasFlag(MouseFlags.WheeledRight))
            {
                // Shift+WheelDown → scroll left (show earlier columns)
                if (_tableView.ColumnOffset > 0)
                {
                    _tableView.ColumnOffset--;
                    e.Handled = true;
                }
            }
            else if (e.Flags.HasFlag(MouseFlags.WheeledLeft))
            {
                // Shift+WheelUp → scroll right (show later columns)
                if (_tableView.Table != null)
                {
                    _tableView.ColumnOffset++;
                    _tableView.EnsureValidScrollOffsets();
                    e.Handled = true;
                }
            }
        };

        // Intercept keys on TableView before it processes them (for filter mode)
        _tableView.KeyDown += (s, e) =>
        {
            if (_filterState.IsInputActive && e.KeyCode == KeyCode.Enter)
            {
                // Exit filter input mode - consume the key before TableView triggers CellActivated
                ApplyFilter(_filterState.SearchTerm, false);
                e.Handled = true;
            }
        };

        _tableView.CellActivated += (s, e) =>
        {
            // Don't activate while in filter input mode (Enter should just confirm the filter)
            if (_filterState.IsInputActive)
                return;

            if (e.Row >= 0 && e.Row < _messages.Count)
            {
                if (_isDeadLetterMode)
                {
                    // In DLQ mode, Enter opens edit dialog (checkbox toggle is handled by wrapper)
                    EditMessageRequested?.Invoke(_messages[e.Row]);
                }
                else
                {
                    // In normal mode, Enter just selects
                    MessageSelected?.Invoke(_messages[e.Row]);
                }
            }
        };

        _tableView.SelectedCellChanged += (s, e) =>
        {
            if (e.NewRow >= 0 && e.NewRow < _messages.Count)
            {
                MessageSelected?.Invoke(_messages[e.NewRow]);
            }
        };

        // Handle mouse clicks on checkbox column (both header and data rows)
        _tableView.MouseClick += (s, e) =>
        {
            if (!_isDeadLetterMode)
                return;

            // ScreenToCell returns the clicked column in the out parameter when clicking on header
            var cell = _tableView.ScreenToCell(e.Position, out int? headerCol);

            if (headerCol.HasValue && headerCol.Value == 0)
            {
                // Header click on checkbox column - toggle all
                if (_selectedSequenceNumbers.Count < _messages.Count)
                {
                    foreach (var msg in _messages)
                        _selectedSequenceNumbers.Add(msg.SequenceNumber);
                }
                else
                {
                    _selectedSequenceNumbers.Clear();
                }
                RefreshCheckboxDisplay();
                UpdateRequeueButtonVisibility();
                e.Handled = true;
            }
            else if (cell.HasValue && cell.Value.X == 0 && cell.Value.Y >= 0 && cell.Value.Y < _messages.Count)
            {
                // Data row click on checkbox column - toggle single row
                ToggleRowSelection(cell.Value.Y);
                e.Handled = true;
            }
        };

        // Right-click on header to configure columns
        _tableView.MouseClick += (s, e) =>
        {
            if (e.Flags.HasFlag(MouseFlags.Button3Clicked))
            {
                var cell = _tableView.ScreenToCell(e.Position, out int? headerCol);
                if (headerCol.HasValue)
                {
                    ShowColumnConfigDialog();
                    e.Handled = true;
                }
            }
        };

        Add(_messageCountLabel, _limitButton, _autoRefreshCheckbox, _countdownLabel, _exportButton, _requeueButton, _clearAllButton, _deleteButton, _tableView);
    }

    private void ShowLimitDialog()
    {
        int? selectedLimit = null;

        // Calculate screen position below the limit button
        var buttonScreenPos = _limitButton.FrameToScreen().Location;
        var screenX = buttonScreenPos.X;
        var screenY = buttonScreenPos.Y + 1; // Just below the button

        var dialog = new Dialog
        {
            Title = "",
            Width = 10,
            Height = LimitOptions.Length + 2,
            X = screenX,
            Y = screenY
        };

        for (var i = 0; i < LimitOptions.Length; i++)
        {
            var limit = LimitOptions[i];
            var isCurrentLimit = i == _currentLimitIndex;
            var button = new Button
            {
                X = 0,
                Y = i,
                Text = isCurrentLimit ? $">{limit}" : $" {limit}",
                NoPadding = true
            };
            var capturedLimit = limit;
            var capturedIndex = i;
            button.Accepting += (s, e) =>
            {
                selectedLimit = capturedLimit;
                _currentLimitIndex = capturedIndex;
                Application.RequestStop();
            };
            dialog.Add(button);
        }

        dialog.KeyDown += (s, e) =>
        {
            if (e.KeyCode == KeyCode.Esc)
            {
                Application.RequestStop();
                e.Handled = true;
            }
        };

        void onMouseEvent(object? sender, MouseEventArgs e)
        {
            if (e.Flags.HasFlag(MouseFlags.Button1Clicked))
            {
                var dialogFrame = dialog.Frame;
                if (e.ScreenPosition.X < dialogFrame.X || e.ScreenPosition.X >= dialogFrame.X + dialogFrame.Width ||
                    e.ScreenPosition.Y < dialogFrame.Y || e.ScreenPosition.Y >= dialogFrame.Y + dialogFrame.Height)
                {
                    Application.RequestStop();
                }
            }
        }

        Application.MouseEvent += onMouseEvent;
        try
        {
            Application.Run(dialog);
        }
        finally
        {
            Application.MouseEvent -= onMouseEvent;
        }

        if (selectedLimit.HasValue)
        {
            _limitButton.Text = $"Limit: {selectedLimit.Value}";
            LimitChanged?.Invoke(selectedLimit.Value);
        }
    }

    private void ShowColumnConfigDialog()
    {
        if (_currentColumnSettings == null || _currentNamespace == null || _currentEntityPath == null)
            return;

        // Discover new properties from current messages
        var newProps = _propertyScanner.ScanMessages(_messages, _messages.Count);
        _columnConfigService.MergeDiscoveredProperties(_currentColumnSettings, newProps);

        var dialog = new ColumnConfigDialog(
            _currentColumnSettings.Columns,
            _columnConfigService
        );

        Application.Run(dialog);

        if (dialog.Result != null)
        {
            _currentColumnSettings.Columns = dialog.Result;
            _ = _settingsStore.SaveEntityColumnsAsync(_currentNamespace, _currentEntityPath, _currentColumnSettings);
            SetMessages(_messages); // Refresh display
        }
    }

    public void SetTotalMessageCount(long? total)
    {
        _totalMessageCount = total;
        UpdateMessageCountLabel();
    }

    private void UpdateMessageCountLabel()
    {
        if (_totalMessageCount.HasValue)
        {
            _messageCountLabel.Text = $"{_messages.Count}/{_totalMessageCount}";
        }
        else
        {
            _messageCountLabel.Text = _messages.Count > 0 ? $"{_messages.Count}" : "";
        }
    }

    private void UpdateTitle()
    {
        var baseName = string.IsNullOrEmpty(_currentEntityName) ? "Messages" : $"Messages: {_currentEntityName}";

        if (_filterState.IsInputActive)
        {
            Title = $"{baseName} \"{_filterState.SearchTerm}▌\"";
        }
        else if (_filterState.HasFilter)
        {
            Title = $"{baseName} \"{_filterState.SearchTerm}\" ({_messages.Count} of {_allMessages.Count})";
        }
        else
        {
            Title = baseName;
        }
    }

    private void ApplyFilter(string searchTerm, bool isInputActive)
    {
        _filterState = new FilterState(searchTerm, isInputActive);

        // Preserve selection if it's still visible after filtering
        var previousSelectedSeq = _tableView.SelectedRow >= 0 && _tableView.SelectedRow < _messages.Count
            ? _messages[_tableView.SelectedRow].SequenceNumber
            : (long?)null;

        // Re-apply filter to stored messages
        var displayMessages = _filterState.HasFilter
            ? MessageFilter.Apply(_allMessages, _filterState.SearchTerm)
            : _allMessages;

        // Prune selections
        var displayedSeqs = displayMessages.Select(m => m.SequenceNumber).ToHashSet();
        _selectedSequenceNumbers.IntersectWith(displayedSeqs);
        UpdateRequeueButtonVisibility();

        _messages = displayMessages;

        // Rebuild table display
        RebuildTable();

        // Restore selection if still visible
        if (previousSelectedSeq.HasValue)
        {
            var newIndex = _messages.ToList().FindIndex(m => m.SequenceNumber == previousSelectedSeq.Value);
            if (newIndex >= 0)
            {
                _tableView.SelectedRow = newIndex;
            }
        }

        UpdateTitle();
    }

    private void RebuildTable()
    {
        _dataTable.Rows.Clear();
        _dataTable.Columns.Clear();

        // Get visible columns from settings (or use defaults)
        var visibleColumns = _currentColumnSettings != null
            ? _columnConfigService.GetVisibleColumns(_currentColumnSettings.Columns)
            : _columnConfigService.GetDefaultColumns().Where(c => c.Visible).ToList();

        // Add checkbox column in DLQ mode
        if (_isDeadLetterMode)
        {
            _dataTable.Columns.Add("", typeof(string)); // Checkbox column
        }

        // Add columns based on configuration
        foreach (var col in visibleColumns)
        {
            var header = GetColumnHeader(col.Name);
            _dataTable.Columns.Add(header, typeof(string));
        }

        // Add rows
        foreach (var msg in _messages)
        {
            var row = new List<object>();

            if (_isDeadLetterMode)
            {
                row.Add(_selectedSequenceNumbers.Contains(msg.SequenceNumber) ? "☑" : "☐");
            }

            foreach (var col in visibleColumns)
            {
                row.Add(GetColumnValue(msg, col));
            }

            _dataTable.Rows.Add(row.ToArray());
        }

        // Set column widths
        _tableView.Style.ColumnStyles.Clear();
        var colIndex = 0;

        if (_isDeadLetterMode)
        {
            _tableView.Style.ColumnStyles.Add(colIndex++, new ColumnStyle { MinWidth = 2, MaxWidth = 2 }); // Checkbox
        }

        foreach (var col in visibleColumns)
        {
            var style = GetColumnStyle(col.Name);
            _tableView.Style.ColumnStyles.Add(colIndex++, style);
        }

        _tableView.Style.ExpandLastColumn = true;
        _tableView.Table = new DataTableSource(_dataTable);
        UpdateMessageCountLabel();
    }

    protected override bool OnKeyDown(Key key)
    {
        // Filter input mode handling
        if (_filterState.IsInputActive)
        {
            // Escape - cancel filter input, clear filter
            if (key.KeyCode == KeyCode.Esc)
            {
                ApplyFilter("", false);
                return true;
            }

            // Enter - accept filter, exit input mode
            if (key.KeyCode == KeyCode.Enter)
            {
                ApplyFilter(_filterState.SearchTerm, false);
                return true;
            }

            // Backspace - remove last character or exit if empty
            if (key.KeyCode == KeyCode.Backspace)
            {
                if (_filterState.SearchTerm.Length > 0)
                {
                    ApplyFilter(_filterState.SearchTerm[..^1], true);
                }
                else
                {
                    ApplyFilter("", false);
                }
                return true;
            }

            // Handle printable characters
            if (!key.IsCtrl && !key.IsAlt)
            {
                var baseKey = key.KeyCode & ~KeyCode.ShiftMask & ~KeyCode.CtrlMask & ~KeyCode.AltMask;
                var keyChar = (int)baseKey;

                // Letters A-Z
                if (baseKey >= KeyCode.A && baseKey <= KeyCode.Z)
                {
                    var ch = key.IsShift
                        ? char.ToUpper((char)baseKey)
                        : char.ToLower((char)baseKey);
                    ApplyFilter(_filterState.SearchTerm + ch, true);
                    return true;
                }

                // Numbers 0-9
                if (baseKey >= KeyCode.D0 && baseKey <= KeyCode.D9)
                {
                    ApplyFilter(_filterState.SearchTerm + (char)('0' + (baseKey - KeyCode.D0)), true);
                    return true;
                }

                // Space
                if (baseKey == KeyCode.Space)
                {
                    ApplyFilter(_filterState.SearchTerm + ' ', true);
                    return true;
                }

                // Any other printable ASCII character (punctuation, symbols, etc.)
                if (keyChar >= 32 && keyChar <= 126)
                {
                    ApplyFilter(_filterState.SearchTerm + (char)keyChar, true);
                    return true;
                }
            }

            // Only consume unmodified keys - let Ctrl/Alt combos bubble up for hotkeys
            return !key.IsCtrl && !key.IsAlt;
        }

        // "/" to enter filter mode
        if (key.KeyCode == (KeyCode)'/')
        {
            _tableView.SetFocus();  // Ensure table has focus so our KeyDown handler catches Enter
            ApplyFilter(_filterState.SearchTerm, true);
            return true;
        }

        // Shift+Left/Right for horizontal scrolling (changes ColumnOffset)
        if (key.IsShift && key.KeyCode == KeyCode.CursorLeft)
        {
            if (_tableView.ColumnOffset > 0)
            {
                _tableView.ColumnOffset--;
            }
            return true;
        }
        if (key.IsShift && key.KeyCode == KeyCode.CursorRight)
        {
            if (_tableView.Table != null)
            {
                _tableView.ColumnOffset++;
                _tableView.EnsureValidScrollOffsets(); // Let TableView clamp to valid range
            }
            return true;
        }

        // Prevent arrow keys from navigating out of the table
        // (use Tab/Shift+Tab for that instead)
        if (key.KeyCode == KeyCode.CursorUp && _tableView.SelectedRow <= 0)
        {
            return true; // Consume the event - already at top
        }
        if (key.KeyCode == KeyCode.CursorDown && _tableView.SelectedRow >= _messages.Count - 1)
        {
            return true; // Consume the event - already at bottom
        }
        // Prevent left/right arrows from navigating out when at horizontal edges
        if (key.KeyCode == KeyCode.CursorLeft && _tableView.ColumnOffset <= 0 && _tableView.SelectedColumn <= 0)
        {
            return true; // Consume the event - already at leftmost position
        }
        if (key.KeyCode == KeyCode.CursorRight && _tableView.Table != null &&
            _tableView.SelectedColumn >= _tableView.Table.Columns - 1)
        {
            return true; // Consume the event - already at rightmost column
        }

        // Delete key - delete selected messages (DLQ mode only)
        if (_isDeadLetterMode && key.KeyCode == KeyCode.Delete && _selectedSequenceNumbers.Count > 0)
        {
            DeleteSelectedRequested?.Invoke();
            return true;
        }

        if (!_isDeadLetterMode)
        {
            return base.OnKeyDown(key);
        }

        // Space - toggle selection for current row
        if (key.KeyCode == KeyCode.Space && _tableView.SelectedRow >= 0 && _tableView.SelectedRow < _messages.Count)
        {
            ToggleRowSelection(_tableView.SelectedRow);
            return true;
        }

        // Ctrl+A - select all
        if (key.IsCtrl && key.KeyCode == KeyCode.A)
        {
            foreach (var msg in _messages)
                _selectedSequenceNumbers.Add(msg.SequenceNumber);
            RefreshCheckboxDisplay();
            UpdateRequeueButtonVisibility();
            return true;
        }

        // Ctrl+D - deselect all
        if (key.IsCtrl && key.KeyCode == KeyCode.D)
        {
            ClearSelection();
            return true;
        }

        return base.OnKeyDown(key);
    }

    private void ToggleRowSelection(int row)
    {
        if (row < 0 || row >= _messages.Count)
            return;

        var seqNum = _messages[row].SequenceNumber;
        if (_selectedSequenceNumbers.Contains(seqNum))
            _selectedSequenceNumbers.Remove(seqNum);
        else
            _selectedSequenceNumbers.Add(seqNum);

        RefreshCheckboxDisplay();
        UpdateRequeueButtonVisibility();
    }

    private void RefreshCheckboxDisplay()
    {
        // Update the checkbox column in the data table
        if (!_isDeadLetterMode || _dataTable.Rows.Count == 0)
            return;

        for (var i = 0; i < _messages.Count && i < _dataTable.Rows.Count; i++)
        {
            var isSelected = _selectedSequenceNumbers.Contains(_messages[i].SequenceNumber);
            _dataTable.Rows[i].Values[0] = isSelected ? "☑" : "☐";
        }
        _tableView.SetNeedsDraw();
    }

    public IReadOnlyList<PeekedMessage> GetSelectedMessages()
    {
        return _messages
            .Where(msg => _selectedSequenceNumbers.Contains(msg.SequenceNumber))
            .ToList();
    }

    public IReadOnlyList<PeekedMessage> GetAllMessages() => _messages;

    public List<ColumnConfig> GetCurrentColumns()
    {
        return _currentColumnSettings?.Columns ?? _columnConfigService.GetDefaultColumns();
    }

    public void ClearSelection()
    {
        _selectedSequenceNumbers.Clear();
        RefreshCheckboxDisplay();
        UpdateRequeueButtonVisibility();
    }

    private int GetSelectedCount()
    {
        return _selectedSequenceNumbers.Count;
    }

    private void UpdateRequeueButtonVisibility()
    {
        var selectedCount = GetSelectedCount();
        var hasSelection = selectedCount > 0;
        _requeueButton.Visible = _isDeadLetterMode && hasSelection;
        _clearAllButton.Visible = _isDeadLetterMode && hasSelection;
        _deleteButton.Visible = _isDeadLetterMode && hasSelection;

        if (_requeueButton.Visible)
        {
            _requeueButton.Text = $"Requeue {selectedCount} Selected";
        }

        UpdateButtonPositions();
    }

    private void UpdateExportButtonVisibility()
    {
        _exportButton.Visible = _messages.Count > 0;
        UpdateButtonPositions();
    }

    private void UpdateButtonPositions()
    {
        if (_exportButton.Visible)
        {
            _requeueButton.X = Pos.Right(_exportButton) + 1;
        }
        else
        {
            _requeueButton.X = 0;
        }

        if (_requeueButton.Visible)
        {
            _clearAllButton.X = Pos.Right(_requeueButton) + 1;
        }
        else if (_exportButton.Visible)
        {
            _clearAllButton.X = Pos.Right(_exportButton) + 1;
        }
        else
        {
            _clearAllButton.X = 0;
        }

        if (_clearAllButton.Visible)
        {
            _deleteButton.X = Pos.Right(_clearAllButton) + 1;
        }
        else if (_requeueButton.Visible)
        {
            _deleteButton.X = Pos.Right(_requeueButton) + 1;
        }
        else if (_exportButton.Visible)
        {
            _deleteButton.X = Pos.Right(_exportButton) + 1;
        }
        else
        {
            _deleteButton.X = 0;
        }
    }

    public void SetMessages(IReadOnlyList<PeekedMessage> messages)
    {
        var highlighted = HighlightedMessage?.SequenceNumber;
        _allMessages = messages;

        // Apply filter if active
        var displayMessages = _filterState.HasFilter
            ? MessageFilter.Apply(messages, _filterState.SearchTerm)
            : messages;

        // Prune stale selections (keep only sequence numbers that exist in displayed messages)
        var displayedSeqs = displayMessages.Select(m => m.SequenceNumber).ToHashSet();
        _selectedSequenceNumbers.IntersectWith(displayedSeqs);
        UpdateRequeueButtonVisibility();

        _messages = displayMessages;
        RebuildTable();
        if (highlighted is not null)
        {
            for (var i = 0; i < _messages.Count; i++)
                if (_messages[i].SequenceNumber == highlighted)
                {
                    _tableView.SelectedRow = i;
                    break;
                }
        }
        UpdateTitle();
        UpdateExportButtonVisibility();
    }

    private static string GetColumnHeader(string columnName)
    {
        var def = CoreColumnRegistry.Get(columnName);
        return def?.Header ?? columnName;
    }

    private static string GetColumnValue(PeekedMessage msg, ColumnConfig col)
    {
        if (col.IsApplicationProperty)
        {
            return msg.ApplicationProperties.TryGetValue(col.Name, out var val)
                ? val?.ToString() ?? "-"
                : "-";
        }

        return CoreColumnValueExtractor.GetDisplayValue(msg, col.Name);
    }

    private static ColumnStyle GetColumnStyle(string columnName)
    {
        var def = CoreColumnRegistry.Get(columnName);
        if (def != null)
        {
            return new ColumnStyle { MinWidth = def.MinWidth, MaxWidth = def.MaxWidth };
        }
        // Application properties
        return new ColumnStyle { MinWidth = 8, MaxWidth = 20 };
    }

    public void Clear()
    {
        _allMessages = [];
        _messages = [];
        _selectedSequenceNumbers.Clear();
        _dataTable.Rows.Clear();
        _tableView.Table = new DataTableSource(_dataTable);
        _totalMessageCount = null;
        UpdateRequeueButtonVisibility();
        UpdateExportButtonVisibility();
        UpdateMessageCountLabel();
    }

    public void SetAutoRefreshChecked(bool isChecked)
    {
        _autoRefreshCheckbox.CheckedState = isChecked ? CheckState.Checked : CheckState.UnChecked;
        if (!isChecked)
        {
            _countdownLabel.Text = "";
        }
    }

    public void UpdateAutoRefreshCountdown(int secondsRemaining)
    {
        _countdownLabel.Text = $"({secondsRemaining}s)";
    }
}

// Simple DataTable implementation for Terminal.Gui
public class DataTable
{
    public List<DataColumn> Columns { get; } = [];
    public List<DataRow> Rows { get; } = [];

    public class DataColumn
    {
        public string Name { get; set; } = "";
        public Type Type { get; set; } = typeof(string);
    }

    public class DataRow
    {
        public object[] Values { get; set; } = [];
    }
}

public static class DataTableExtensions
{
    public static void Add(this List<DataTable.DataColumn> columns, string name, Type type)
    {
        columns.Add(new DataTable.DataColumn { Name = name, Type = type });
    }

    public static void Add(this List<DataTable.DataRow> rows, params object[] values)
    {
        rows.Add(new DataTable.DataRow { Values = values });
    }
}

public class DataTableSource : ITableSource
{
    private readonly DataTable _table;

    public DataTableSource(DataTable table)
    {
        _table = table;
    }

    public int Rows => _table.Rows.Count;
    public int Columns => _table.Columns.Count;

    public object this[int row, int col] => _table.Rows[row].Values[col];

    public string GetColumnName(int col) => _table.Columns[col].Name;

    public string[] ColumnNames => _table.Columns.Select(c => c.Name).ToArray();
}
