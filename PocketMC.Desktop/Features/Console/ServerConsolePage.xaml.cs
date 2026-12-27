using PocketMC.Domain.Storage;
using PocketMC.Desktop.Core.Interfaces;
using PocketMC.Desktop.Localization;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using Wpf.Ui.Controls;
using PocketMC.Application.Interfaces;
using PocketMC.Application.Services.Console;
using PocketMC.Desktop.Features.Shell.Interfaces;
using PocketMC.Domain.Models;
using PocketMC.Application.Services.Instances;
using PocketMC.Infrastructure.Instances;
using PocketMC.Desktop.Features.Intelligence;
using PocketMC.Application.Interfaces.AI;
using PocketMC.Infrastructure.Telemetry;
using PocketMC.Application.Services.Shell;
using PocketMC.Infrastructure.Tunnel;
using PocketMC.Desktop.Features.Tunnel;
using Microsoft.Extensions.DependencyInjection;
using PocketMC.Desktop.Features.Players;
using PocketMC.Application.Services.Players;
using PocketMC.Infrastructure.Players;


namespace PocketMC.Desktop.Features.Console
{
    /// <summary>
    /// Represents a single log line with colorization.
    /// </summary>
    public enum LogLevel
    {
        Chat,
        Trace,
        Debug,
        Info,
        Warn,
        Error,
        System
    }

    public class LogLine
    {
        public string Text { get; set; } = string.Empty;
        public Brush TextColor { get; set; } = Brushes.LightGray;
        public LogLevel Level { get; set; } = LogLevel.Info;
    }

    /// <summary>
    /// Dedicated console page for viewing server output and sending commands.
    /// Uses DispatcherTimer batching for high-performance rendering.
    /// </summary>
    public partial class ServerConsolePage : Page, INotifyPropertyChanged, ITitleBarContextSource, ISupportsKeyboardBackNavigation
    {
        private readonly IAppNavigationService _navigationService;
        private readonly InstanceMetadata _metadata;
        private readonly ServerProcess? _serverProcess;
        private readonly string _instancePath;
        private readonly IServerLifecycleService _lifecycleService;
        private readonly InstanceTunnelOrchestrator _tunnelOrchestrator;
        private readonly AgentProvisioningService _agentProvisioning;
        private readonly ApplicationState _applicationState;
        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<ServerConsolePage> _logger;
        private readonly SessionSummarizationService _summarizationService;
        private readonly ILlmProviderFactory _providerFactory;
        private readonly IResourceMonitorService _resourceMonitor;
        private readonly ConsoleLogHistoryService _logHistoryService;
        private readonly ConcurrentQueue<LogLine> _pendingLines = new();
        private readonly DispatcherTimer _flushTimer;
        private int _maxLogLines = 5000;
        private ScrollViewer? _shellScrollViewer;
        private ScrollViewer? _logScrollViewer;
        private ScrollBarVisibility _originalShellVerticalScrollBarVisibility;
        private ScrollBarVisibility _originalShellHorizontalScrollBarVisibility;
        private bool _isShellScrollLocked;

        public ObservableCollection<LogLine> Logs { get; } = new();
        public ObservableCollection<LogLine> FilteredLogs { get; } = new();
        private readonly System.Collections.Generic.List<string> _commandHistory = new();
        private int _historyIndex = -1;
        private string _pendingCommandText = string.Empty;
        private CommandAutocompleteResult _autocompleteResult = CommandAutocompleteResult.Empty;
        private bool _suppressAutocomplete;
        private bool _isBrowsingHistory;
        private Window? _hostWindow;

        public string ServerName => _metadata.Name;
        private bool IsLiveProcess => _serverProcess != null &&
                                      _serverProcess.State != ServerState.Stopped &&
                                      _serverProcess.State != ServerState.Crashed;

        public string StatusText => _serverProcess?.State switch
        {
            ServerState.Online => "● Online",
            ServerState.Installing => "◉ Installing...",
            ServerState.Starting => "◉ Starting...",
            ServerState.Stopping => "◉ Stopping...",
            ServerState.Crashed => "✖ Crashed",
            null => "● Last session",
            _ => "● Stopped"
        };
        public Brush StatusColor => _serverProcess?.State switch
        {
            ServerState.Online => Brushes.LimeGreen,
            ServerState.Installing => Brushes.DeepSkyBlue,
            ServerState.Starting or ServerState.Stopping => Brushes.Orange,
            ServerState.Crashed => Brushes.Red,
            _ => Brushes.Gray
        };
        public string? TitleBarContextTitle => ServerName;
        public string? TitleBarContextStatusText => StatusText;
        public Brush? TitleBarContextStatusBrush => StatusColor;

        // --- Modern Filtering State ---
        private bool _isFilterChat = true;
        private bool _isFilterInfo = true;
        private bool _isFilterWarn = true;
        private bool _isFilterError = true;
        private bool _isFilterSystem = true;
        private bool _isRegexEnabled = false;

        public bool IsFilterChat { get => _isFilterChat; set { if (SetProperty(ref _isFilterChat, value)) ApplyFilters(); } }
        public bool IsFilterInfo { get => _isFilterInfo; set { if (SetProperty(ref _isFilterInfo, value)) ApplyFilters(); } }
        public bool IsFilterWarn { get => _isFilterWarn; set { if (SetProperty(ref _isFilterWarn, value)) ApplyFilters(); } }
        public bool IsFilterError { get => _isFilterError; set { if (SetProperty(ref _isFilterError, value)) ApplyFilters(); } }
        public bool IsFilterSystem { get => _isFilterSystem; set { if (SetProperty(ref _isFilterSystem, value)) ApplyFilters(); } }
        public bool IsRegexEnabled { get => _isRegexEnabled; set { if (SetProperty(ref _isRegexEnabled, value)) ApplyFilters(); } }

        public bool CanStopServer => _serverProcess?.State == ServerState.Online || _serverProcess?.State == ServerState.Starting || _serverProcess?.State == ServerState.Installing;
        public bool CanUseLiveServerControls => IsLiveProcess && _serverProcess?.State == ServerState.Online;
        public bool IsReadOnlySessionLog => !IsLiveProcess;
        public string PlayerStatus => $"{(_serverProcess?.PlayerCount ?? 0)} / {_metadata.MaxPlayers}";
        public event Action? TitleBarContextChanged;

        public ServerConsolePage(
            IAppNavigationService navigationService,
            IServerLifecycleService lifecycleService,
            InstanceTunnelOrchestrator tunnelOrchestrator,
            AgentProvisioningService agentProvisioning,
            InstanceMetadata metadata,
            string instancePath,
            ApplicationState applicationState,
            IServiceProvider serviceProvider,
            SessionSummarizationService summarizationService,
            ILlmProviderFactory providerFactory,
            IResourceMonitorService resourceMonitor,
            ConsoleLogHistoryService logHistoryService,
            ILogger<ServerConsolePage> logger)
            : this(
                navigationService,
                lifecycleService,
                tunnelOrchestrator,
                agentProvisioning,
                metadata,
                null,
                instancePath,
                applicationState,
                serviceProvider,
                summarizationService,
                providerFactory,
                resourceMonitor,
                logHistoryService,
                logger)
        {
        }

        public ServerConsolePage(
            IAppNavigationService navigationService,
            IServerLifecycleService lifecycleService,
            InstanceTunnelOrchestrator tunnelOrchestrator,
            AgentProvisioningService agentProvisioning,
            InstanceMetadata metadata,
            ServerProcess? serverProcess,
            string instancePath,
            ApplicationState applicationState,
            IServiceProvider serviceProvider,
            SessionSummarizationService summarizationService,
            ILlmProviderFactory providerFactory,
            IResourceMonitorService resourceMonitor,
            ConsoleLogHistoryService logHistoryService,
            ILogger<ServerConsolePage> logger)
        {
            _navigationService = navigationService;
            _lifecycleService = lifecycleService;
            _tunnelOrchestrator = tunnelOrchestrator;
            _agentProvisioning = agentProvisioning;
            _metadata = metadata;
            _serverProcess = serverProcess;
            _instancePath = instancePath;
            _applicationState = applicationState;
            _serviceProvider = serviceProvider;
            _summarizationService = summarizationService;
            _providerFactory = providerFactory;
            _resourceMonitor = resourceMonitor;
            _logHistoryService = logHistoryService;
            _logger = logger;

            _maxLogLines = _applicationState.Settings.ConsoleBufferSize;
            if (_maxLogLines <= 0) _maxLogLines = 5000;

            InitializeComponent();
            DataContext = this;

            // Subscribe to output events
            if (_serverProcess != null)
            {
                _serverProcess.OnOutputLine += OnOutputReceived;
                _serverProcess.OnErrorLine += OnErrorReceived;
                _serverProcess.OnStateChanged += OnStateChanged;
                _serverProcess.OnServerCrashed += OnServerCrashed;
                _serverProcess.OnOnlinePlayersUpdated += OnOnlinePlayersUpdated;
            }

            // Flush timer: 100ms interval for batched UI updates
            _flushTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(100)
            };
            _flushTimer.Tick += FlushPendingLines;
            _flushTimer.Start();
            Loaded += ServerConsolePage_Loaded;
            Unloaded += ServerConsolePage_Unloaded;

            // Resource monitoring
            _resourceMonitor.InstanceMetricsUpdated += OnMetricsUpdated;

            // Intelligence: listen to summarization events and load existing summary
            _summarizationService.SummarizationStarted += OnSummarizationStarted;
            _summarizationService.SummarizationCompleted += OnSummarizationCompleted;
            InitializeAiSummaryState();

            ReadOnlyLogInfoBar.Visibility = IsReadOnlySessionLog ? Visibility.Visible : Visibility.Collapsed;

            // 1. Load the configured tail of session history without blocking the UI.
            _ = LoadSessionLogHistoryAsync();

            // 2. Drain and CLEAR the transient buffer
            // We clear it because the log file already contains these lines (autoflush is on)
            if (_serverProcess != null)
            {
                if (_serverProcess.OutputBuffer is ConcurrentQueue<string> queue) { while (queue.TryDequeue(out _)) { } }
            }

            // 3. If in crashed state, show the crash banner immediately (NET-10)
            if (_serverProcess?.State == ServerState.Crashed && !string.IsNullOrEmpty(_serverProcess.CrashContext))
            {
                TxtCrashLog.Text = _serverProcess.CrashContext;
                CrashBanner.Visibility = Visibility.Visible;
            }

        }

        private void ServerConsolePage_Loaded(object sender, RoutedEventArgs e)
        {
            _hostWindow = Window.GetWindow(this);
            if (_hostWindow != null)
            {
                _hostWindow.LocationChanged += HostWindow_MovedOrResized;
                _hostWindow.SizeChanged += HostWindow_MovedOrResized;
                _hostWindow.Deactivated += HostWindow_Deactivated;
            }

            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                LockShellScrollHost();
                EnsureLogScrollViewer();
                if (TxtCommand.IsEnabled)
                {
                    TxtCommand.Focus();
                }
                else
                {
                    TxtLogSearch.Focus();
                }
            }));
        }

        private void ServerConsolePage_Unloaded(object sender, RoutedEventArgs e)
        {
            CloseSuggestionsPopup();
            if (_hostWindow != null)
            {
                _hostWindow.LocationChanged -= HostWindow_MovedOrResized;
                _hostWindow.SizeChanged -= HostWindow_MovedOrResized;
                _hostWindow.Deactivated -= HostWindow_Deactivated;
                _hostWindow = null;
            }
            UnlockShellScrollHost();
            DetachHandlers();
        }

        private void HostWindow_MovedOrResized(object? sender, EventArgs e) => CloseSuggestionsPopup();
        private void HostWindow_Deactivated(object? sender, EventArgs e) => CloseSuggestionsPopup();



        private void OnOutputReceived(string line)
        {
            _pendingLines.Enqueue(ColorizeLogLine(line));
            if (LineMayAffectPlayerStatus(line))
            {
                Dispatcher.InvokeAsync(() => OnPropertyChanged(nameof(PlayerStatus)));
            }
        }

        private void OnErrorReceived(string line)
        {
            _pendingLines.Enqueue(new LogLine { Text = line, TextColor = Brushes.Red, Level = LogLevel.Error });
        }

        private void OnStateChanged(ServerState state)
        {
            // Fire-and-forget: this fires from background event threads and must not
            // block them on a possibly-busy UI thread.
            Dispatcher.InvokeAsync(() =>
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(StatusColor));
                OnPropertyChanged(nameof(CanStopServer));
                OnPropertyChanged(nameof(CanUseLiveServerControls));
                OnPropertyChanged(nameof(IsReadOnlySessionLog));
                OnPropertyChanged(nameof(PlayerStatus));
                ReadOnlyLogInfoBar.Visibility = IsReadOnlySessionLog ? Visibility.Visible : Visibility.Collapsed;
                TitleBarContextChanged?.Invoke();

                if (state == ServerState.Starting)
                {
                    CrashBanner.Visibility = Visibility.Collapsed;
                }

                if (state != ServerState.Online)
                {
                    CloseSuggestionsPopup();
                }
            });
        }

        private void OnServerCrashed(string crashContext)
        {
            Dispatcher.InvokeAsync(() =>
            {
                TxtCrashLog.Text = crashContext;
                CrashBanner.Visibility = Visibility.Visible;

                // Reset scroll to top
                var scroll = FindDescendant<ScrollViewer>(CrashBanner);
                scroll?.ScrollToHome();
            });
        }

        private void BtnDismissCrash_Click(object sender, RoutedEventArgs e)
        {
            CrashBanner.Visibility = Visibility.Collapsed;
        }

        private void FlushPendingLines(object? sender, EventArgs e)
        {
            int count = 0;
            bool addedToFiltered = false;

            // Defensive: if massively behind (e.g. installer flood), drain to prevent OOM
            if (_pendingLines.Count > 2000)
            {
                while (_pendingLines.Count > 200)
                    _pendingLines.TryDequeue(out _);
            }

            while (_pendingLines.TryDequeue(out var line) && count < 200)
            {
                Logs.Add(line);
                if (PassesFilter(line))
                {
                    LogParagraph.Inlines.Add(new System.Windows.Documents.Run(line.Text + Environment.NewLine) { Foreground = line.TextColor });
                    addedToFiltered = true;
                }
                count++;
            }

            // Trim old lines
            int excess = Logs.Count - _maxLogLines;
            for (int i = 0; i < excess; i++)
            {
                var removed = Logs[0];
                Logs.RemoveAt(0);
                if (PassesFilter(removed))
                {
                    if (LogParagraph.Inlines.Count > 0)
                    {
                        LogParagraph.Inlines.Remove(LogParagraph.Inlines.FirstInline);
                    }
                }
            }

            // Auto-scroll to bottom of the RichTextBox
            if (addedToFiltered && LogRichTextBox != null && (BtnAutoScroll?.IsChecked ?? true))
            {
                LogRichTextBox.ScrollToEnd();
            }
        }

        private bool PassesFilter(LogLine line)
        {
            // 1. Severity/Level Toggles
            bool passesToggle = line.Level switch
            {
                LogLevel.Chat => IsFilterChat,
                LogLevel.Info => IsFilterInfo,
                LogLevel.Warn => IsFilterWarn,
                LogLevel.Error => IsFilterError,
                LogLevel.System => IsFilterSystem,
                _ => true
            };
            if (!passesToggle) return false;

            // 2. Search Logic
            if (string.IsNullOrWhiteSpace(TxtLogSearch?.Text)) return true;
            string query = TxtLogSearch.Text;

            return ConsoleLogFilter.MatchesSearch(line.Text, query, IsRegexEnabled);
        }

        private void TxtLogSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyFilters();
        }

        private void CmbLogFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ApplyFilters();
        }

        private void ApplyFilters()
        {
            if (LogParagraph == null) return;

            LogParagraph.Inlines.Clear();
            foreach (var line in Logs)
            {
                if (PassesFilter(line))
                {
                    LogParagraph.Inlines.Add(new System.Windows.Documents.Run(line.Text + Environment.NewLine) { Foreground = line.TextColor });
                }
            }

            if (LogParagraph.Inlines.Count > 0 && (BtnAutoScroll?.IsChecked ?? true))
                LogRichTextBox?.ScrollToEnd();
        }

        private async System.Threading.Tasks.Task LoadSessionLogHistoryAsync()
        {
            try
            {
                ConsoleLogReadResult result = await _logHistoryService.LoadSessionTailAsync(
                    _instancePath,
                    _maxLogLines,
                    preferCurrentSession: true,
                    isLive: IsLiveProcess);

                int autoListSuppressCounter = 0;
                bool suppressingListResponse = false;

                int? pendingMultilinePlayerCount = null;
                var pendingMultilinePlayerNames = new System.Collections.Generic.List<string>();
                var pendingMultilineStyle = PlayerListContinuationStyle.None;
                var playerListParser = new PlayerListParser();

                foreach (string line in result.Lines)
                {
                    string sanitizedLine = LogSanitizer.SanitizeConsoleLine(line);
                    bool shouldSuppress = false;

                    if (suppressingListResponse && pendingMultilinePlayerCount.HasValue)
                    {
                        if (playerListParser.TryParseContinuationLine(sanitizedLine, pendingMultilineStyle, out string playerName))
                        {
                            pendingMultilinePlayerNames.Add(playerName);
                            shouldSuppress = true;

                            if (pendingMultilinePlayerNames.Count >= pendingMultilinePlayerCount.Value)
                            {
                                pendingMultilinePlayerCount = null;
                                pendingMultilinePlayerNames.Clear();
                                pendingMultilineStyle = PlayerListContinuationStyle.None;
                                suppressingListResponse = false;
                            }
                        }
                        else
                        {
                            pendingMultilinePlayerCount = null;
                            pendingMultilinePlayerNames.Clear();
                            pendingMultilineStyle = PlayerListContinuationStyle.None;
                            suppressingListResponse = false;
                        }
                    }

                    if (!shouldSuppress)
                    {
                        bool isListResponse = ServerProcess.IsListResponseLine(sanitizedLine);
                        if (isListResponse)
                        {
                            autoListSuppressCounter++;

                            if (autoListSuppressCounter >= 100)
                            {
                                autoListSuppressCounter = 0;
                                suppressingListResponse = false;
                                shouldSuppress = false;
                            }
                            else
                            {
                                suppressingListResponse = true;
                                shouldSuppress = true;

                                var parseResult = playerListParser.ParseLine(sanitizedLine, _metadata.ServerType);
                                if (parseResult != null && !parseResult.IsComplete)
                                {
                                    pendingMultilinePlayerCount = parseResult.OnlinePlayerCount;
                                    pendingMultilinePlayerNames.Clear();
                                    pendingMultilineStyle = parseResult.ContinuationStyle;
                                }
                                else
                                {
                                    pendingMultilinePlayerCount = null;
                                    pendingMultilinePlayerNames.Clear();
                                    pendingMultilineStyle = PlayerListContinuationStyle.None;
                                }
                            }
                        }
                        else
                        {
                            suppressingListResponse = false;
                        }
                    }

                    if (!shouldSuppress)
                    {
                        if (pendingMultilinePlayerCount.HasValue)
                        {
                            if (playerListParser.TryParseContinuationLine(sanitizedLine, pendingMultilineStyle, out string playerName))
                            {
                                pendingMultilinePlayerNames.Add(playerName);
                                if (pendingMultilinePlayerNames.Count >= pendingMultilinePlayerCount.Value)
                                {
                                    pendingMultilinePlayerCount = null;
                                    pendingMultilinePlayerNames.Clear();
                                    pendingMultilineStyle = PlayerListContinuationStyle.None;
                                }
                            }
                            else
                            {
                                pendingMultilinePlayerCount = null;
                                pendingMultilinePlayerNames.Clear();
                                pendingMultilineStyle = PlayerListContinuationStyle.None;
                            }
                        }
                        else
                        {
                            var parseResult = playerListParser.ParseLine(sanitizedLine, _metadata.ServerType);
                            if (parseResult != null && !parseResult.IsComplete)
                            {
                                pendingMultilinePlayerCount = parseResult.OnlinePlayerCount;
                                pendingMultilinePlayerNames.Clear();
                                pendingMultilineStyle = parseResult.ContinuationStyle;
                            }
                        }
                    }

                    if (!shouldSuppress)
                    {
                        _pendingLines.Enqueue(ColorizeLogLine(sanitizedLine));
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to load the session log history for {ServerName}.", _metadata.Name);
            }
        }

        private LogLevel _lastLevel = LogLevel.Info;

        /// <summary>
        /// Applies regex colorization and severity level based on log tags.
        /// </summary>
        private LogLine ColorizeLogLine(string text)
        {
            LogLevel level = LogLineClassifier.Classify(text, _lastLevel);
            Brush color = GetBrushForLogLine(text, level);

            _lastLevel = level;
            return new LogLine { Text = text, TextColor = color, Level = level };
        }

        private static Brush GetBrushForLogLine(string text, LogLevel level)
        {
            if (text.Contains("Done (", StringComparison.Ordinal) || text.Contains("Server started", StringComparison.OrdinalIgnoreCase) || text.Contains("Minecraft JAR has been successfully downloaded", StringComparison.OrdinalIgnoreCase))
            {
                return Brushes.LimeGreen;
            }

            return level switch
            {
                LogLevel.Error => Brushes.OrangeRed,
                LogLevel.Warn => Brushes.Goldenrod,
                LogLevel.Debug => Brushes.Cyan,
                LogLevel.Trace => Brushes.Gray,
                LogLevel.Chat => Brushes.LightSkyBlue,
                LogLevel.System => Brushes.CornflowerBlue,
                _ => Brushes.LightGray
            };
        }

        private async void BtnSend_Click(object sender, RoutedEventArgs e)
        {
            await SendCommand();
        }

        public bool HandleBackNavigation()
        {
            if (!_navigationService.NavigateBack())
            {
                return _navigationService.NavigateToDashboard();
            }
            return true;
        }

        private void Page_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // Escape to dismiss command suggestions, clear active command input, or go back
            if (e.Key == Key.Escape)
            {
                if (CommandSuggestionsPopup.IsOpen)
                {
                    CloseSuggestionsPopup();
                    e.Handled = true;
                    return;
                }

                if (TxtCommand.IsFocused && !string.IsNullOrEmpty(TxtCommand.Text))
                {
                    SetCommandTextSafely(string.Empty);
                    e.Handled = true;
                    return;
                }

                if (HandleBackNavigation())
                {
                    e.Handled = true;
                    return;
                }
            }

            // Intercept '/' key (Oem2 or Divide) to focus command box
            if ((e.Key == Key.Oem2 || e.Key == Key.Divide) && !TxtCommand.IsFocused)
            {
                TxtCommand.Focus();
                e.Handled = true; // Don't print the '/' in the box - it's a focus shortcut
                return;
            }

            // Ctrl + F to focus search logs
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                TxtLogSearch.Focus();
                TxtLogSearch.SelectAll();
                e.Handled = true;
                return;
            }

            // Ctrl + L to clear screen logs
            if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control)
            {
                Logs.Clear();
                FilteredLogs.Clear();
                LogParagraph?.Inlines.Clear();
                e.Handled = true;
                return;
            }
        }

        private void BtnAnalyzeSelection_Click(object sender, RoutedEventArgs e)
        {
            if (LogRichTextBox == null || string.IsNullOrWhiteSpace(LogRichTextBox.Selection.Text))
            {
                PocketMC.Desktop.Infrastructure.AppDialog.ShowWarning(L.T("No Selection"), L.T("Please highlight some text in the console to analyze."));
                return;
            }

            string selectedText = LogRichTextBox.Selection.Text;
            _ = PerformAIAnalysisAsync(selectedText);
        }

        private void TxtCommand_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressAutocomplete) return;

            _isBrowsingHistory = false;
            _historyIndex = -1;
            RefreshCommandSuggestions(includeAllWhenEmpty: false);
        }

        private void TxtCommand_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!CanUseLiveServerControls) return;

            if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control)
            {
                _isBrowsingHistory = false;
                RefreshCommandSuggestions(includeAllWhenEmpty: true);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Tab)
            {
                if (!CommandSuggestionsPopup.IsOpen && !string.IsNullOrWhiteSpace(TxtCommand.Text))
                {
                    RefreshCommandSuggestions(includeAllWhenEmpty: false);
                }

                if (_autocompleteResult.Suggestions.Count > 0)
                {
                    CommandSuggestionItem? selected = SuggestionsList.SelectedItem as CommandSuggestionItem
                        ?? _autocompleteResult.Suggestions[0];
                    ApplySelectedSuggestion(selected);
                    e.Handled = true;
                }
                return;
            }

            if ((e.Key == Key.Up || e.Key == Key.Down) &&
                CommandSuggestionsPopup.IsOpen &&
                SuggestionsList.Items.Count > 0 &&
                !_isBrowsingHistory)
            {
                int count = SuggestionsList.Items.Count;
                int current = SuggestionsList.SelectedIndex;
                int next = e.Key == Key.Down
                    ? (current < 0 || current >= count - 1 ? 0 : current + 1)
                    : (current <= 0 ? count - 1 : current - 1);

                SuggestionsList.SelectedIndex = next;
                SuggestionsList.ScrollIntoView(SuggestionsList.SelectedItem);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape && CommandSuggestionsPopup.IsOpen)
            {
                CloseSuggestionsPopup();
                e.Handled = true;
            }
        }

        private void TxtCommand_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (e.NewFocus is DependencyObject target &&
                (ReferenceEquals(target, SuggestionsList) || FindAncestor<ListBox>(target) == SuggestionsList))
            {
                return;
            }

            CloseSuggestionsPopup();
        }

        private void SuggestionItem_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is ListBoxItem { DataContext: CommandSuggestionItem item })
            {
                ApplySelectedSuggestion(item);
                TxtCommand.Focus();
                e.Handled = true;
            }
        }

        private void RefreshCommandSuggestions(bool includeAllWhenEmpty)
        {
            if (!CanUseLiveServerControls)
            {
                CloseSuggestionsPopup();
                return;
            }

            IReadOnlyList<string> players = _serverProcess?.OnlinePlayerNames ?? Array.Empty<string>();
            _autocompleteResult = CommandAutocompleteService.GetSuggestions(
                TxtCommand.Text,
                _metadata.ServerType,
                players,
                includeAllWhenEmpty);

            if (!_autocompleteResult.ShouldShowPopup)
            {
                CloseSuggestionsPopup();
                return;
            }

            if (!string.IsNullOrEmpty(_autocompleteResult.UsageSyntax))
            {
                TxtCommandUsageSyntax.Text = _autocompleteResult.UsageSyntax;
                TxtCommandUsageHint.Text = _autocompleteResult.ActiveArgumentHint ?? _autocompleteResult.CommandDescription ?? string.Empty;
                TxtCommandUsageHint.Visibility = string.IsNullOrWhiteSpace(TxtCommandUsageHint.Text) ? Visibility.Collapsed : Visibility.Visible;
                CommandUsageHeader.Visibility = Visibility.Visible;
            }
            else
            {
                CommandUsageHeader.Visibility = Visibility.Collapsed;
            }

            SuggestionsList.ItemsSource = _autocompleteResult.Suggestions;
            if (_autocompleteResult.Suggestions.Count > 0)
            {
                SuggestionsList.Visibility = Visibility.Visible;
                SuggestionsList.SelectedIndex = 0;
                SuggestionsList.ScrollIntoView(_autocompleteResult.Suggestions[0]);
            }
            else
            {
                SuggestionsList.Visibility = Visibility.Collapsed;
            }

            CommandSuggestionsPopup.IsOpen = true;
        }

        private void ApplySelectedSuggestion(CommandSuggestionItem item)
        {
            (string newText, int caretIndex) = CommandAutocompleteService.ApplySuggestion(
                TxtCommand.Text ?? string.Empty,
                _autocompleteResult,
                item);

            _isBrowsingHistory = false;
            _suppressAutocomplete = true;
            try
            {
                TxtCommand.Text = newText;
                TxtCommand.CaretIndex = Math.Clamp(caretIndex, 0, newText.Length);
            }
            finally
            {
                _suppressAutocomplete = false;
            }

            RefreshCommandSuggestions(includeAllWhenEmpty: false);
        }

        private void SetCommandTextSafely(string text)
        {
            _suppressAutocomplete = true;
            try
            {
                TxtCommand.Text = text;
                TxtCommand.CaretIndex = text.Length;
            }
            finally
            {
                _suppressAutocomplete = false;
            }
        }

        private void CloseSuggestionsPopup()
        {
            if (CommandSuggestionsPopup != null && CommandSuggestionsPopup.IsOpen)
            {
                CommandSuggestionsPopup.IsOpen = false;
            }
        }

        private async void TxtCommand_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                await SendCommand();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape)
            {
                if (CommandSuggestionsPopup.IsOpen)
                {
                    CloseSuggestionsPopup();
                    e.Handled = true;
                    return;
                }

                if (!string.IsNullOrEmpty(TxtCommand.Text))
                {
                    SetCommandTextSafely(string.Empty);
                }
                else
                {
                    HandleBackNavigation();
                }
                e.Handled = true;
                return;
            }

            // Command history navigation
            if (e.Key == Key.Up || e.Key == Key.Down)
            {
                if (_commandHistory.Count == 0) return;

                if (_historyIndex == -1) // Moving from current text to history
                    _pendingCommandText = TxtCommand.Text;

                if (e.Key == Key.Up)
                {
                    _historyIndex++;
                    if (_historyIndex >= _commandHistory.Count)
                        _historyIndex = _commandHistory.Count - 1;
                }
                else // Key.Down
                {
                    _historyIndex--;
                    if (_historyIndex < -1)
                        _historyIndex = -1;
                }

                _isBrowsingHistory = _historyIndex >= 0;
                CloseSuggestionsPopup();

                string nextText = _historyIndex == -1
                    ? _pendingCommandText
                    : _commandHistory[_commandHistory.Count - 1 - _historyIndex];
                SetCommandTextSafely(nextText);

                e.Handled = true;
            }
        }

        private void TxtLogSearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (!string.IsNullOrEmpty(TxtLogSearch.Text))
                {
                    TxtLogSearch.Text = string.Empty;
                }
                else
                {
                    Keyboard.ClearFocus();
                }
                e.Handled = true;
            }
        }



        private async void BtnCopyLogs_Click(object sender, RoutedEventArgs e)
        {
            var allText = string.Join(Environment.NewLine, Logs.Select(l => l.Text));
            if (!string.IsNullOrEmpty(allText))
            {
                bool ok = await PocketMC.Desktop.Infrastructure.ClipboardHelper.TrySetTextAsync(allText);
                if (!ok)
                    PocketMC.Desktop.Infrastructure.AppDialog.ShowWarning(L.T("Clipboard Error"), L.T("Failed to copy logs. The clipboard may be locked by another application."));
            }
        }

        private async void BtnCopyCrash_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(TxtCrashLog.Text))
            {
                bool ok = await PocketMC.Desktop.Infrastructure.ClipboardHelper.TrySetTextAsync(TxtCrashLog.Text);
                if (!ok)
                    PocketMC.Desktop.Infrastructure.AppDialog.ShowWarning(L.T("Clipboard Error"), L.T("Failed to copy. The clipboard may be locked by another application."));
            }
        }

        private async void BtnCrashAiAnalyze_Click(object sender, RoutedEventArgs e)
        {
            string crashContext = _serverProcess?.CrashContext ?? TxtCrashLog.Text;
            if (!string.IsNullOrWhiteSpace(crashContext))
            {
                await PerformAIAnalysisAsync(crashContext);
            }
        }

        private async System.Threading.Tasks.Task SendCommand()
        {
            if (!IsLiveProcess || _serverProcess == null) return;

            string command = TxtCommand.Text.Trim();
            if (string.IsNullOrEmpty(command)) return;

            // Strip leading '/' before sending to the server console (implicit)
            if (command.StartsWith('/')) command = command.Substring(1);
            if (string.IsNullOrEmpty(command)) return;

            // Update history
            if (_commandHistory.Count == 0 || _commandHistory[^1] != command)
                _commandHistory.Add(command);

            _historyIndex = -1;
            _isBrowsingHistory = false;
            CloseSuggestionsPopup();

            // Echo the command in the log
            Logs.Add(new LogLine { Text = $"> {command}", TextColor = Brushes.CornflowerBlue });
            SetCommandTextSafely(string.Empty);

            try
            {
                await _serverProcess.WriteInputAsync(command);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to send command '{Command}' to {ServerName}.", command, _metadata.Name);
                Logs.Add(new LogLine { Text = $"[ERROR] Failed to send command: {ex.Message}", TextColor = Brushes.Red });
            }
        }

        private void BtnBack_Click(object sender, RoutedEventArgs e)
        {
            if (!_navigationService.NavigateBack())
            {
                _navigationService.NavigateToDashboard();
            }
        }

        private void BtnPlayers_Click(object sender, RoutedEventArgs e)
        {
            var viewModel = _serverProcess != null
                ? ActivatorUtilities.CreateInstance<PlayerManagementViewModel>(_serviceProvider, _metadata, _serverProcess)
                : ActivatorUtilities.CreateInstance<PlayerManagementViewModel>(_serviceProvider, _metadata);

            var page = ActivatorUtilities.CreateInstance<PlayerManagementPage>(_serviceProvider, viewModel);
            _navigationService.NavigateToDetailPage(page, $"Players: {_metadata.Name}", DetailRouteKind.PlayerManagement, DetailBackNavigation.PreviousDetail);
        }

        private async void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            if (!IsLiveProcess || _serverProcess == null) return;

            try
            {
                await _serverProcess.StopAsync();
            }
            catch (Exception ex)
            {
                Logs.Add(new LogLine { Text = $"[ERROR] Stop failed: {ex.Message}", TextColor = Brushes.Red });
            }
        }

        private async void BtnRestart_Click(object sender, RoutedEventArgs e)
        {
            if (!IsLiveProcess) return;

            try
            {
                if (_metadata.AutoCreatePlayitTunnel)
                {
                    var agentState = await _agentProvisioning.GetConnectionStateAsync();
                    if (agentState != PocketMC.Infrastructure.Tunnel.AgentConnectionState.Connected && agentState != PocketMC.Infrastructure.Tunnel.AgentConnectionState.Connecting)
                    {
                        var dialog = new PocketMC.Desktop.Features.Tunnel.PreStartAgentWarningWindow(_agentProvisioning)
                        {
                            Owner = System.Windows.Application.Current.MainWindow
                        };
                        dialog.Show();
                        var dialogResult = await dialog.WaitForResultAsync();
                        if (!dialogResult)
                        {
                            return;
                        }
                    }
                }

                if (!await _tunnelOrchestrator.EnsureSimpleVoiceChatBeforeStartAsync(_metadata))
                {
                    return;
                }

                Logs.Add(new LogLine { Text = "[PocketMC] Initiating manual restart...", TextColor = Brushes.Cyan });
                await _lifecycleService.RestartAsync(_metadata.Id);
            }
            catch (Exception ex)
            {
                Logs.Add(new LogLine { Text = $"[ERROR] Restart failed: {ex.Message}", TextColor = Brushes.Red });
            }
        }

        private void DetachHandlers()
        {
            _flushTimer.Stop();
            _summarizationService.SummarizationStarted -= OnSummarizationStarted;
            _summarizationService.SummarizationCompleted -= OnSummarizationCompleted;

            if (_serverProcess != null)
            {
                _serverProcess.OnOutputLine -= OnOutputReceived;
                _serverProcess.OnErrorLine -= OnErrorReceived;
                _serverProcess.OnStateChanged -= OnStateChanged;
                _serverProcess.OnServerCrashed -= OnServerCrashed;
                _serverProcess.OnOnlinePlayersUpdated -= OnOnlinePlayersUpdated;
            }
        }

        private void OnOnlinePlayersUpdated(System.Collections.Generic.IReadOnlyList<string> names, DateTime updatedAtUtc)
        {
            Dispatcher.InvokeAsync(() =>
            {
                OnPropertyChanged(nameof(PlayerStatus));
                if (CommandSuggestionsPopup.IsOpen)
                {
                    RefreshCommandSuggestions(includeAllWhenEmpty: false);
                }
            });
        }

        private static bool LineMayAffectPlayerStatus(string line)
        {
            return line.Contains(" joined the game", StringComparison.OrdinalIgnoreCase) ||
                   line.Contains(" left the game", StringComparison.OrdinalIgnoreCase) ||
                   line.Contains("Player connected:", StringComparison.OrdinalIgnoreCase) ||
                   line.Contains("Player disconnected:", StringComparison.OrdinalIgnoreCase) ||
                   line.Contains("players online", StringComparison.OrdinalIgnoreCase) ||
                   line.Contains("Players connected", StringComparison.OrdinalIgnoreCase) ||
                   line.Contains("Online players", StringComparison.OrdinalIgnoreCase);
        }

        private void LockShellScrollHost()
        {
            if (_isShellScrollLocked)
            {
                return;
            }

            _shellScrollViewer = FindAncestor<ScrollViewer>(this);
            if (_shellScrollViewer == null)
            {
                return;
            }

            _originalShellVerticalScrollBarVisibility = _shellScrollViewer.VerticalScrollBarVisibility;
            _originalShellHorizontalScrollBarVisibility = _shellScrollViewer.HorizontalScrollBarVisibility;
            _shellScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _shellScrollViewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _isShellScrollLocked = true;
        }

        private void UnlockShellScrollHost()
        {
            if (!_isShellScrollLocked || _shellScrollViewer == null)
            {
                return;
            }

            _shellScrollViewer.VerticalScrollBarVisibility = _originalShellVerticalScrollBarVisibility;
            _shellScrollViewer.HorizontalScrollBarVisibility = _originalShellHorizontalScrollBarVisibility;
            _shellScrollViewer = null;
            _isShellScrollLocked = false;
        }

        private void EnsureLogScrollViewer()
        {
            _logScrollViewer ??= FindDescendant<ScrollViewer>(LogRichTextBox);
        }

        private void BtnCloseAiPanel_Click(object sender, RoutedEventArgs e)
        {
            ToggleAiPanel(false);
        }

        private bool _isAiPanelOpen;

        private void ToggleAiPanel(bool open)
        {
            _isAiPanelOpen = open;
            AiPanelColumn.Width = open ? new GridLength(420) : new GridLength(0);
        }

        private void InitializeAiSummaryState()
        {
            if (_summarizationService.IsSummarizing(_instancePath))
            {
                ToggleAiPanel(true);
                TxtAiStatus.Text = L.T("Generating session summary...");
                TxtAiStatus.Visibility = Visibility.Visible;
                AiProgress.Visibility = Visibility.Visible;
                TxtAiResponse.Markdown = string.Empty;
            }
            else
            {
                var latest = _summarizationService.GetLatestSummary(_instancePath);
                if (latest != null && !string.IsNullOrWhiteSpace(latest.Content))
                {
                    TxtAiResponse.Markdown = latest.Content;
                }
            }
        }

        private void OnSummarizationStarted(string serverDir)
        {
            if (!string.Equals(serverDir, _instancePath, StringComparison.OrdinalIgnoreCase)) return;

            Dispatcher.InvokeAsync(() =>
            {
                ToggleAiPanel(true);
                TxtAiStatus.Text = L.T("Generating session summary...");
                TxtAiStatus.Visibility = Visibility.Visible;
                AiProgress.Visibility = Visibility.Visible;
                TxtAiResponse.Markdown = string.Empty;
            });
        }

        private void OnSummarizationCompleted(string serverDir, SummarizationResult result)
        {
            if (!string.Equals(serverDir, _instancePath, StringComparison.OrdinalIgnoreCase)) return;

            Dispatcher.InvokeAsync(() =>
            {
                TxtAiStatus.Visibility = Visibility.Collapsed;
                AiProgress.Visibility = Visibility.Collapsed;

                if (result.Success && result.Summary != null)
                {
                    TxtAiResponse.Markdown = result.Summary.Content;
                    ToggleAiPanel(true);
                }
                else
                {
                    TxtAiResponse.Markdown = L.F("Summarization failure: {0}", result.Error);
                }
            });
        }

        private async void BtnAiSummary_Click(object sender, RoutedEventArgs e)
        {
            if (_summarizationService.IsSummarizing(_instancePath))
            {
                ToggleAiPanel(true);
                return;
            }

            if (!_isAiPanelOpen && !string.IsNullOrWhiteSpace(TxtAiResponse.Markdown))
            {
                ToggleAiPanel(true);
                return;
            }

            await SummarizeSessionAsync();
        }

        private async System.Threading.Tasks.Task PerformAIAnalysisAsync(string contextText)
        {
            ToggleAiPanel(true);
            TxtAiStatus.Text = L.T("Analyzing text...");
            TxtAiStatus.Visibility = Visibility.Visible;
            AiProgress.Visibility = Visibility.Visible;
            TxtAiResponse.Markdown = string.Empty;

            try
            {
                if (!_applicationState.Settings.IsAiConfigured())
                {
                    TxtAiResponse.Markdown = "Error: AI not configured in App Settings. Please configure an API Key or select Ollama.";
                    return;
                }
                var apiKey = _applicationState.Settings.GetCurrentAiKey() ?? string.Empty;

                var provider = _providerFactory.ParseProvider(_applicationState.Settings.AiProvider);

                string prompt = @"You are a Minecraft Server Expert. Analyze the following log snippet and explain:
1. What the error or message is in simple terms.
2. The most likely cause.
3. How to fix it (be specific).

Keep the response brief, formatted in Markdown, and easily readable.

Logs:
";

                var result = await _providerFactory.GetProvider(provider).GenerateCompletionAsync(apiKey, _applicationState.Settings.GetCurrentAiModel() ?? "", _applicationState.Settings.GetCurrentAiEndpoint() ?? "", prompt, contextText);

                if (result.Success)
                    TxtAiResponse.Markdown = result.Content;
                else
                    TxtAiResponse.Markdown = L.F("Analysis failure: {0}", result.Error);
            }
            catch (Exception ex)
            {
                TxtAiResponse.Markdown = L.F("Unexpected error: {0}", ex.Message);
            }
            finally
            {
                TxtAiStatus.Visibility = Visibility.Collapsed;
                AiProgress.Visibility = Visibility.Collapsed;
            }
        }

        private async System.Threading.Tasks.Task SummarizeSessionAsync()
        {
            if (_summarizationService.IsSummarizing(_instancePath))
            {
                ToggleAiPanel(true);
                return;
            }

            var logPath = _logHistoryService.GetSessionLogPath(_instancePath, preferCurrentSession: true);
            if (logPath != null && System.IO.File.Exists(logPath))
            {
                var fileInfo = new System.IO.FileInfo(logPath);
                // ~1.5MB threshold (roughly 15k-20k lines depending on log format)
                if (fileInfo.Length > 1_500_000)
                {
                    bool continueAi = PocketMC.Desktop.Infrastructure.AppDialog.Confirm(
                        "Long Session Detected",
                        "Your server session is very long. Summarizing it using AI will require a large number of tokens and may increase your AI usage costs.\n\nDo you want to continue?");

                    if (!continueAi)
                    {
                        return; // exit silently
                    }
                }
            }

            ToggleAiPanel(true);
            TxtAiStatus.Text = L.T("Generating session summary...");
            TxtAiStatus.Visibility = Visibility.Visible;
            AiProgress.Visibility = Visibility.Visible;
            TxtAiResponse.Markdown = string.Empty;

            try
            {
                if (!_applicationState.Settings.IsAiConfigured())
                {
                    TxtAiResponse.Markdown = "Error: AI not configured in App Settings. Please configure an API Key or select Ollama.";
                    return;
                }
                var apiKey = _applicationState.Settings.GetCurrentAiKey() ?? string.Empty;

                var provider = _providerFactory.ParseProvider(_applicationState.Settings.AiProvider);

                var result = await _summarizationService.SummarizeAsync(
                    _instancePath,
                    _metadata.Name,
                    provider,
                    apiKey,
                    _applicationState.Settings.GetCurrentAiModel(),
                    _applicationState.Settings.GetCurrentAiEndpoint(),
                    _serverProcess?.StartTime ?? DateTime.UtcNow.AddHours(-1),
                    DateTime.UtcNow);

                if (result.Success && result.Summary != null)
                    TxtAiResponse.Markdown = result.Summary.Content;
                else
                    TxtAiResponse.Markdown = L.F("Summarization failure: {0}", result.Error);
            }
            catch (Exception ex)
            {
                TxtAiResponse.Markdown = L.F("Unexpected error: {0}", ex.Message);
            }
            finally
            {
                TxtAiStatus.Visibility = Visibility.Collapsed;
                AiProgress.Visibility = Visibility.Collapsed;
            }
        }

        private void OnMetricsUpdated(object? sender, InstanceMetricsUpdatedEventArgs e)
        {
            if (e.InstanceId != _metadata.Id) return;

            // Fires from the resource-monitor timer thread — fire-and-forget so the timer
            // thread never blocks on a busy UI thread.
            Dispatcher.InvokeAsync(() =>
            {
                var usage = e.Metrics.RamUsageMb;
                var max = _metadata.MaxRamMb;

                if (max > 0 && usage > max * 0.8)
                {
                    ResourceWarningBar.Visibility = Visibility.Visible;
                }
                else
                {
                    ResourceWarningBar.Visibility = Visibility.Collapsed;
                }
            });
        }

        private async void BtnOptimize_Click(object sender, RoutedEventArgs e)
        {
            if (!IsLiveProcess || _serverProcess == null) return;

            try
            {
                var proc = _serverProcess.GetInternalProcess();
                if (proc != null && !proc.HasExited)
                {
                    proc.PriorityClass = ProcessPriorityClass.High;

                    // Best effort: trigger Java GC via console command
                    if (_metadata.Compatibility.IsJavaEngine)
                    {
                        await _serverProcess.WriteInputAsync("gc");
                        await _serverProcess.WriteInputAsync("spark gc"); // if spark profiler is present
                    }

                    ResourceWarningBar.Title = L.T("Optimization Applied");
                    ResourceWarningBar.Message = L.T("Process priority set to High and GC sweep requested.");
                    ResourceWarningBar.Severity = InfoBarSeverity.Success;

                    await System.Threading.Tasks.Task.Delay(3000);
                    ResourceWarningBar.Visibility = Visibility.Collapsed;

                    // Reset for next warning
                    ResourceWarningBar.Title = L.T("High Resource Usage");
                    ResourceWarningBar.Message = L.T("Your server is using over 80% of its assigned RAM. Performance may be impacted.");
                    ResourceWarningBar.Severity = InfoBarSeverity.Warning;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to optimize resources for instance {InstanceId}.", _metadata.Id);
            }
        }

        private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
        {
            while (current != null)
            {
                current = VisualTreeHelper.GetParent(current);
                if (current is T ancestor)
                {
                    return ancestor;
                }
            }

            return null;
        }

        private static T? FindDescendant<T>(DependencyObject? current) where T : DependencyObject
        {
            if (current == null)
            {
                return null;
            }

            int childCount = VisualTreeHelper.GetChildrenCount(current);
            for (int i = 0; i < childCount; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(current, i);
                if (child is T match)
                {
                    return match;
                }

                T? nestedMatch = FindDescendant<T>(child);
                if (nestedMatch != null)
                {
                    return nestedMatch;
                }
            }

            return null;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        protected void OnPropertyChanged(string prop) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));

        protected bool SetProperty<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
        {
            if (Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(propertyName ?? string.Empty);
            return true;
        }
    }
}







