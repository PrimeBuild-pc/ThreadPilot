namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;

    public class EnhancedLoggingService : IEnhancedLoggingService, IDisposable
    {
        private const int MaxQueuedEntries = 4096;
        private readonly ILogger<EnhancedLoggingService> logger;
        private readonly IApplicationSettingsService settingsService;
        private readonly SemaphoreSlim fileLock = new(1, 1);
        private readonly Queue<LogEntry> logQueue = new();
        private readonly System.Threading.Timer flushTimer;
        private readonly string logDirectory;
        private string currentLogFilePath;
        private int flushScheduled;
        private bool isInitialized;
        private volatile bool disposed;
        private volatile bool isDebugLoggingEnabled;
        private List<LogEntry>? pendingBatch;
        private long? pendingWriteOffset;
        private int droppedEntries;

        // PERFORMANCE IMPROVEMENT: Correlation tracking for better debugging
        internal readonly AsyncLocal<string?> CorrelationId = new();
        internal readonly ConcurrentDictionary<string, DateTime> OperationStartTimes = new();

        public string CurrentLogFilePath => this.currentLogFilePath;

        public string LogDirectoryPath => this.logDirectory;

        public bool IsDebugLoggingEnabled => this.isDebugLoggingEnabled;

        public event EventHandler<CriticalErrorEventArgs>? CriticalErrorOccurred;

        public event EventHandler<LogEntry>? EntryLogged;

        public EnhancedLoggingService(ILogger<EnhancedLoggingService> logger, IApplicationSettingsService settingsService)
            : this(logger, settingsService, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ThreadPilot", "Logs"))
        {
        }

        internal EnhancedLoggingService(
            ILogger<EnhancedLoggingService> logger, IApplicationSettingsService settingsService, string logDirectory)
        {
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
            this.settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));

            // Set up log directory
            this.logDirectory = logDirectory;
            this.currentLogFilePath = this.GetCurrentLogFilePath();

            this.isDebugLoggingEnabled = settingsService.Settings.EnableDebugLogging;
            this.settingsService.SettingsChanged += this.OnSettingsChanged;

            this.flushTimer = new System.Threading.Timer(this.FlushLogs, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        private void OnSettingsChanged(object? sender, ApplicationSettingsChangedEventArgs e)
        {
            this.isDebugLoggingEnabled = e.NewSettings.EnableDebugLogging;
        }

        public async Task InitializeAsync()
        {
            if (this.isInitialized)
            {
                return;
            }

            try
            {
                // Ensure log directory exists
                Directory.CreateDirectory(this.logDirectory);

                // Create initial log file if it doesn't exist
                if (!File.Exists(this.currentLogFilePath))
                {
                    await this.CreateNewLogFileAsync();
                }

                // Log initialization
                await this.LogSystemEventAsync("LoggingService", "Enhanced logging service initialized", LogLevel.Information);

                // Clean up old logs
                await this.CleanupOldLogsAsync();

                this.isInitialized = true;
                this.logger.LogInformation("Enhanced logging service initialized. Log directory: {LogDirectory}", this.logDirectory);
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to initialize enhanced logging service");
                throw;
            }
        }

        public async Task LogPowerPlanChangeAsync(string fromPlan, string toPlan, string reason, string? processName = null)
        {
            var properties = new Dictionary<string, object>
            {
                ["FromPlan"] = fromPlan,
                ["ToPlan"] = toPlan,
                ["Reason"] = reason,
                ["ProcessName"] = processName ?? "N/A",
            };

            var message = processName != null
                ? $"Power plan changed from '{fromPlan}' to '{toPlan}' due to process '{processName}' ({reason})"
                : $"Power plan changed from '{fromPlan}' to '{toPlan}' ({reason})";

            await this.LogStructuredEventAsync("PowerPlan", message, LogLevel.Information, properties);
        }

        public async Task LogProcessMonitoringEventAsync(string eventType, string processName, int processId, string details)
        {
            var properties = new Dictionary<string, object>
            {
                ["EventType"] = eventType,
                ["ProcessName"] = processName,
                ["ProcessId"] = processId,
                ["Details"] = details,
            };

            var message = $"Process monitoring event: {eventType} - {processName} (PID: {processId}) - {details}";
            await this.LogStructuredEventAsync("ProcessMonitoring", message, LogLevel.Information, properties);
        }

        public async Task LogUserActionAsync(string action, string details, string? context = null)
        {
            var properties = new Dictionary<string, object>
            {
                ["Action"] = action,
                ["Details"] = details,
                ["Context"] = context ?? "N/A",
            };

            var message = $"User action: {action} - {details}";
            if (!string.IsNullOrEmpty(context))
            {
                message += $" (Context: {context})";
            }

            await this.LogStructuredEventAsync("UserAction", message, LogLevel.Information, properties);
        }

        public async Task LogSystemEventAsync(string eventType, string message, LogLevel level = LogLevel.Information)
        {
            var properties = new Dictionary<string, object>
            {
                ["EventType"] = eventType,
            };

            await this.LogStructuredEventAsync("System", message, level, properties);
        }

        public async Task LogErrorAsync(Exception exception, string context, Dictionary<string, object>? additionalData = null)
        {
            var properties = new Dictionary<string, object>
            {
                ["Context"] = context,
                ["ExceptionType"] = exception.GetType().Name,
                ["StackTrace"] = exception.StackTrace ?? "N/A",
            };

            if (additionalData != null)
            {
                foreach (var kvp in additionalData)
                {
                    properties[kvp.Key] = kvp.Value;
                }
            }

            var message = $"Error in {context}: {exception.Message}";
            await this.LogStructuredEventAsync("Error", message, LogLevel.Error, properties, exception);

            // Raise critical error event for severe exceptions
            if (exception is OutOfMemoryException or StackOverflowException or AccessViolationException)
            {
                this.CriticalErrorOccurred?.Invoke(this, new CriticalErrorEventArgs(exception, context, additionalData));
            }
        }

        public async Task LogApplicationLifecycleEventAsync(string eventType, string details)
        {
            var properties = new Dictionary<string, object>
            {
                ["EventType"] = eventType,
                ["Details"] = details,
                ["Version"] = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "Unknown",
            };

            var message = $"Application {eventType}: {details}";
            await this.LogStructuredEventAsync("Lifecycle", message, LogLevel.Information, properties);
        }

        public IDisposable BeginScope(string operationName, object? parameters = null)
        {
            var correlationId = Guid.NewGuid().ToString("N")[..8];
            this.CorrelationId.Value = correlationId;
            this.OperationStartTimes[correlationId] = DateTime.UtcNow;

            var parametersDict = parameters != null
                ? JsonSerializer.Serialize(parameters)
                : "{}";

            this.logger.LogInformation(
                "Operation {OperationName} started with correlation {CorrelationId} and parameters {Parameters}",
                operationName, correlationId, parametersDict);

            return new OperationScope(this, operationName, correlationId);
        }

        public string? GetCurrentCorrelationId()
        {
            return this.CorrelationId.Value;
        }

        private async Task LogStructuredEventAsync(string category, string message, LogLevel level, Dictionary<string, object> properties, Exception? exception = null)
        {
            if (!this.isInitialized && category != "System")
            {
                return;
            }

            // Skip debug messages if debug logging is disabled
            if (level == LogLevel.Debug && !this.IsDebugLoggingEnabled)
            {
                return;
            }

            var logEntry = new LogEntry
            {
                Timestamp = DateTime.UtcNow,
                Level = level,
                Category = category,
                Message = message,
                Exception = exception?.ToString(),
                Properties = properties,
                CorrelationId = Thread.CurrentThread.ManagedThreadId.ToString(),
            };

            lock (this.logQueue)
            {
                if (this.disposed)
                {
                    return;
                }

                if (this.logQueue.Count == MaxQueuedEntries)
                {
                    this.logQueue.Dequeue();
                    this.droppedEntries++;
                }

                this.logQueue.Enqueue(logEntry);
            }

            this.EntryLogged?.Invoke(this, logEntry);

            // Force immediate flush for errors and critical events.
            if (level >= LogLevel.Error)
            {
                await this.FlushLogsAsync();
            }
            else
            {
                this.ScheduleFlush();
            }
        }

        private void ScheduleFlush()
        {
            lock (this.logQueue)
            {
                if (!this.disposed && Interlocked.Exchange(ref this.flushScheduled, 1) == 0)
                {
                    this.flushTimer.Change(TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);
                }
            }
        }

        private void FlushLogs(object? state)
        {
            Interlocked.Exchange(ref this.flushScheduled, 0);
            TaskSafety.FireAndForget(this.FlushLogsAsync(), ex =>
            {
                this.logger.LogWarning(ex, "Periodic log flush failed");
            });
        }

        private async Task FlushLogsAsync()
        {
            await this.fileLock.WaitAsync();
            try
            {
                if (this.pendingBatch != null)
                {
                    await this.WritePendingBatchAsync();
                }

                lock (this.logQueue)
                {
                    if (this.logQueue.Count == 0)
                    {
                        return;
                    }
                }

                await this.CheckLogRotationAsync();
                lock (this.logQueue)
                {
                    this.pendingBatch = new List<LogEntry>(this.logQueue);
                    this.logQueue.Clear();
                }

                await this.WritePendingBatchAsync();
                var dropped = 0;
                lock (this.logQueue)
                {
                    dropped = this.droppedEntries;
                    this.droppedEntries = 0;
                }

                if (dropped > 0)
                {
                    this.logger.LogWarning("Dropped {Count} queued diagnostic events while logging was backed up", dropped);
                }
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to flush logs to file");
                this.ScheduleFlush();
            }
            finally
            {
                this.fileLock.Release();
            }
        }

        private async Task WritePendingBatchAsync()
        {
            var content = string.Join(Environment.NewLine, this.pendingBatch!.Select(this.FormatLogEntry)) + Environment.NewLine;

            // Entries can arrive before InitializeAsync, and the folder can be deleted while the app runs.
            Directory.CreateDirectory(this.logDirectory);
            await using (var file = new FileStream(this.currentLogFilePath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read, 4096, useAsync: true))
            {
                if (this.pendingWriteOffset is long offset && file.Length > offset)
                {
                    // A failed append can leave part of this batch in the file.
                    file.SetLength(offset);
                }

                file.Position = file.Length;
                this.pendingWriteOffset = file.Position;
                await file.WriteAsync(Encoding.UTF8.GetBytes(content));
                await file.FlushAsync();
            }

            this.pendingWriteOffset = null;
            this.pendingBatch = null;
        }

        private string FormatLogEntry(LogEntry entry)
        {
            var logData = new
            {
                timestamp = entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                level = entry.Level.ToString(),
                category = entry.Category,
                message = entry.Message,
                exception = entry.Exception,
                properties = entry.Properties,
                correlationId = entry.CorrelationId,
            };

            return JsonSerializer.Serialize(logData, new JsonSerializerOptions { WriteIndented = false });
        }

        private async Task CheckLogRotationAsync()
        {
            var fileInfo = new FileInfo(this.currentLogFilePath);
            var maxSizeBytes = Math.Clamp(this.settingsService.Settings.MaxLogFileSizeMb, 1, 1024) * 1024L * 1024L;

            if (fileInfo.Exists && fileInfo.Length > maxSizeBytes)
            {
                // Rotate log file
                var rotatedPath = Path.Combine(this.logDirectory, $"ThreadPilot_{DateTime.UtcNow:yyyyMMdd_HHmmss}.log");
                File.Move(this.currentLogFilePath, rotatedPath);
                await this.CreateNewLogFileAsync();
            }
        }

        private async Task CreateNewLogFileAsync()
        {
            this.currentLogFilePath = this.GetCurrentLogFilePath();
            await File.WriteAllTextAsync(this.currentLogFilePath, $"# ThreadPilot Log File - Created {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC{Environment.NewLine}");
        }

        private string GetCurrentLogFilePath()
        {
            return Path.Combine(this.logDirectory, "ThreadPilot.log");
        }

        private string[] GetLogFiles() =>
            Directory.Exists(this.logDirectory) ? Directory.GetFiles(this.logDirectory, "*.log") : Array.Empty<string>();

        public async Task<List<LogEntry>> GetRecentLogEntriesAsync(int count = 100)
        {
            return await this.GetLogEntriesAsync(DateTime.UtcNow.AddDays(-1), DateTime.UtcNow);
        }

        public async Task<List<LogEntry>> GetLogEntriesAsync(DateTime fromDate, DateTime toDate)
        {
            var entries = new List<LogEntry>();

            await this.fileLock.WaitAsync();
            try
            {
                var logFiles = this.GetLogFiles()
                    .OrderByDescending(f => new FileInfo(f).CreationTime);

                foreach (var logFile in logFiles)
                {
                    var fileEntries = await this.ReadLogEntriesFromFileAsync(logFile, fromDate, toDate);
                    entries.AddRange(fileEntries);
                }

                return entries.OrderByDescending(e => e.Timestamp).Take(1000).ToList();
            }
            finally
            {
                this.fileLock.Release();
            }
        }

        private async Task<List<LogEntry>> ReadLogEntriesFromFileAsync(string filePath, DateTime fromDate, DateTime toDate)
        {
            var entries = new List<LogEntry>();

            try
            {
                var lines = await File.ReadAllLinesAsync(filePath);
                foreach (var line in lines)
                {
                    if (line.StartsWith("#") || string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    try
                    {
                        var logData = JsonSerializer.Deserialize<JsonElement>(line);
                        var timestamp = DateTime.Parse(logData.GetProperty("timestamp").GetString()!);

                        if (timestamp >= fromDate && timestamp <= toDate)
                        {
                            var entry = new LogEntry
                            {
                                Timestamp = timestamp,
                                Level = Enum.Parse<LogLevel>(logData.GetProperty("level").GetString()!),
                                Category = logData.GetProperty("category").GetString()!,
                                Message = logData.GetProperty("message").GetString()!,
                                Exception = logData.TryGetProperty("exception", out var ex) ? ex.GetString() : null,
                                CorrelationId = logData.TryGetProperty("correlationId", out var cid) ? cid.GetString() : null,
                            };

                            if (logData.TryGetProperty("properties", out var props))
                            {
                                entry.Properties = JsonSerializer.Deserialize<Dictionary<string, object>>(props.GetRawText()) ?? new();
                            }

                            entries.Add(entry);
                        }
                    }
                    catch
                    {
                        // Skip malformed log entries
                    }
                }
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Failed to read log entries from file: {FilePath}", filePath);
            }

            return entries;
        }

        public async Task CleanupOldLogsAsync() =>
            await this.DeleteLogFilesOlderThanAsync(TimeSpan.FromDays(Math.Clamp(this.settingsService.Settings.LogRetentionDays, 1, 365))).ConfigureAwait(false);

        public async Task<int> DeleteLogFilesOlderThanAsync(TimeSpan age)
        {
            await this.fileLock.WaitAsync();
            try
            {
                var deleted = 0;
                var retentionDate = DateTime.UtcNow - age;
                var logFiles = this.GetLogFiles();

                foreach (var logFile in logFiles)
                {
                    var fileInfo = new FileInfo(logFile);
                    if (fileInfo.CreationTimeUtc < retentionDate && Path.GetFileName(logFile) != "ThreadPilot.log" && !string.Equals(Path.GetFullPath(logFile), Path.GetFullPath(this.currentLogFilePath), StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            File.Delete(logFile);
                            deleted++;
                            this.logger.LogDebug("Deleted old log file: {LogFile}", logFile);
                        }
                        catch (Exception ex)
                        {
                            this.logger.LogWarning(ex, "Failed to delete old log file: {LogFile}", logFile);
                        }
                    }
                }

                return deleted;
            }
            finally
            {
                this.fileLock.Release();
            }
        }

        public async Task<LogFileStatistics> GetLogStatisticsAsync()
        {
            await this.fileLock.WaitAsync();
            try
            {
                var stats = new LogFileStatistics();
                var logFiles = this.GetLogFiles();

                stats.TotalLogFiles = logFiles.Length;

                foreach (var logFile in logFiles)
                {
                    var fileInfo = new FileInfo(logFile);
                    stats.TotalLogSizeBytes += fileInfo.Length;

                    if (Path.GetFileName(logFile) == "ThreadPilot.log")
                    {
                        stats.CurrentFileSizeBytes = fileInfo.Length;
                    }

                    if (stats.OldestLogDate == default || fileInfo.CreationTime < stats.OldestLogDate)
                    {
                        stats.OldestLogDate = fileInfo.CreationTime;
                    }

                    if (fileInfo.CreationTime > stats.NewestLogDate)
                    {
                        stats.NewestLogDate = fileInfo.CreationTime;
                    }
                }

                return stats;
            }
            finally
            {
                this.fileLock.Release();
            }
        }

        public async Task<string> ExportLogsAsync(DateTime fromDate, DateTime toDate, string? exportPath = null)
        {
            exportPath ??= Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                $"ThreadPilot_Logs_{DateTime.Now:yyyyMMdd_HHmmss}.txt");

            var entries = await this.GetLogEntriesAsync(fromDate, toDate);
            var exportLines = entries.Select(e => $"{e.Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{e.Level}] {e.Category}: {e.Message}");

            await File.WriteAllLinesAsync(exportPath, exportLines);
            return exportPath;
        }

        public async Task UpdateConfigurationAsync(bool enableDebugLogging, int maxFileSizeMb, int retentionDays)
        {
            await this.settingsService.EditSettingsAsync(draft =>
            {
                draft.EnableDebugLogging = enableDebugLogging;
                draft.MaxLogFileSizeMb = maxFileSizeMb;
                draft.LogRetentionDays = retentionDays;
            });
            await this.LogSystemEventAsync("Configuration", $"Logging configuration updated: Debug={enableDebugLogging}, MaxSize={maxFileSizeMb}MB, Retention={retentionDays}days");
        }

        public void Dispose()
        {
            lock (this.logQueue)
            {
                if (this.disposed)
                {
                    return;
                }

                this.disposed = true;
                this.flushTimer.Dispose();
            }

            this.settingsService.SettingsChanged -= this.OnSettingsChanged;
            Task.Run(this.FlushLogsAsync).Wait(TimeSpan.FromSeconds(5));
            // Timer callbacks may already be waiting on the managed gate.
        }
    }

    internal class OperationScope : IDisposable
    {
        private readonly EnhancedLoggingService loggingService;
        private readonly string operationName;
        private readonly string correlationId;
        private readonly DateTime startTime;
        private bool disposed;

        public OperationScope(EnhancedLoggingService loggingService, string operationName, string correlationId)
        {
            this.loggingService = loggingService;
            this.operationName = operationName;
            this.correlationId = correlationId;
            this.startTime = DateTime.UtcNow;
        }

        public void Dispose()
        {
            if (this.disposed)
            {
                return;
            }

            var duration = DateTime.UtcNow - this.startTime;
            this.loggingService.OperationStartTimes.TryRemove(this.correlationId, out _);
            this.loggingService.CorrelationId.Value = null;

            // Use the public logging method instead of accessing private _logger
            _ = this.loggingService.LogSystemEventAsync(
                "OperationCompleted",
                $"Operation {this.operationName} completed with correlation {this.correlationId} in {duration.TotalMilliseconds}ms");

            this.disposed = true;
        }
    }
}

