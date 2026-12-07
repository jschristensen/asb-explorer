using System.Text;
using Terminal.Gui;
using AsbExplorer.Models;
using AsbExplorer.Services;
using AsbExplorer.Themes;
using AsbExplorer.Helpers;

namespace AsbExplorer.Views;

public class MainWindow : Window
{
    private readonly TreePanel _treePanel;
    private readonly MessageListView _messageList;
    private readonly MessageDetailView _messageDetail;
    private readonly MessagePeekService _peekService;
    private readonly IMessageRequeueService _requeueService;
    private readonly ServiceBusConnectionService _connectionService;
    private readonly MessageFormatter _formatter;
    private readonly FavoritesStore _favoritesStore;
    private readonly ConnectionStore _connectionStore;
    private readonly SettingsStore _settingsStore;
    private readonly ColumnConfigService _columnConfigService;
    private readonly ApplicationPropertyScanner _propertyScanner;
    private readonly MessageExportService _exportService;
    private readonly StatusBar _statusBar;
    private readonly Shortcut _themeShortcut;
    private readonly Shortcut _refreshShortcut;
    private readonly Label _refreshingLabel;

    private System.Timers.Timer? _treeRefreshTimer;
    private System.Timers.Timer? _messageListRefreshTimer;
    private System.Timers.Timer? _countdownDisplayTimer;
    private int _treeCountdown;
    private int _messageListCountdown;
    private bool _isTreeRefreshing;
    private bool _isMessageListRefreshing;
    private bool _isModalOpen;

    private TreeNodeModel? _currentNode;
    private BrokerAddress? _currentAddress;
    private int _currentMessageLimit = 100;

    private object? _pendingDetailUpdate;
    private PeekedMessage? _pendingMessage;

    public MainWindow(
        ServiceBusConnectionService connectionService,
        ConnectionStore connectionStore,
        MessagePeekService peekService,
        IMessageRequeueService requeueService,
        FavoritesStore favoritesStore,
        SettingsStore settingsStore,
        MessageFormatter formatter,
        ColumnConfigService columnConfigService,
        ApplicationPropertyScanner propertyScanner,
        MessageExportService exportService)
    {
        Title = $"Azure Service Bus Explorer ({Application.QuitKey} to quit)";
        _peekService = peekService;
        _requeueService = requeueService;
        _connectionService = connectionService;
        _formatter = formatter;
        _favoritesStore = favoritesStore;
        _connectionStore = connectionStore;
        _settingsStore = settingsStore;
        _columnConfigService = columnConfigService;
        _propertyScanner = propertyScanner;
        _exportService = exportService;

        X = 0;
        Y = 0;
        Width = Dim.Fill();
        Height = Dim.Fill()! - 1; // Leave room for status bar

        // Left panel - Tree (30% width)
        _treePanel = new TreePanel(connectionService, connectionStore, favoritesStore)
        {
            X = 0,
            Y = 0,
            Width = Dim.Percent(30),
            Height = Dim.Fill(),
            Arrangement = ViewArrangement.RightResizable
        };

        // Right panel container
        var rightPanel = new View
        {
            X = Pos.Right(_treePanel),
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            CanFocus = true,
            TabStop = TabBehavior.TabGroup
        };

        // Message list (top 40% of right panel)
        _messageList = new MessageListView(settingsStore, columnConfigService, propertyScanner)
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Percent(40),
            Arrangement = ViewArrangement.BottomResizable
        };

        // Message detail (bottom 60% of right panel)
        _messageDetail = new MessageDetailView(formatter, settingsStore)
        {
            X = 0,
            Y = Pos.Bottom(_messageList),
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };

        rightPanel.Add(_messageList, _messageDetail);
        Add(_treePanel, rightPanel);

        // Status bar with theme toggle, refresh shortcut, help, and refresh indicator
        _themeShortcut = new Shortcut(Key.F2, GetThemeStatusText(), ToggleTheme);
        _refreshShortcut = new Shortcut(Key.R, "Refresh", HandleRefreshKey);
        var shortcutsShortcut = new Shortcut(Key.Empty, "? Help", ShowShortcutsDialog);
        _refreshingLabel = new Label
        {
            Text = "Refreshing...",
            Visible = false,
            X = Pos.AnchorEnd(15)
        };
        _statusBar = new StatusBar([_themeShortcut, _refreshShortcut, shortcutsShortcut]);
        _statusBar.Add(_refreshingLabel);

        // Wire up events
        _treePanel.NodeSelected += OnNodeSelected;
        _treePanel.AddConnectionClicked += ShowAddConnectionDialog;
        _treePanel.EditConnectionClicked += ShowEditConnectionDialog;
        _treePanel.DeleteConnectionClicked += ShowDeleteConnectionConfirmation;
        _treePanel.RefreshStarted += () =>
        {
            _isTreeRefreshing = true;
            _refreshingLabel.Visible = true;
        };
        _treePanel.RefreshCompleted += () =>
        {
            _isTreeRefreshing = false;
            _refreshingLabel.Visible = false;
        };
        _messageList.MessageSelected += OnMessageSelected;
        _messageList.EditMessageRequested += OnEditMessageRequested;
        _messageList.RequeueSelectedRequested += OnRequeueSelectedRequested;
        _messageList.DeleteSelectedRequested += OnDeleteSelectedRequested;
        _messageList.LimitChanged += OnMessageLimitChanged;
        _messageList.ExportRequested += OnExportRequested;

        // Initialize auto-refresh states from settings
        _treePanel.SetAutoRefreshChecked(_settingsStore.Settings.AutoRefreshTreeCounts);
        _messageList.SetAutoRefreshChecked(_settingsStore.Settings.AutoRefreshMessageList);

        // Wire auto-refresh toggle events
        _treePanel.AutoRefreshTreeCountsToggled += OnTreeAutoRefreshToggled;
        _messageList.AutoRefreshToggled += OnMessageListAutoRefreshToggled;

        // Start timers if enabled
        if (_settingsStore.Settings.AutoRefreshTreeCounts)
        {
            StartTreeRefreshTimer();
        }
        if (_settingsStore.Settings.AutoRefreshMessageList)
        {
            StartMessageListRefreshTimer();
        }

        // Define commands for panel navigation
        // Using existing Command enum values for our custom navigation actions
        // Guard: skip if focus is on text input (shouldn't happen with Application.KeyBindings, but safety check)
        AddCommand(Command.StartOfPage, _ =>  // E - Explorer
        {
            if (IsFocusOnTextInput()) return false;
            SetMessageListHeight(40);
            _treePanel.SetFocus();
            return true;
        });
        AddCommand(Command.EndOfPage, _ =>  // M - Messages
        {
            if (IsFocusOnTextInput()) return false;
            SetMessageListHeight(40);
            _messageList.SetFocus();
            return true;
        });
        AddCommand(Command.PageUp, _ =>  // D - Details
        {
            if (IsFocusOnTextInput()) return false;
            SetMessageListHeight(20);
            _messageDetail.SetFocus();
            return true;
        });
        AddCommand(Command.PageDown, _ =>  // P - Properties tab (only in detail)
        {
            if (IsFocusOnTextInput()) return false;
            if (IsFocusWithinMessageDetail()) { _messageDetail.SwitchToTab(0); return true; }
            return false;
        });
        AddCommand(Command.PageLeft, _ =>  // B - Body tab (only in detail)
        {
            if (IsFocusOnTextInput()) return false;
            if (IsFocusWithinMessageDetail()) { _messageDetail.SwitchToTab(1); return true; }
            return false;
        });

        AddCommand(Command.Select, _ =>  // F - Toggle favorite
        {
            if (IsFocusOnTextInput()) return false;
            ToggleFavorite();
            return true;
        });

        // Register hotkey bindings (work regardless of which child view has focus)
        HotKeyBindings.Add(Key.E, Command.StartOfPage);
        HotKeyBindings.Add(Key.M, Command.EndOfPage);
        HotKeyBindings.Add(Key.D, Command.PageUp);
        HotKeyBindings.Add(Key.P, Command.PageDown);
        HotKeyBindings.Add(Key.B, Command.PageLeft);
        HotKeyBindings.Add(Key.F, Command.Select);

        // Dynamic panel sizing: 20/80 when Details is focused, 40/60 otherwise
        // React to user-initiated focus changes via keyboard and mouse clicks
        _treePanel.MouseClick += (s, e) => SetMessageListHeight(40);
        _messageList.MouseClick += (s, e) => SetMessageListHeight(40);
        _messageDetail.MouseClick += (s, e) => SetMessageListHeight(20);
    }

    private bool IsFocusWithinMessageDetail()
    {
        var focused = Application.Navigation?.GetFocused();
        if (focused == null) return false;

        // Check if focused view is the detail panel itself
        if (focused == _messageDetail) return true;

        // Walk up the parent chain to see if we're within _messageDetail
        var current = focused.SuperView;
        while (current != null)
        {
            if (current == _messageDetail) return true;
            current = current.SuperView;
        }
        return false;
    }

    private static bool IsFocusOnTextInput()
    {
        var focused = Application.Navigation?.GetFocused();
        return focused is TextField or TextView;
    }

    private void SetMessageListHeight(int percent)
    {
        _messageList.Height = Dim.Percent(percent);
        _messageList.SuperView?.SetNeedsDraw();
    }

    public StatusBar StatusBar => _statusBar;

    private string GetThemeStatusText()
    {
        return _settingsStore.Settings.Theme == "dark" ? "Dark" : "Light";
    }

    private void ToggleTheme()
    {
        var newTheme = _settingsStore.Settings.Theme == "dark" ? "light" : "dark";
        _ = Task.Run(async () =>
        {
            try
            {
                await _settingsStore.SetThemeAsync(newTheme);
                Application.Invoke(() =>
                {
                    var scheme = SolarizedTheme.GetScheme(newTheme);
                    Colors.ColorSchemes["Base"] = scheme;
                    Colors.ColorSchemes["Dialog"] = scheme;
                    Colors.ColorSchemes["Menu"] = scheme;
                    Colors.ColorSchemes["Error"] = scheme;
                    ColorScheme = scheme;
                    _themeShortcut.Title = GetThemeStatusText();
                    Application.Top?.SetNeedsDraw();
                });
            }
            catch (Exception ex)
            {
                ShowError("Failed to save theme", ex);
            }
        });
    }

    public void LoadInitialData()
    {
        // Data is already loaded before Application.Init() to avoid sync context deadlock
        _treePanel.LoadRootNodes();
    }

    private void ShowAddConnectionDialog()
    {
        _isModalOpen = true;
        var dialog = new AddConnectionDialog();
        Application.Run(dialog);
        _isModalOpen = false;

        if (dialog.Confirmed && dialog.ConnectionName is not null && dialog.ConnectionString is not null)
        {
            var connection = new ServiceBusConnection(dialog.ConnectionName, dialog.ConnectionString);
            _ = Task.Run(async () =>
            {
                try
                {
                    await _connectionStore.AddAsync(connection);
                    Application.Invoke(() => _treePanel.RefreshConnections());
                }
                catch (Exception ex)
                {
                    ShowError("Failed to save connection", ex);
                }
            });
        }
    }

    private void ShowEditConnectionDialog(string connectionName)
    {
        var existing = _connectionStore.GetByName(connectionName);
        if (existing is null)
        {
            MessageBox.ErrorQuery("Error", $"Connection '{connectionName}' not found", "OK");
            return;
        }

        _isModalOpen = true;
        var dialog = new AddConnectionDialog(existing.Name, existing.ProfileInput);
        Application.Run(dialog);
        _isModalOpen = false;

        if (dialog.Confirmed && dialog.ConnectionName is not null && dialog.ConnectionString is not null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    // If name changed, remove the old one first
                    if (dialog.OriginalName is not null &&
                        !dialog.OriginalName.Equals(dialog.ConnectionName, StringComparison.OrdinalIgnoreCase))
                    {
                        await _connectionStore.RemoveAsync(dialog.OriginalName);
                    }

                    var connection = new ServiceBusConnection(dialog.ConnectionName, dialog.ConnectionString);
                    await _connectionStore.AddAsync(connection);
                    Application.Invoke(() => _treePanel.RefreshConnections());
                }
                catch (Exception ex)
                {
                    ShowError("Failed to save connection", ex);
                }
            });
        }
    }

    private void ShowDeleteConnectionConfirmation(string connectionName)
    {
        _isModalOpen = true;
        var confirmed = false;

        var dialog = new Dialog
        {
            Title = "Delete Connection",
            Width = 50,
            Height = 7
        };

        var messageLabel = new Label
        {
            X = 1,
            Y = 1,
            Text = $"Are you sure you want to delete '{connectionName}'?"
        };

        var deleteButton = new Button { Text = "Delete" };
        deleteButton.Accepting += (s, e) =>
        {
            confirmed = true;
            Application.RequestStop();
        };

        var cancelButton = new Button { Text = "Cancel", IsDefault = true };
        cancelButton.Accepting += (s, e) =>
        {
            Application.RequestStop();
        };

        dialog.Add(messageLabel);
        dialog.AddButton(deleteButton);
        dialog.AddButton(cancelButton);

        // Escape to close
        dialog.KeyDown += (s, e) =>
        {
            if (e.KeyCode == KeyCode.Esc)
            {
                Application.RequestStop();
                e.Handled = true;
            }
        };

        Application.Run(dialog);
        _isModalOpen = false;

        if (confirmed)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await _connectionStore.RemoveAsync(connectionName);
                    Application.Invoke(() => _treePanel.RefreshConnections());
                }
                catch (Exception ex)
                {
                    ShowError("Failed to delete connection", ex);
                }
            });
        }
    }

    private async void OnNodeSelected(TreeNodeModel node)
    {
        _currentNode = node;

        var address = _currentAddress = BrokerAddress.Resolve(node);
        if (address is null)
        {
            _messageList.IsDeadLetterMode = false;
            _messageList.SetEntity(null, null, null);
            _messageList.Clear();
            _messageDetail.Clear();
            return;
        }

        try
        {
            _messageList.IsDeadLetterMode = address.IsDeadLetter;
            _messageList.SetEntity(address.ConnectionName, address.ColumnSettingsPath, address.DisplayName);

            var messagesTask = Task.Run(() => _peekService.PeekMessagesAsync(
                address.ConnectionName,
                address.EntityPath,
                address.TopicName,
                address.IsDeadLetter,
                _currentMessageLimit
            ));

            var totalCountTask = GetTotalMessageCountAsync(address);

            await Task.WhenAll(messagesTask, totalCountTask);

            _messageList.SetTotalMessageCount(totalCountTask.Result);
            _messageList.SetMessages(messagesTask.Result);
        }
        catch (Exception ex)
        {
            MessageBox.ErrorQuery("Error", $"Failed to peek messages: {ex.Message}", "OK");
        }
    }

    private void OnMessageSelected(PeekedMessage message)
    {
        if (_pendingDetailUpdate != null)
        {
            Application.RemoveTimeout(_pendingDetailUpdate);
        }

        _pendingMessage = message;

        _pendingDetailUpdate = Application.AddTimeout(
            TimeSpan.FromMilliseconds(50),
            () =>
            {
                if (_pendingMessage != null)
                {
                    _messageDetail.SetMessage(_pendingMessage);
                }
                _pendingDetailUpdate = null;
                return false;
            });
    }

    private void RefreshCurrentNode()
    {
        if (_currentNode is not null)
        {
            OnNodeSelected(_currentNode);
        }
    }

    private async void OnEditMessageRequested(PeekedMessage message)
    {
        if (_currentAddress is not { IsDeadLetter: true } address)
        {
            return;
        }

        var entityName = address.TopicName ?? address.EntityPath;

        _isModalOpen = true;
        var isDarkTheme = _settingsStore.Settings.Theme == "dark";
        var dialog = new EditMessageDialog(message, entityName, _formatter, isDarkTheme);
        Application.Run(dialog);
        _isModalOpen = false;

        if (!dialog.Confirmed)
        {
            return;
        }

        try
        {
            var modifiedBody = new BinaryData(dialog.EditedBody);

            // Send to original entity
            RequeueResult sendResult;
            if (address.TopicName is not null)
            {
                sendResult = await _requeueService.SendToTopicAsync(
                    address.ConnectionName,
                    address.TopicName,
                    message,
                    modifiedBody);
            }
            else
            {
                sendResult = await _requeueService.SendToQueueAsync(
                    address.ConnectionName,
                    address.EntityPath,
                    message,
                    modifiedBody);
            }

            if (!sendResult.Success)
            {
                MessageBox.ErrorQuery("Error", $"Failed to send message: {sendResult.ErrorMessage}", "OK");
                return;
            }

            // Complete original if Move was selected
            if (dialog.RemoveOriginal)
            {
                RequeueResult completeResult;
                if (address.TopicName is not null)
                {
                    completeResult = await _requeueService.CompleteFromSubscriptionDlqAsync(
                        address.ConnectionName,
                        address.TopicName,
                        address.EntityPath,
                        message.SequenceNumber);
                }
                else
                {
                    completeResult = await _requeueService.CompleteFromQueueDlqAsync(
                        address.ConnectionName,
                        address.EntityPath,
                        message.SequenceNumber);
                }

                if (!completeResult.Success)
                {
                    MessageBox.Query("Warning",
                        $"Message was sent but could not be removed from DLQ: {completeResult.ErrorMessage}",
                        "OK");
                }
            }

            // Refresh message list and tree counts
            RefreshCurrentNode();
            _treePanel.RefreshAllCounts();
        }
        catch (Exception ex)
        {
            MessageBox.ErrorQuery("Error", $"Failed to requeue message: {ex.Message}", "OK");
        }
    }

    private void OnRequeueSelectedRequested()
    {
        if (_currentAddress is not { IsDeadLetter: true } address)
        {
            return;
        }

        var selectedMessages = _messageList.GetSelectedMessages();
        if (selectedMessages.Count == 0)
        {
            return;
        }

        _isModalOpen = true;
        var dialog = new RequeueProgressDialog(
            selectedMessages.Count,
            async (removeOriginals, onProgress) =>
            {
                return await _requeueService.RequeueMessagesAsync(
                    address.ConnectionName,
                    address.EntityPath,
                    address.TopicName,
                    selectedMessages,
                    removeOriginals,
                    onProgress);
            });

        Application.Run(dialog);
        _isModalOpen = false;

        if (dialog.Confirmed)
        {
            // Clear selection and refresh
            _messageList.ClearSelection();
            RefreshCurrentNode();
            _treePanel.RefreshAllCounts();
        }
    }

    private void OnDeleteSelectedRequested()
    {
        if (_currentAddress is not { IsDeadLetter: true } address)
        {
            return;
        }

        var selectedMessages = _messageList.GetSelectedMessages();
        if (selectedMessages.Count == 0)
        {
            return;
        }

        _isModalOpen = true;
        var dialog = new DeleteProgressDialog(
            selectedMessages.Count,
            async (removeOriginals, onProgress) =>
            {
                return await _requeueService.DeleteMessagesAsync(
                    address.ConnectionName,
                    address.EntityPath,
                    address.TopicName,
                    selectedMessages,
                    onProgress);
            });

        Application.Run(dialog);
        _isModalOpen = false;

        if (dialog.Confirmed)
        {
            // Clear selection and refresh
            _messageList.ClearSelection();
            RefreshCurrentNode();
            _treePanel.RefreshAllCounts();
        }
    }

    private void OnMessageLimitChanged(int limit)
    {
        _currentMessageLimit = limit;
        if (_currentNode != null)
        {
            OnNodeSelected(_currentNode);
        }
    }

    private async void OnExportRequested()
    {
        var allMessages = _messageList.GetAllMessages();
        var selectedMessages = _messageList.GetSelectedMessages();

        if (allMessages.Count == 0)
        {
            MessageBox.ErrorQuery("Error", "No messages to export.", "OK");
            return;
        }

        // Build column list: core columns + all application properties from messages
        var columns = _columnConfigService.GetDefaultColumns();

        // Collect all unique application property names from all messages
        var appPropNames = allMessages
            .SelectMany(m => m.ApplicationProperties.Keys)
            .Distinct()
            .OrderBy(k => k)
            .ToList();

        // Add application properties as columns
        foreach (var propName in appPropNames)
        {
            if (!columns.Any(c => c.Name == propName))
            {
                columns.Add(new ColumnConfig(propName, Visible: true, IsApplicationProperty: true));
            }
        }

        _isModalOpen = true;
        var dialog = new ExportDialog(allMessages.Count, selectedMessages.Count, columns);
        Application.Run(dialog);
        _isModalOpen = false;

        if (dialog.Result is null)
        {
            return;
        }

        var messagesToExport = dialog.Result.ExportAll
            ? allMessages
            : selectedMessages;

        // Get or prompt for export directory
        var exportDir = _settingsStore.Settings.ExportDirectory;
        if (string.IsNullOrEmpty(exportDir))
        {
            exportDir = PromptForExportDirectory();
            if (exportDir == null)
            {
                return;
            }
            await _settingsStore.SetExportDirectoryAsync(exportDir);
        }

        // Generate filename: {entity-name}-{timestamp}.db
        var entityName = SanitizeFilename(_currentNode?.EntityPath ?? "messages");
        var timestamp = DateTime.Now.ToString("yyyy-MM-ddTHHmmss");
        var filename = $"{entityName}-{timestamp}.db";
        var filePath = Path.Combine(exportDir, filename);

        try
        {
            await _exportService.ExportAsync(
                messagesToExport,
                dialog.Result.SelectedColumns,
                filePath);

            MessageBox.Query("Export Complete", $"Exported {messagesToExport.Count} messages to:\n{filePath}", "OK");
        }
        catch (Exception ex)
        {
            MessageBox.ErrorQuery("Export Failed", $"Failed to export: {ex.Message}", "OK");
        }
    }

    private static string? PromptForExportDirectory()
    {
        // Default to current working directory
        var defaultDir = Environment.CurrentDirectory;
        string? result = null;

        var inputDialog = new Dialog
        {
            Title = "Export Directory",
            Width = 60,
            Height = 8
        };

        var label = new Label
        {
            Text = "Enter export directory path:",
            X = 1,
            Y = 1
        };

        var textField = new TextField
        {
            Text = defaultDir,
            X = 1,
            Y = 2,
            Width = Dim.Fill(1)
        };

        var okButton = new Button
        {
            Text = "OK",
            X = Pos.Center() - 8,
            Y = 4,
            IsDefault = true
        };
        okButton.Accepting += (s, e) =>
        {
            var path = textField.Text?.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(path))
            {
                MessageBox.ErrorQuery("Error", "Please enter a directory path.", "OK");
                return;
            }
            if (!Directory.Exists(path))
            {
                MessageBox.ErrorQuery("Error", $"Directory does not exist:\n{path}", "OK");
                return;
            }
            result = path;
            Application.RequestStop();
        };

        var cancelButton = new Button
        {
            Text = "Cancel",
            X = Pos.Center() + 4,
            Y = 4
        };
        cancelButton.Accepting += (s, e) => Application.RequestStop();

        inputDialog.Add(label, textField, okButton, cancelButton);
        inputDialog.KeyDown += (s, e) =>
        {
            if (e.KeyCode == KeyCode.Esc)
            {
                Application.RequestStop();
                e.Handled = true;
            }
        };

        Application.Run(inputDialog);
        return result;
    }

    private static string SanitizeFilename(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sanitized = new string(name.Select(c => invalid.Contains(c) ? '-' : c).ToArray());
        return sanitized.ToLowerInvariant();
    }

    private async Task<long?> GetTotalMessageCountAsync(BrokerAddress address)
    {
        try
        {
            var (connection, entity, topic, deadLetter) = address;
            return (topic, deadLetter) switch
            {
                (null, false) => await _connectionService.GetQueueMessageCountAsync(connection, entity),
                (null, true) => await _connectionService.GetQueueDlqMessageCountAsync(connection, entity),
                (_, false) => await _connectionService.GetSubscriptionMessageCountAsync(connection, topic, entity),
                (_, true) => await _connectionService.GetSubscriptionDlqMessageCountAsync(connection, topic, entity)
            };
        }
        catch
        {
            return null;
        }
    }

    private void HandleRefreshKey()
    {
        if (_messageList.HasFocus)
        {
            RefreshCurrentNode();
        }
        else if (_treePanel.HasFocus)
        {
            _treePanel.RefreshAllCounts();
        }
    }

    private void OnTreeAutoRefreshToggled(bool enabled)
    {
        _ = Task.Run(async () =>
        {
            await _settingsStore.SetAutoRefreshTreeCountsAsync(enabled);
        });

        if (enabled)
        {
            StartTreeRefreshTimer();
        }
        else
        {
            StopTreeRefreshTimer();
        }
    }

    private void OnMessageListAutoRefreshToggled(bool enabled)
    {
        _ = Task.Run(async () =>
        {
            await _settingsStore.SetAutoRefreshMessageListAsync(enabled);
        });

        if (enabled)
        {
            StartMessageListRefreshTimer();
        }
        else
        {
            StopMessageListRefreshTimer();
        }
    }

    private void StartTreeRefreshTimer()
    {
        var interval = _settingsStore.Settings.AutoRefreshIntervalSeconds;
        _treeCountdown = interval;
        _treeRefreshTimer?.Dispose();
        _treeRefreshTimer = new System.Timers.Timer(interval * 1000);
        _treeRefreshTimer.Elapsed += (s, e) =>
        {
            _treeCountdown = interval;
            if (AutoRefreshStateHelper.ShouldRefreshTreeCounts(_isTreeRefreshing, _isModalOpen))
            {
                Application.Invoke(() => _treePanel.RefreshAllCounts());
            }
        };
        _treeRefreshTimer.Start();
        StartCountdownDisplayTimer();
    }

    private void StopTreeRefreshTimer()
    {
        _treeRefreshTimer?.Stop();
        _treeRefreshTimer?.Dispose();
        _treeRefreshTimer = null;
        UpdateCountdownDisplayTimer();
    }

    private void StartMessageListRefreshTimer()
    {
        var interval = _settingsStore.Settings.AutoRefreshIntervalSeconds;
        _messageListCountdown = interval;
        _messageListRefreshTimer?.Dispose();
        _messageListRefreshTimer = new System.Timers.Timer(interval * 1000);
        _messageListRefreshTimer.Elapsed += (s, e) =>
        {
            _messageListCountdown = interval;
            if (AutoRefreshStateHelper.ShouldRefreshMessageList(_currentNode, _isMessageListRefreshing, _isModalOpen))
            {
                _isMessageListRefreshing = true;
                Application.Invoke(() =>
                {
                    RefreshCurrentNode();
                    _isMessageListRefreshing = false;
                });
            }
        };
        _messageListRefreshTimer.Start();
        StartCountdownDisplayTimer();
    }

    private void StopMessageListRefreshTimer()
    {
        _messageListRefreshTimer?.Stop();
        _messageListRefreshTimer?.Dispose();
        _messageListRefreshTimer = null;
        UpdateCountdownDisplayTimer();
    }

    private void StartCountdownDisplayTimer()
    {
        if (_countdownDisplayTimer != null) return;

        _countdownDisplayTimer = new System.Timers.Timer(1000);
        _countdownDisplayTimer.Elapsed += (s, e) =>
        {
            // Skip UI updates when a modal dialog is open to avoid cursor/redraw issues
            if (_isModalOpen) return;

            if (_treeRefreshTimer != null)
            {
                _treeCountdown = Math.Max(0, _treeCountdown - 1);
                Application.Invoke(() => _treePanel.UpdateAutoRefreshCountdown(_treeCountdown));
            }
            if (_messageListRefreshTimer != null)
            {
                _messageListCountdown = Math.Max(0, _messageListCountdown - 1);
                Application.Invoke(() => _messageList.UpdateAutoRefreshCountdown(_messageListCountdown));
            }
        };
        _countdownDisplayTimer.Start();
    }

    private void UpdateCountdownDisplayTimer()
    {
        // Stop the countdown display timer if no refresh timers are active
        if (_treeRefreshTimer == null && _messageListRefreshTimer == null)
        {
            _countdownDisplayTimer?.Stop();
            _countdownDisplayTimer?.Dispose();
            _countdownDisplayTimer = null;
        }
    }

    private void ToggleFavorite()
    {
        var node = _treePanel.SelectedNode;
        if (node is null) return;

        // Only allow favoriting actual entities (not roots, connections, etc.)
        if (!CanFavoriteNode(node)) return;

        _ = Task.Run(async () =>
        {
            try
            {
                // For favorites, use SourceEntityType; otherwise use NodeType
                var entityType = node.NodeType == TreeNodeType.Favorite
                    ? node.SourceEntityType!.Value
                    : node.NodeType;

                var favorite = new Favorite(
                    node.ConnectionName!,
                    node.EntityPath!,
                    entityType,
                    node.ParentEntityPath
                );

                if (_favoritesStore.IsFavorite(node.ConnectionName!, node.EntityPath!, node.ParentEntityPath, entityType))
                {
                    await _favoritesStore.RemoveAsync(favorite);
                }
                else
                {
                    await _favoritesStore.AddAsync(favorite);
                }

                Application.Invoke(() => _treePanel.RefreshFavorites());
            }
            catch (Exception ex)
            {
                Application.Invoke(() => ShowError("Failed to toggle favorite", ex));
            }
        });
    }

    private static bool CanFavoriteNode(TreeNodeModel node)
    {
        // Allow toggling on actual entities or on favorites (to unfavorite)
        return node.NodeType is TreeNodeType.Queue or TreeNodeType.QueueDeadLetter
            or TreeNodeType.TopicSubscription or TreeNodeType.TopicSubscriptionDeadLetter
            or TreeNodeType.Favorite;
    }

    private static void ShowError(string title, Exception ex)
    {
        Console.Error.WriteLine($"[ERROR] {title}: {ex.Message}");
        Application.Invoke(() =>
        {
            MessageBox.ErrorQuery(title, ex.Message, "OK");
        });
    }

    private void ShowShortcutsDialog()
    {
        _isModalOpen = true;
        var dialog = new ShortcutsDialog();
        Application.Run(dialog);
        _isModalOpen = false;
    }

    protected override bool OnKeyDown(Key key)
    {
        // Help (? requires shift, so check the rune)
        if (key.AsRune == new Rune('?'))
        {
            ShowShortcutsDialog();
            return true;
        }

        return base.OnKeyDown(key);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            StopTreeRefreshTimer();
            StopMessageListRefreshTimer();
            _countdownDisplayTimer?.Stop();
            _countdownDisplayTimer?.Dispose();
        }
        base.Dispose(disposing);
    }
}
