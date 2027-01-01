using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using ThreadPilot.Models;
using ThreadPilot.Services;
using ThreadPilot.Helpers;

namespace ThreadPilot.ViewModels
{
    public partial class LogViewerViewModel : ObservableObject, IDisposable
    {
        private readonly IActivityAuditService activityAuditService;
        private readonly IEnhancedLoggingService loggingService;
        private readonly IApplicationSettingsService settingsService;
        private readonly ILogger<LogViewerViewModel> logger;
        private bool isActive;
        private bool disposed;

        [ObservableProperty]
        private ObservableCollection<LogEntryDisplayModel> logEntries = new();

        [ObservableProperty]
        private LogEntryDisplayModel? selectedLogEntry;

        [ObservableProperty]
        private string searchText = string.Empty;

        [ObservableProperty]
        private LogLevel selectedLogLevel = LogLevel.Information;

        [ObservableProperty]
        private string selectedCategory = "All";

        [ObservableProperty]
        private DateTime fromDate = DateTime.Today.AddDays(-7);

        [ObservableProperty]
        private DateTime toDate = DateTime.Today;

        private DateTime today = DateTime.Today;

        [ObservableProperty]
        private bool isLoading;

        [ObservableProperty]
        private string statusMessage = UiText.Text("Msg_LogViewer_Ready", "Ready");

        [ObservableProperty]
        private LogFileStatistics? logStatistics;

        [ObservableProperty]
        private bool enableDebugLogging;

        [ObservableProperty]
        private int maxLogFileSizeMb = 10;

        [ObservableProperty]
        private int logRetentionDays = 7;

        [ObservableProperty]
        private bool autoRefresh = true;

        [ObservableProperty]
        private int refreshIntervalSeconds = 30;

        public ObservableCollection<string> AvailableCategories { get; } = new()
        {
            "All",
            "Process",
            "Affinity",
            "Priority",
            "Memory Priority",
            "Rules",
            "Power Plans",
            "Settings",
            "Tweaks",
            "Optimization",
            "Game Boost",
            "Diagnostics",
            "Safety",
        };

        public ObservableCollection<LogLevel> AvailableLogLevels { get; } = new()
        {
            LogLevel.Trace, LogLevel.Debug, LogLevel.Information, LogLevel.Warning, LogLevel.Error, LogLevel.Critical
        };

        public ICommand RefreshLogsCommand { get; }

        public ICommand ClearLogsCommand { get; }

        public ICommand ExportLogsCommand { get; }

        public ICommand CleanupOldLogsCommand { get; }

        public ICommand SaveSettingsCommand { get; }

        public ICommand OpenLogDirectoryCommand { get; }

        public ICommand CopyLogEntryCommand { get; }

        public LogViewerViewModel(
            IActivityAuditService activityAuditService,
            IEnhancedLoggingService loggingService,
            IApplicationSettingsService settingsService,
            ILogger<LogViewerViewModel> logger)
        {
            this.activityAuditService = activityAuditService ?? throw new ArgumentNullException(nameof(activityAuditService));
            this.loggingService = loggingService ?? throw new ArgumentNullException(nameof(loggingService));
            this.settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));

            // Initialize commands
            this.RefreshLogsCommand = new AsyncRelayCommand(this.RefreshLogsAsync);
            this.ClearLogsCommand = new AsyncRelayCommand(this.ClearLogsAsync);
            this.ExportLogsCommand = new AsyncRelayCommand(this.ExportLogsAsync);
            this.CleanupOldLogsCommand = new AsyncRelayCommand(this.CleanupOldLogsAsync);
            this.SaveSettingsCommand = new AsyncRelayCommand(this.SaveSettingsAsync);
            this.OpenLogDirectoryCommand = new RelayCommand(this.OpenLogDirectory);
            this.CopyLogEntryCommand = new RelayCommand<LogEntryDisplayModel>(this.CopyLogEntry);

            // Load initial settings
            this.LoadSettings();
            this.activityAuditService.EntryAdded += this.OnActivityEntryAdded;

            // Start auto-refresh if enabled
            if (this.autoRefresh)
            {
                this.StartAutoRefresh();
            }
        }

        public Task SetActiveAsync(bool active)
        {
            this.isActive = active;
            return active ? this.InitializeAsync() : Task.CompletedTask;
        }

        public async Task InitializeAsync()
        {
            try
            {
                this.IsLoading = true;
                this.StatusMessage = UiText.Text("Msg_LogViewer_LoadingActivity", "Loading activity...");

                await this.RefreshLogsAsync();
                await this.RefreshStatisticsAsync();

                this.StatusMessage = UiText.Text("Msg_LogViewer_Ready", "Ready");
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to initialize log viewer");
                this.StatusMessage = UiText.Text("Msg_LogViewer_Error", "Error: {0}", ex.Message);
            }
            finally
            {
                this.IsLoading = false;
            }
        }

        private async Task RefreshLogsAsync()
        {
            this.FollowToday();
            try
            {
                this.IsLoading = true;
                this.StatusMessage = UiText.Text("Msg_LogViewer_RefreshingActivity", "Refreshing activity...");

                var logEntries = await this.activityAuditService.GetEntriesAsync(this.FromDate, this.EndOfRange);

                // Filter by category and log level
                var filteredEntries = logEntries.Where(entry =>
                    this.ShouldDisplay(entry)).ToList();

                // Convert to display models
                var displayModels = filteredEntries.Select(ToDisplayModel).ToList();

                // PERFORMANCE OPTIMIZATION: Replace collection instead of Clear() + Add() loop
                await InvokeOnUiAsync(() =>
                {
                    this.LogEntries = new ObservableCollection<LogEntryDisplayModel>(displayModels);
                    this.StatusMessage = UiText.Text("Msg_LogViewer_LoadedLogEntries", "Loaded {0} log entries", this.LogEntries.Count);
                });
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to refresh logs");
                this.StatusMessage = UiText.Text("Msg_LogViewer_ErrorRefreshingActivity", "Error refreshing activity: {0}", ex.Message);
            }
            finally
            {
                this.IsLoading = false;
            }
        }

        private async Task RefreshStatisticsAsync()
        {
            try
            {
                this.LogStatistics = await this.loggingService.GetLogStatisticsAsync();
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to refresh log statistics");
            }
        }

        private async Task ClearLogsAsync()
        {
            try
            {
                this.LogEntries.Clear();
                this.StatusMessage = UiText.Text("Msg_LogViewer_ActivityDisplayCleared", "Activity display cleared");
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to clear logs");
                this.StatusMessage = UiText.Text("Msg_LogViewer_ErrorClearingLogs", "Error clearing logs: {0}", ex.Message);
            }
        }

        private async Task ExportLogsAsync()
        {
            this.FollowToday();
            try
            {
                this.IsLoading = true;
                this.StatusMessage = UiText.Text("Msg_LogViewer_ExportingActivity", "Exporting activity...");

                var entries = await this.activityAuditService.GetEntriesAsync(this.FromDate, this.EndOfRange);
                var exportPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                    $"ThreadPilot_Activity_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
                var exportLines = entries.Select(e =>
                    $"{e.Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{e.Severity}] {e.Category}: {e.Message}" +
                    (string.IsNullOrWhiteSpace(e.Details) ? string.Empty : $" ({e.Details})"));
                await File.WriteAllLinesAsync(exportPath, exportLines);
                this.StatusMessage = UiText.Text("Msg_LogViewer_ActivityExportedTo", "Activity exported to: {0}", exportPath);

                await this.activityAuditService.LogInfoAsync(
                    "Diagnostics",
                    UiText.Text("Activity_Exported", "Activity exported to {0}", Path.GetFileName(exportPath)),
                    $"DateRange: {this.FromDate:yyyy-MM-dd} to {this.ToDate:yyyy-MM-dd}");
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to export logs");
                this.StatusMessage = UiText.Text("Msg_LogViewer_ErrorExportingLogs", "Error exporting logs: {0}", ex.Message);
            }
            finally
            {
                this.IsLoading = false;
            }
        }

        private async Task CleanupOldLogsAsync()
        {
            try
            {
                this.IsLoading = true;
                this.StatusMessage = UiText.Text("Msg_LogViewer_CleaningUpOldLogs", "Cleaning up old logs...");

                await this.loggingService.CleanupOldLogsAsync();
                await this.RefreshStatisticsAsync();

                this.StatusMessage = UiText.Text("Msg_LogViewer_OldDiagnosticLogFilesCleaned", "Old diagnostic log files cleaned up successfully");
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to cleanup old logs");
                this.StatusMessage = UiText.Text("Msg_LogViewer_ErrorCleaningUpLogs", "Error cleaning up logs: {0}", ex.Message);
            }
            finally
            {
                this.IsLoading = false;
            }
        }

        private async Task SaveSettingsAsync()
        {
            try
            {
                await this.loggingService.UpdateConfigurationAsync(this.EnableDebugLogging, this.MaxLogFileSizeMb, this.LogRetentionDays);

                this.StatusMessage = UiText.Text("Msg_LogViewer_DiagnosticLoggingSettingsSavedSuccessfully", "Diagnostic logging settings saved successfully");
                await this.activityAuditService.LogInfoAsync(
                    "Diagnostics",
                    UiText.Text("Activity_LoggingSettingsSaved", "Diagnostic logging settings saved"),
                    $"Debug: {this.EnableDebugLogging}, MaxSize: {this.MaxLogFileSizeMb}MB, Retention: {this.LogRetentionDays} days");
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to save logging settings");
                this.StatusMessage = UiText.Text("Msg_LogViewer_ErrorSavingSettings", "Error saving settings: {0}", ex.Message);
            }
        }

        private void OpenLogDirectory()
        {
            try
            {
                var logDirectory = this.loggingService.LogDirectoryPath;
                if (Directory.Exists(logDirectory))
                {
                    System.Diagnostics.Process.Start(
                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                        logDirectory);
                }
                else
                {
                    this.StatusMessage = UiText.Text("Msg_LogViewer_LogDirectoryNotFound", "Log directory not found");
                }
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to open log directory");
                this.StatusMessage = UiText.Text("Msg_LogViewer_ErrorOpeningLogDirectory", "Error opening log directory: {0}", ex.Message);
            }
        }

        private void CopyLogEntry(LogEntryDisplayModel? logEntry)
        {
            if (logEntry == null)
            {
                return;
            }

            try
            {
                var logText = $"[{logEntry.Timestamp:yyyy-MM-dd HH:mm:ss.fff}] [{logEntry.Status}] {logEntry.Category}: {logEntry.Message}";
                if (!string.IsNullOrEmpty(logEntry.Details))
                {
                    logText += $"\nDetails: {logEntry.Details}";
                }

                System.Windows.Clipboard.SetText(logText);
                this.StatusMessage = UiText.Text("Msg_LogViewer_LogEntryCopiedToClipboard", "Log entry copied to clipboard");
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to copy log entry to clipboard");
                this.StatusMessage = UiText.Text("Msg_LogViewer_FailedToCopyLogEntry", "Failed to copy log entry");
            }
        }

        private void LoadSettings()
        {
            var settings = this.settingsService.Settings;
            this.EnableDebugLogging = settings.EnableDebugLogging;
            this.MaxLogFileSizeMb = settings.MaxLogFileSizeMb;
            this.LogRetentionDays = settings.LogRetentionDays;
        }

        private void StartAutoRefresh()
        {
            // Implementation for auto-refresh timer would go here
            // For now, we'll keep it simple without the timer
        }

        public void Dispose()
        {
            if (this.disposed)
            {
                return;
            }

            this.disposed = true;
            this.isActive = false;
            this.activityAuditService.EntryAdded -= this.OnActivityEntryAdded;
        }

        private void OnActivityEntryAdded(object? sender, ActivityAuditEntry entry)
        {
            if (!this.isActive || this.ToDate.Date < this.today || entry.Timestamp < this.FromDate || !this.ShouldDisplay(entry))
            {
                return;
            }

            _ = InvokeOnUiAsync(() =>
            {
                this.LogEntries.Insert(0, ToDisplayModel(entry));
                while (this.LogEntries.Count > 1000)
                {
                    this.LogEntries.RemoveAt(this.LogEntries.Count - 1);
                }

                this.StatusMessage = UiText.Text("Msg_LogViewer_LoadedActivityEntries", "Loaded {0} activity entries", this.LogEntries.Count);
            });
        }

        private bool ShouldDisplay(ActivityAuditEntry entry)
        {
            var categoryMatch = this.SelectedCategory == "All" || entry.Category == this.SelectedCategory;
            var levelMatch = ToLogLevel(entry.Severity) >= this.SelectedLogLevel;
            var searchMatch = string.IsNullOrEmpty(this.SearchText) ||
                entry.Message.Contains(this.SearchText, StringComparison.OrdinalIgnoreCase) ||
                entry.Category.Contains(this.SearchText, StringComparison.OrdinalIgnoreCase) ||
                Views.ActivityTexts.Of(entry.Category).Contains(this.SearchText, StringComparison.OrdinalIgnoreCase) ||
                (entry.Details?.Contains(this.SearchText, StringComparison.OrdinalIgnoreCase) ?? false);

            return categoryMatch && levelMatch && searchMatch;
        }

        private static LogEntryDisplayModel ToDisplayModel(ActivityAuditEntry entry) =>
            new()
            {
                Timestamp = entry.Timestamp,
                Level = ToLogLevel(entry.Severity),
                AuditSeverity = entry.Severity,
                Category = entry.Category,
                Message = entry.Message,
                Details = entry.Details,
            };

        // The app stays open for days: an end date left on "today" moves on with the calendar.
        private void FollowToday()
        {
            if (DateTime.Today == this.today)
            {
                return;
            }

            var follows = this.ToDate.Date == this.today;
            this.today = DateTime.Today;
            if (follows)
            {
                this.ToDate = this.today;
            }
        }

        // The date picked as the end of the range is a day, and that day belongs to the range.
        private DateTime EndOfRange => this.ToDate.Date.AddDays(1).AddTicks(-1);

        partial void OnSearchTextChanged(string value) => this.RefreshIfActive();

        partial void OnFromDateChanged(DateTime value) => this.RefreshIfActive();

        partial void OnToDateChanged(DateTime value) => this.RefreshIfActive();

        partial void OnSelectedCategoryChanged(string value) => this.RefreshIfActive();

        partial void OnSelectedLogLevelChanged(LogLevel value) => this.RefreshIfActive();

        private void RefreshIfActive()
        {
            if (this.isActive)
            {
                _ = InvokeOnUiAsync(async () => await this.RefreshLogsAsync());
            }
        }

        private static Task InvokeOnUiAsync(Action action)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
            {
                action();
                return Task.CompletedTask;
            }

            return dispatcher.InvokeAsync(action).Task;
        }

        private static Task InvokeOnUiAsync(Func<Task> action)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
            {
                return action();
            }

            return dispatcher.InvokeAsync(action).Task.Unwrap();
        }

        private static LogLevel ToLogLevel(ActivityAuditSeverity severity) =>
            severity switch
            {
                ActivityAuditSeverity.Error => LogLevel.Error,
                ActivityAuditSeverity.Warning => LogLevel.Warning,
                _ => LogLevel.Information,
            };
    }

    public class LogEntryDisplayModel
    {
        public DateTime Timestamp { get; set; }

        public LogLevel Level { get; set; }

        public ActivityAuditSeverity? AuditSeverity { get; set; }

        public string Category { get; set; } = string.Empty;

        public string Message { get; set; } = string.Empty;

        public string? Exception { get; set; }

        public string? Details { get; set; }

        public Dictionary<string, object> Properties { get; set; } = new();

        public string Status => this.AuditSeverity?.ToString() ?? this.Level.ToString();

        public bool HasException => !string.IsNullOrEmpty(this.Exception);

        public bool HasDetails => !string.IsNullOrEmpty(this.Details);

        public bool HasProperties => this.Properties.Any();

        public override string ToString() => this.Message;
    }
}

