namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using Microsoft.Win32;
    using ThreadPilot.Models;
    using ThreadPilot.Helpers;

    public class ProcessMonitorManagerService : IProcessMonitorManagerService
    {
        private readonly IProcessMonitorService processMonitorService;
        private readonly IProcessPowerPlanAssociationService associationService;
        private readonly IPowerPlanService powerPlanService;
        private readonly INotificationService notificationService;
        private readonly IApplicationSettingsService settingsService;
        private readonly IProcessService processService;
        private readonly ICoreMaskService coreMaskService;
        private readonly IAffinityApplyService affinityApplyService;
        private readonly IPersistentRuleAutoApplyService persistentRuleAutoApplyService;
        private readonly PowerPlanTransitionGate powerPlanTransitionGate;
        private readonly ILogger<ProcessMonitorManagerService> logger;
        private readonly IEnhancedLoggingService enhancedLogger;
        private readonly ICpuLoadRuleService? cpuLoadRuleService;
        private readonly object lockObject = new();

        private readonly ConcurrentDictionary<int, AssociatedProcess> runningAssociatedProcesses = new();
        private readonly System.Threading.Timer delayTimer;
        private readonly SemaphoreSlim powerPlanChangeSemaphore = new(1, 1);
        private readonly SemaphoreSlim stateMutationSemaphore = new(1, 1);

        private CancellationTokenSource automationLifetime = new();
        private volatile bool isRunning;
        private string status = "Stopped";
        private bool disposed;
        private ProcessMonitorConfiguration? configuration;
        private int pendingPowerPlanReevaluation;

        private static readonly AsyncLocal<bool> WritingPlan = new();
        private ReplacedPowerPlan? replacedPlan;
        private readonly IPowerModeService? powerModeService;
        private readonly IActivityAuditService? activityAuditService;
        private string? refusedPlanGuid;

        public event EventHandler<ProcessPowerPlanChangeEventArgs>? ProcessPowerPlanChanged;

        public event EventHandler<ServiceStatusEventArgs>? ServiceStatusChanged;

        public event EventHandler? DecisionChanged;

        /// <summary>Gets a value indicating whether the plan being written is the rules' own, not the user's.</summary>
        internal static bool IsWritingPlan => WritingPlan.Value;

        public ReplacedPowerPlan? ReplacedPlan => this.replacedPlan;

        public PowerPlanDecision? LastDecision { get; private set; }

        public bool IsRunning => this.isRunning;

        public string Status => this.status;

        public IEnumerable<ProcessModel> RunningAssociatedProcesses => this.runningAssociatedProcesses.Values.Select(tracked => tracked.Process);

        private System.Windows.Forms.PowerLineStatus lastPowerLine = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus;

        public ProcessMonitorManagerService(
            IProcessMonitorService processMonitorService,
            IProcessPowerPlanAssociationService associationService,
            IPowerPlanService powerPlanService,
            INotificationService notificationService,
            IApplicationSettingsService settingsService,
            IProcessService processService,
            ICoreMaskService coreMaskService,
            IAffinityApplyService affinityApplyService,
            IPersistentRuleAutoApplyService persistentRuleAutoApplyService,
            PowerPlanTransitionGate powerPlanTransitionGate,
            ILogger<ProcessMonitorManagerService> logger,
            IEnhancedLoggingService enhancedLogger,
            ICpuLoadRuleService? cpuLoadRuleService = null,
            IPowerModeService? powerModeService = null,
            IActivityAuditService? activityAuditService = null)
        {
            this.activityAuditService = activityAuditService;
            this.powerModeService = powerModeService;
            this.cpuLoadRuleService = cpuLoadRuleService;
            this.processMonitorService = processMonitorService ?? throw new ArgumentNullException(nameof(processMonitorService));
            this.associationService = associationService ?? throw new ArgumentNullException(nameof(associationService));
            this.powerPlanService = powerPlanService ?? throw new ArgumentNullException(nameof(powerPlanService));
            this.notificationService = notificationService ?? throw new ArgumentNullException(nameof(notificationService));
            this.settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
            this.processService = processService ?? throw new ArgumentNullException(nameof(processService));
            this.coreMaskService = coreMaskService ?? throw new ArgumentNullException(nameof(coreMaskService));
            this.affinityApplyService = affinityApplyService ?? throw new ArgumentNullException(nameof(affinityApplyService));
            this.persistentRuleAutoApplyService = persistentRuleAutoApplyService ?? throw new ArgumentNullException(nameof(persistentRuleAutoApplyService));
            this.powerPlanTransitionGate = powerPlanTransitionGate ?? throw new ArgumentNullException(nameof(powerPlanTransitionGate));
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
            this.enhancedLogger = enhancedLogger ?? throw new ArgumentNullException(nameof(enhancedLogger));

            // Initialize delay timer (used for delayed power plan changes)
            this.delayTimer = new System.Threading.Timer(this.DelayedPowerPlanChangeCallback, null, Timeout.Infinite, Timeout.Infinite);

            // Subscribe to events
            this.processMonitorService.ProcessStarted += this.OnProcessStarted;
            this.processMonitorService.ProcessStopped += this.OnProcessStopped;
            this.processMonitorService.MonitoringStatusChanged += this.OnMonitoringStatusChanged;
            this.associationService.ConfigurationChanged += this.OnConfigurationChanged;
            SystemEvents.PowerModeChanged += this.OnSystemPowerModeChanged;
        }

        public async Task StartAsync()
        {
            if (this.disposed)
            {
                throw new ObjectDisposedException(nameof(ProcessMonitorManagerService));
            }

            await this.stateMutationSemaphore.WaitAsync();
            try
            {
                if (this.isRunning)
                {
                    return;
                }

                this.automationLifetime.Dispose();
                this.automationLifetime = new CancellationTokenSource();
                try
                {
                    await this.enhancedLogger.InitializeAsync();
                }
                catch (Exception ex)
                {
                    this.logger.LogWarning(ex, "File diagnostics could not be initialized; automation monitoring will continue");
                }

                this.logger.LogInformation("Starting Process Monitor Manager Service");
                await this.enhancedLogger.LogSystemEventAsync(
                    LogEventTypes.System.ServiceStarted,
                    "Process Monitor Manager Service starting");
                this.SetStatus(true, UiText.Text("Msg_ProcessMonitorManager_Starting", "Starting..."));

                // Load configuration
                await this.associationService.LoadConfigurationAsync();
                this.configuration = this.associationService.Configuration;
                this.logger.LogInformation(
                    "Configuration loaded with {AssociationCount} associations",
                    this.configuration.Associations.Count);

                await this.enhancedLogger.LogSystemEventAsync(
                    LogEventTypes.System.ConfigurationLoaded,
                    $"Process monitoring configuration loaded with {this.configuration.Associations.Count} associations");

                // Start process monitoring
                await this.processMonitorService.StartMonitoringAsync();
                this.logger.LogInformation("Process monitoring started");

                Interlocked.Exchange(ref this.pendingPowerPlanReevaluation, 0);

                await this.enhancedLogger.LogProcessMonitoringEventAsync(
                    LogEventTypes.ProcessMonitoring.MonitoringStarted,
                    "ProcessMonitorService", 0, "WMI-based process monitoring started");

                this.isRunning = true;
                this.SetStatus(true, UiText.Text("Msg_ProcessMonitorManager_Running", "Running"));

                this.logger.LogInformation("Process Monitor Manager Service started successfully");

                await this.enhancedLogger.LogSystemEventAsync(
                    LogEventTypes.System.ServiceStarted,
                    "Process Monitor Manager Service started successfully");
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to start Process Monitor Manager Service");
                await this.enhancedLogger.LogErrorAsync(ex, "ProcessMonitorManagerService.StartAsync",
                    new Dictionary<string, object> { ["ServiceName"] = "ProcessMonitorManagerService" });
                this.isRunning = false;
                this.automationLifetime.Cancel();
                this.SetStatus(false, UiText.Text("Msg_ProcessMonitorManager_FailedToStart", "Failed to start"), UiText.Text("Msg_LogViewer_Error", "Error: {0}", ex.Message), ex);
                throw;
            }
            finally
            {
                this.stateMutationSemaphore.Release();
            }

            // Evaluate current processes after startup lock is released
            await this.EvaluateCurrentProcessesAsync(resetRuleAttempts: true);
        }

        public async Task StopAsync()
        {
            await this.stateMutationSemaphore.WaitAsync();
            try
            {
                if (!this.isRunning)
                {
                    return;
                }

                this.SetStatus(false, UiText.Text("Msg_ProcessMonitorManager_Stopping", "Stopping..."));

                // Mark as stopped early to prevent new event handling while shutting down
                this.isRunning = false;
                this.automationLifetime.Cancel();
                Interlocked.Exchange(ref this.pendingPowerPlanReevaluation, 0);

                // Stop process monitoring
                await this.processMonitorService.StopMonitoringAsync();

                // Priorities raised for CPU load go back with the automation that raised them.
                if (this.cpuLoadRuleService != null)
                {
                    await this.cpuLoadRuleService.RestoreAllAsync();
                }

                // Clear running processes
                lock (this.lockObject)
                {
                    foreach (var processId in this.runningAssociatedProcesses.Keys)
                    {
                        this.ClearProcessTracking(processId);
                    }

                    this.runningAssociatedProcesses.Clear();
                }

                // Restore default power plan if configured
                if (this.configuration?.DefaultPowerPlanGuid != null)
                {
                    await this.ForceDefaultPowerPlanAsync();
                }

                this.SetStatus(false, UiText.Text("Msg_ProcessMonitorManager_Stopped", "Stopped"));
            }
            catch (Exception ex)
            {
                this.SetStatus(false, UiText.Text("Msg_ProcessMonitorManager_ErrorStopping", "Error stopping"), UiText.Text("Msg_LogViewer_Error", "Error: {0}", ex.Message), ex);
                throw;
            }
            finally
            {
                this.stateMutationSemaphore.Release();
            }
        }

        public async Task SetAutomationMonitoringEnabledAsync(bool enabled)
        {
            if (enabled)
            {
                await this.StartAsync();
            }
            else
            {
                await this.StopAsync();
            }

            if (enabled != this.isRunning)
            {
                return;
            }

            await this.settingsService.EditSettingsAsync(draft =>
            {
                if (enabled == this.isRunning)
                {
                    draft.EnableAutomationMonitoring = enabled;
                }
            });
        }

        public Task EvaluateCurrentProcessesAsync() => this.EvaluateCurrentProcessesAsync(resetRuleAttempts: false);

        private async Task EvaluateCurrentProcessesAsync(bool resetRuleAttempts)
        {
            if (!this.isRunning || this.configuration == null)
            {
                return;
            }

            try
            {
                var lifetime = this.automationLifetime.Token;
                var trackedBeforeScan = this.runningAssociatedProcesses.ToDictionary();
                var currentProcesses = (await this.processMonitorService.GetRunningProcessesAsync()).ToList();
                if (lifetime.IsCancellationRequested)
                {
                    return;
                }

                var currentById = currentProcesses.DistinctBy(process => process.ProcessId)
                    .ToDictionary(process => process.ProcessId);
                lock (this.lockObject)
                {
                    // Keep processes reported by events while the snapshot was being read.
                    foreach (var tracked in trackedBeforeScan)
                    {
                        if ((!currentById.TryGetValue(tracked.Key, out var current) || !tracked.Value.Process.IsSameInstance(current))
                            && this.runningAssociatedProcesses.TryRemove(tracked))
                        {
                            this.ClearProcessTracking(tracked.Key);
                            if (current != null)
                            {
                                trackedBeforeScan.Remove(tracked.Key);
                            }
                        }
                    }
                }

                if (resetRuleAttempts)
                {
                    // A fresh monitoring lifetime or resume must also reapply rules after a short sleep,
                    // even if the last application is still inside the normal duplicate-event cooldown.
                    foreach (var process in currentProcesses)
                    {
                        this.persistentRuleAutoApplyService.MarkProcessExited(process.ProcessId);
                    }
                }

                await this.ApplyPersistentRulesForDiscoveredProcessesAsync(currentById.Values, resetRuleAttempts, lifetime);
                if (lifetime.IsCancellationRequested)
                {
                    return;
                }

                foreach (var process in currentById.Values)
                {
                    await this.ReconcileAssociationAsync(process, applyProcessSettings: resetRuleAttempts, lifetime, trackedBeforeScan);
                }

                await this.ReevaluatePowerPlanAsync(lifetime);
            }
            catch (Exception ex)
            {
                this.SetStatus(this.isRunning, UiText.Text("Msg_ProcessMonitorManager_ErrorEvaluatingProcesses", "Error evaluating processes"), UiText.Text("Msg_LogViewer_Error", "Error: {0}", ex.Message), ex);
            }
        }

        public Task ForceDefaultPowerPlanAsync() => this.ReevaluatePowerPlanAsync(CancellationToken.None, forceDefault: true);

        public async Task<PowerPlanModel?> GetCurrentActivePowerPlanAsync()
        {
            return await this.powerPlanService.GetActivePowerPlan();
        }

        public async Task RefreshConfigurationAsync()
        {
            await this.associationService.LoadConfigurationAsync();
            this.configuration = this.associationService.Configuration;
            this.processMonitorService.UpdateSettings();

            if (this.isRunning)
            {
                await this.EvaluateCurrentProcessesAsync();
            }
        }

        private void OnProcessStarted(object? sender, ProcessEventArgs e)
        {
            TaskSafety.FireAndForget(this.OnProcessStartedAsync(e), ex =>
            {
                this.SetStatus(this.isRunning, UiText.Text("Msg_ProcessMonitorManager_ErrorHandlingProcessStart", "Error handling process start"), UiText.Text("Msg_LogViewer_Error", "Error: {0}", ex.Message), ex);
            });
        }

        private async Task OnProcessStartedAsync(ProcessEventArgs e)
        {
            if (!this.isRunning || this.configuration == null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(e.Process.Name) || e.Process.ProcessId <= 0)
            {
                return;
            }

            try
            {
                this.logger.LogDebug(
                    "Process started: {ProcessName} (PID: {ProcessId})",
                    e.Process.Name,
                    e.Process.ProcessId);

                var lifetime = this.automationLifetime.Token;
                lock (this.lockObject)
                {
                    if (this.runningAssociatedProcesses.TryGetValue(e.Process.ProcessId, out var previous)
                        && !previous.Process.IsSameInstance(e.Process))
                    {
                        this.runningAssociatedProcesses.TryRemove(e.Process.ProcessId, out _);
                        this.ClearProcessTracking(e.Process.ProcessId);
                    }
                }

                if (string.IsNullOrWhiteSpace(e.Process.ExecutablePath)
                    && this.configuration.GetEnabledAssociations().Any(candidate =>
                        candidate.MatchByPath && candidate.MatchesExecutable(e.Process.Name)))
                {
                    await this.TryRefreshAssociationProcessAsync(e.Process);
                }

                await this.ApplyPersistentRulesForProcessStartAsync(e.Process, lifetime);

                var association = await this.ReconcileAssociationAsync(e.Process, applyProcessSettings: true, lifetime);
                if (association != null && !lifetime.IsCancellationRequested)
                {
                    // Schedule power plan change with delay if configured
                    if (this.configuration.PowerPlanChangeDelayMs > 0)
                    {
                        Interlocked.Exchange(ref this.pendingPowerPlanReevaluation, 1);
                        this.delayTimer.Change(this.configuration.PowerPlanChangeDelayMs, Timeout.Infinite);

                        await this.enhancedLogger.LogSystemEventAsync(
                            LogEventTypes.System.ConfigurationLoaded,
                            $"Power plan change scheduled with {this.configuration.PowerPlanChangeDelayMs}ms delay for process {e.Process.Name}");
                    }
                    else
                    {
                        await this.ReevaluatePowerPlanAsync(lifetime);
                    }
                }
            }
            catch (Exception ex)
            {
                await this.enhancedLogger.LogErrorAsync(ex, "ProcessMonitorManagerService.OnProcessStarted",
                    new Dictionary<string, object>
                    {
                        ["ProcessName"] = e.Process.Name,
                        ["ProcessId"] = e.Process.ProcessId,
                    });
                this.SetStatus(this.isRunning, UiText.Text("Msg_ProcessMonitorManager_ErrorHandlingProcessStart", "Error handling process start"), UiText.Text("Msg_LogViewer_Error", "Error: {0}", ex.Message), ex);
            }
        }

        private async Task<ProcessPowerPlanAssociation?> ReconcileAssociationAsync(
            ProcessModel process,
            bool applyProcessSettings,
            CancellationToken lifetime,
            IReadOnlyDictionary<int, AssociatedProcess>? trackedBeforeScan = null)
        {
            if (this.configuration == null || lifetime.IsCancellationRequested)
            {
                return null;
            }

            var candidates = this.configuration.GetEnabledAssociations()
                .Where(association => association.MatchesExecutable(process.Name))
                .ToList();
            if (candidates.Count == 0)
            {
                return null;
            }

            var needsPath = string.IsNullOrWhiteSpace(process.ExecutablePath) && candidates.Any(candidate => candidate.MatchByPath);
            var needsPriority = applyProcessSettings && candidates.Any(candidate => !string.IsNullOrEmpty(candidate.ProcessPriority));
            if (needsPath || needsPriority)
            {
                await this.TryRefreshAssociationProcessAsync(process);
            }

            var association = candidates.FirstOrDefault(candidate => candidate.MatchesProcess(process));
            if (association == null || lifetime.IsCancellationRequested || !await this.processService.IsProcessStillRunning(process))
            {
                return null;
            }

            AssociatedProcess tracked;
            bool applyEffects;
            lock (this.lockObject)
            {
                this.runningAssociatedProcesses.TryGetValue(process.ProcessId, out var current);
                if (lifetime.IsCancellationRequested)
                {
                    return null;
                }

                if (trackedBeforeScan != null)
                {
                    trackedBeforeScan.TryGetValue(process.ProcessId, out var previous);
                    if (!ReferenceEquals(previous, current) && (current == null || !current.Process.IsSameInstance(process)))
                    {
                        // A later event stopped or replaced this process while we were scanning.
                        return null;
                    }
                }

                tracked = current ?? new AssociatedProcess(process);
                if (current == null)
                {
                    this.runningAssociatedProcesses[process.ProcessId] = tracked;
                }
                else
                {
                    process.StartTimeUtc ??= tracked.Process.StartTimeUtc;
                    tracked.Process = process;
                }

                applyEffects = applyProcessSettings && !tracked.EffectsAttempted;
                tracked.EffectsAttempted |= applyEffects;
            }

            if (applyEffects)
            {
                var effects = await this.ApplyCoreMaskAndPriorityAsync(process, association);
                lock (this.lockObject)
                {
                    tracked.PreservedSettings = effects;
                }

                await this.enhancedLogger.LogProcessMonitoringEventAsync(
                    LogEventTypes.ProcessMonitoring.AssociationTriggered,
                    process.Name, process.ProcessId,
                    $"Process matched association for power plan: {association.PowerPlanName}");
            }

            return association;
        }

        private async Task TryRefreshAssociationProcessAsync(ProcessModel process)
        {
            try
            {
                await this.processService.RefreshProcessInfo(process);
            }
            catch (Exception ex)
            {
                this.logger.LogDebug(ex, "Could not enrich process {ProcessName} (PID: {ProcessId}) for association matching", process.Name, process.ProcessId);
            }
        }

        private void OnProcessStopped(object? sender, ProcessEventArgs e)
        {
            TaskSafety.FireAndForget(this.OnProcessStoppedAsync(e), ex =>
            {
                this.SetStatus(this.isRunning, UiText.Text("Msg_ProcessMonitorManager_ErrorHandlingProcessStop", "Error handling process stop"), UiText.Text("Msg_LogViewer_Error", "Error: {0}", ex.Message), ex);
            });
        }

        private async Task OnProcessStoppedAsync(ProcessEventArgs e)
        {
            if (!this.isRunning || this.configuration == null)
            {
                return;
            }

            try
            {
                bool associated;
                lock (this.lockObject)
                {
                    var pid = e.Process.ProcessId;
                    associated = this.runningAssociatedProcesses.TryGetValue(pid, out var tracked);
                    if (tracked != null && !tracked.Process.IsSameInstance(e.Process))
                    {
                        return;
                    }

                    this.runningAssociatedProcesses.TryRemove(pid, out _);
                    this.ClearProcessTracking(pid);
                }

                if (associated)
                {
                    await this.ReevaluatePowerPlanAsync(this.automationLifetime.Token);
                }
            }
            catch (Exception ex)
            {
                this.SetStatus(this.isRunning, UiText.Text("Msg_ProcessMonitorManager_ErrorHandlingProcessStop", "Error handling process stop"), UiText.Text("Msg_LogViewer_Error", "Error: {0}", ex.Message), ex);
            }
        }

        private void ClearProcessTracking(int processId)
        {
            this.persistentRuleAutoApplyService.MarkProcessExited(processId);
            this.coreMaskService.UnregisterMaskApplication(processId);
            this.processService.UntrackProcess(processId);
        }

        private void OnMonitoringStatusChanged(object? sender, MonitoringStatusEventArgs e)
        {
            if (e.StatusMessage != null)
            {
                TaskSafety.FireAndForget(
                    this.enhancedLogger.LogProcessMonitoringEventAsync(
                    "MonitoringHealth", "ProcessMonitorService", 0, e.StatusMessage), ex =>
                    this.logger.LogWarning(ex, "Could not persist monitoring health diagnostics"));
            }

            if (e.SnapshotRefreshed && this.isRunning)
            {
                TaskSafety.FireAndForget(this.EvaluateCurrentProcessesAsync(resetRuleAttempts: true), ex =>
                    this.logger.LogWarning(ex, "Could not apply rules after monitoring recovery"));
            }

            var details = e.StatusMessage ?? (e.IsMonitoring ? "Monitoring active" : "Monitoring inactive");
            this.SetStatus(this.isRunning, UiText.Text("Msg_ProcessMonitorManager_Monitor", "Monitor: {0}", details), e.StatusMessage, e.Error);
        }

        private void OnConfigurationChanged(object? sender, ConfigurationChangedEventArgs e)
        {
            this.configuration = this.associationService.Configuration;

            if (this.isRunning)
            {
                TaskSafety.FireAndForget(this.EvaluateCurrentProcessesAsync(), ex =>
                {
                    this.SetStatus(this.isRunning, UiText.Text("Msg_ProcessMonitorManager_ErrorEvaluatingProcesses", "Error evaluating processes"), UiText.Text("Msg_LogViewer_Error", "Error: {0}", ex.Message), ex);
                });
            }

            // Keep process monitor settings synchronized with configuration edits
            this.processMonitorService.UpdateSettings();
        }

        private void DelayedPowerPlanChangeCallback(object? state)
        {
            TaskSafety.FireAndForget(this.DelayedPowerPlanChangeCallbackAsync(), ex =>
            {
                this.SetStatus(this.isRunning, UiText.Text("Msg_ProcessMonitorManager_ErrorInDelayedPowerPlan", "Error in delayed power plan callback"), UiText.Text("Msg_LogViewer_Error", "Error: {0}", ex.Message), ex);
            });
        }

        private async Task DelayedPowerPlanChangeCallbackAsync()
        {
            if (!this.isRunning)
            {
                return;
            }

            if (Interlocked.Exchange(ref this.pendingPowerPlanReevaluation, 0) == 0)
            {
                return;
            }

            await this.ReevaluatePowerPlanAsync(this.automationLifetime.Token);
        }

        // Windows keeps a power mode for AC and one for battery: the rule in charge has to be applied to the new one too.
        // The plan is the same for both, so one chosen by hand stays.
        internal async Task OnPowerSourceChangedAsync()
        {
            await this.WaitForPowerSourceToSettle();
            if (this.isRunning)
            {
                await this.ReevaluatePowerPlanAsync(this.automationLifetime.Token, modeOnly: true);
            }
        }

        // Windows announces the change about half a second before it switches mode (measured on a Core Ultra 7 258V).
        internal Func<Task> WaitForPowerSourceToSettle { get; set; } = () => Task.Delay(TimeSpan.FromSeconds(2));

        // Windows sends the same event when the battery charge changes, which must not undo a mode chosen by hand.
        internal bool PowerLineChanged(System.Windows.Forms.PowerLineStatus now)
        {
            var changed = this.lastPowerLine != now;
            this.lastPowerLine = now;
            return changed;
        }

        private void OnSystemPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.StatusChange && this.PowerLineChanged(System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus))
            {
                TaskSafety.FireAndForget(this.OnPowerSourceChangedAsync(), ex =>
                    this.logger.LogWarning(ex, "Rules not re-evaluated after a power source change"));
            }
        }

        private async Task ReevaluatePowerPlanAsync(CancellationToken lifetime, bool forceDefault = false, bool modeOnly = false)
        {
            await this.powerPlanChangeSemaphore.WaitAsync();
            try
            {
                var configuration = this.configuration;
                if (lifetime.IsCancellationRequested || configuration == null)
                {
                    return;
                }

                var currentPowerPlan = await this.powerPlanService.GetActivePowerPlan();
                PowerPlanRuleMatch? selected = null;
                if (!forceDefault)
                {
                    foreach (var candidate in PowerPlanRuleSelection.Candidates(configuration, this.RunningAssociatedProcesses))
                    {
                        if (await this.processService.IsProcessStillRunning(candidate.Process)
                            && this.runningAssociatedProcesses.TryGetValue(candidate.Process.ProcessId, out var tracked)
                            && tracked.Process.IsSameInstance(candidate.Process))
                        {
                            selected = candidate;
                            break;
                        }
                    }
                }

                var process = selected?.Process;
                var association = selected?.Association;

                // Before the plan checks: a rule can change the mode while its plan is already the active one.
                this.powerModeService?.ApplyRule(Guid.TryParse(association?.PowerModeGuid, out var mode) ? mode : null);
                if (modeOnly)
                {
                    return;
                }

                var currentGuid = currentPowerPlan?.Guid;
                this.replacedPlan = PowerPlanRuleSelection.StillReplaced(this.replacedPlan, currentGuid);
                var outcome = PowerPlanRuleSelection.Resolve(association, configuration.DefaultPowerPlanGuid, this.replacedPlan, currentGuid);
                var decided = new PowerPlanDecision(association?.Id, process?.Name);
                var planGuid = outcome.PlanGuid;
                if (planGuid == null)
                {
                    this.Decide(decided);
                    return;
                }

                var decision = this.powerPlanTransitionGate.ShouldApply(planGuid, currentGuid);
                if (!decision.ShouldApply || lifetime.IsCancellationRequested)
                {
                    this.logger.LogDebug(
                        "Power plan change suppressed for {PowerPlanGuid}: {Reason}", planGuid, decision.SuppressionReason);
                    this.Decide(decision.SuppressionReason == PowerPlanTransitionSuppressionReason.AlreadyActive ? decided : null);
                    return;
                }

                this.powerPlanTransitionGate.RecordAttempt(planGuid);
                bool written;
                WritingPlan.Value = true;
                try
                {
                    written = await this.powerPlanService.SetActivePowerPlanByGuidAsync(planGuid);
                }
                finally
                {
                    WritingPlan.Value = false;
                }

                if (!written)
                {
                    this.logger.LogWarning("Failed to change power plan to {PowerPlanGuid}", planGuid);
                    this.Decide(null);
                    await this.AuditRefusedPlanAsync(planGuid);
                    return;
                }

                this.replacedPlan = outcome.Replaced;
                this.Decide(decided);

                var newPowerPlan = await this.powerPlanService.GetPowerPlanByGuidAsync(planGuid);
                await this.AuditPlanChangeAsync(newPowerPlan?.Name ?? association?.PowerPlanName ?? planGuid, association == null ? null : process?.Name);
                this.ProcessPowerPlanChanged?.Invoke(this, new ProcessPowerPlanChangeEventArgs(
                    process ?? new ProcessModel { Name = "System", ProcessId = -1 },
                    association ?? new ProcessPowerPlanAssociation("System", planGuid, configuration.DefaultPowerPlanName),
                    currentPowerPlan,
                    newPowerPlan,
                    association == null ? "DefaultRestored" : "ProcessStarted"));

                await this.notificationService.ShowPowerPlanChangeNotificationAsync(
                    currentPowerPlan?.Name ?? UiText.Text("Msg_ProcessMonitorManager_Unknown", "Unknown"),
                    newPowerPlan?.Name ?? association?.PowerPlanName ?? configuration.DefaultPowerPlanName,
                    process?.Name ?? string.Empty);
            }
            catch (Exception ex)
            {
                this.SetStatus(this.isRunning, UiText.Text("Msg_ProcessMonitorManager_ErrorChangingPowerPlan", "Error changing power plan"), UiText.Text("Msg_LogViewer_Error", "Error: {0}", ex.Message), ex);
            }
            finally
            {
                this.powerPlanChangeSemaphore.Release();
            }
        }

        // The Activity page reads only the audit log: without this a plan changed by a rule is nowhere on it.
        private async Task AuditPlanChangeAsync(string planName, string? programName)
        {
            this.refusedPlanGuid = null;
            if (this.activityAuditService == null)
            {
                return;
            }

            await this.activityAuditService.LogSuccessAsync(
                ActivityAuditCategories.PowerPlans,
                programName == null
                    ? UiText.Text("Msg_ProcessMonitorManager_PlanPutBack", "Power plan put back to {0}: no rule asks for another one", planName)
                    : UiText.Text("Msg_ProcessMonitorManager_PlanChangedFor", "Power plan changed to {0} for {1}", planName, programName));
        }

        // A refused plan is tried again at later evaluations: Activity lists it once, until another plan goes through.
        private async Task AuditRefusedPlanAsync(string planGuid)
        {
            if (this.activityAuditService == null || this.refusedPlanGuid == planGuid)
            {
                return;
            }

            this.refusedPlanGuid = planGuid;
            var plan = await this.powerPlanService.GetPowerPlanByGuidAsync(planGuid);
            await this.activityAuditService.LogErrorAsync(
                ActivityAuditCategories.PowerPlans,
                UiText.Text("Msg_ProcessMonitorManager_PlanRefused", "Could not change the power plan to {0}", plan?.Name ?? planGuid));
        }

        // Null when the plan the rules want could not be put in use.
        private void Decide(PowerPlanDecision? decision)
        {
            this.LastDecision = decision;
            this.DecisionChanged?.Invoke(this, EventArgs.Empty);
        }

        private void SetStatus(bool isRunning, string status, string? details = null, Exception? error = null)
        {
            lock (this.lockObject)
            {
                this.status = status;
            }

            this.ServiceStatusChanged?.Invoke(this, new ServiceStatusEventArgs(isRunning, status, details, error));

            // Show error notification if there's an error
            if (error != null)
            {
                TaskSafety.FireAndForget(
                    this.notificationService.ShowErrorNotificationAsync(
                        UiText.Text("Msg_ProcessMonitorManager_ProcessMonitorError", "Process Monitor Error"),
                        details ?? status,
                        error,
                        isSystemEvent: true),
                    ex =>
                {
                    this.logger.LogError(ex, "Failed to show error notification");
                });
            }
        }

        private async Task ApplyPersistentRulesForDiscoveredProcessesAsync(
            IEnumerable<ProcessModel> processes, bool applyAssociationSettings, CancellationToken lifetime)
        {
            try
            {
                var results = await this.persistentRuleAutoApplyService.ApplyForDiscoveredProcessesAsync(
                    processes, process => this.GetPersistentRuleOptions(process, applyAssociationSettings), lifetime);
                await this.LogPersistentRuleResultsAsync(results);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Persistent rule auto-apply failed during process snapshot refresh");
            }
        }

        private async Task ApplyPersistentRulesForProcessStartAsync(ProcessModel process, CancellationToken lifetime)
        {
            try
            {
                var results = await this.persistentRuleAutoApplyService.ApplyForProcessStartAsync(
                    process, target => this.GetPersistentRuleOptions(target, applyAssociationSettings: true), lifetime);
                await this.LogPersistentRuleResultsAsync(results);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(
                    ex,
                    "Persistent rule auto-apply failed for process {ProcessName} (PID: {ProcessId})",
                    process.Name,
                    process.ProcessId);
            }
        }

        private PersistentRuleApplyOptions GetPersistentRuleOptions(ProcessModel process, bool applyAssociationSettings)
        {
            var options = PersistentRuleApplyOptions.None;
            lock (this.lockObject)
            {
                if (this.runningAssociatedProcesses.TryGetValue(process.ProcessId, out var tracked)
                    && tracked.Process.IsSameInstance(process))
                {
                    options = tracked.PreservedSettings;
                }
            }

            if (applyAssociationSettings
                && this.configuration?.GetEnabledAssociations().Any(association =>
                    Enum.TryParse<ProcessPriorityClass>(association.ProcessPriority, out var priority)
                    && Enum.IsDefined(priority) && !ProcessPriorityGuardrails.IsBlocked(priority)
                    && association.MatchesProcess(process)) == true)
            {
                // A delayed retry from the saved rule would undo the association's priority.
                options |= PersistentRuleApplyOptions.SkipDelayedPriorityVerification;
            }

            return options;
        }

        private async Task LogPersistentRuleResultsAsync(IReadOnlyList<PersistentRuleAutoApplyResult> results)
        {
            foreach (var result in results)
            {
                if (result.Success)
                {
                    await this.enhancedLogger.LogProcessMonitoringEventAsync(
                        LogEventTypes.ProcessMonitoring.AssociationTriggered,
                        result.ProcessName,
                        result.ProcessId,
                        $"Persistent rule '{result.RuleId}' applied automatically");
                    await this.notificationService.ShowPersistentRuleNotificationAsync(result.RuleId, result.ProcessName, success: true);
                }
                else
                {
                    if (!result.IsProcessExited)
                    {
                        await this.notificationService.ShowPersistentRuleNotificationAsync(
                            result.RuleId, result.ProcessName, success: false, result.UserMessage);
                    }

                    this.logger.LogDebug(
                        "Persistent rule {RuleId} was not applied to process {ProcessName} (PID: {ProcessId}): {Message}",
                        result.RuleId,
                        result.ProcessName,
                        result.ProcessId,
                        result.UserMessage);
                }
            }
        }

        public void UpdateSettings()
        {
            // Update the process monitor service with new settings
            this.processMonitorService.UpdateSettings();

            this.logger.LogDebug("ProcessMonitorManagerService settings updated");
        }

        private async Task<PersistentRuleApplyOptions> ApplyCoreMaskAndPriorityAsync(
            ProcessModel process, ProcessPowerPlanAssociation association)
        {
            var applied = PersistentRuleApplyOptions.None;
            try
            {
                // Apply CPU affinity mask if configured; a game listed for Intel APO keeps its cores
                if (!string.IsNullOrEmpty(association.CoreMaskId)
                    && !GameBoostProcessLists.IsApoGame(this.settingsService.Settings, process.Name, process.ExecutablePath))
                {
                    var coreMask = this.coreMaskService.AvailableMasks.FirstOrDefault(m => m.Id == association.CoreMaskId);
                    if (coreMask != null)
                    {
                        try
                        {
                            var affinity = coreMask.ToProcessorAffinity();
                            if (affinity > 0)
                            {
                                var result = await this.affinityApplyService.ApplyAsync(process, affinity);
                                if (!result.Success)
                                {
                                    this.logger.LogWarning(
                                        "Failed to apply CPU mask '{MaskName}' to process {ProcessName} (PID: {ProcessId}): {Message}",
                                        coreMask.Name,
                                        process.Name,
                                        process.ProcessId,
                                        result.Message);
                                }
                                else
                                {
                                    applied |= PersistentRuleApplyOptions.PreserveAffinity;
                                    this.processService.TrackAppliedMask(process.ProcessId, coreMask.Id);
                                    this.coreMaskService.RegisterMaskApplication(process.ProcessId, coreMask.Id);

                                    this.logger.LogInformation(
                                        "Applied CPU mask '{MaskName}' (affinity: 0x{Affinity:X}) to process {ProcessName} (PID: {ProcessId})",
                                        coreMask.Name, affinity, process.Name, process.ProcessId);

                                    await this.enhancedLogger.LogProcessMonitoringEventAsync(
                                        LogEventTypes.ProcessMonitoring.AssociationTriggered,
                                        process.Name, process.ProcessId,
                                        $"CPU mask '{coreMask.Name}' applied automatically from association");
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            var blockedReason = BuildAffinityOrPriorityBlockedMessage(ex);
                            if (!string.IsNullOrEmpty(blockedReason))
                            {
                                await this.notificationService.ShowNotificationAsync(
                                    UiText.Text("Msg_ProcessMonitorManager_AffinityBlocked", "Affinity blocked"),
                                    blockedReason,
                                    NotificationType.Warning);
                            }

                            this.logger.LogWarning(
                                ex,
                                "Failed to apply CPU mask '{MaskName}' to process {ProcessName} (PID: {ProcessId})",
                                coreMask.Name, process.Name, process.ProcessId);

                            await this.enhancedLogger.LogErrorAsync(ex, "ProcessMonitorManagerService.ApplyCoreMaskAndPriorityAsync",
                                new Dictionary<string, object>
                                {
                                    ["ProcessName"] = process.Name,
                                    ["ProcessId"] = process.ProcessId,
                                    ["MaskName"] = coreMask.Name,
                                });
                        }
                    }
                    else
                    {
                        this.logger.LogWarning(
                            "Core mask ID '{CoreMaskId}' not found for process {ProcessName}, skipping affinity application",
                            association.CoreMaskId, process.Name);
                    }
                }

                // Apply process priority if configured
                if (!string.IsNullOrEmpty(association.ProcessPriority))
                {
                    if (Enum.TryParse<ProcessPriorityClass>(association.ProcessPriority, out var priority))
                    {
                        try
                        {
                            var currentPriority = process.Priority;

                            if (!Enum.IsDefined(typeof(ProcessPriorityClass), currentPriority))
                            {
                                try
                                {
                                    await this.processService.RefreshProcessInfo(process);
                                    currentPriority = process.Priority;
                                }
                                catch (Exception refreshEx)
                                {
                                    this.logger.LogDebug(
                                        refreshEx,
                                        "Could not refresh process priority before tracking for {ProcessName} (PID: {ProcessId})",
                                        process.Name, process.ProcessId);
                                }
                            }

                            if (Enum.IsDefined(typeof(ProcessPriorityClass), currentPriority))
                            {
                                this.processService.TrackPriorityChange(process.ProcessId, currentPriority);
                            }

                            await this.processService.SetProcessPriority(process, priority, ProcessPriorityWriteSource.PowerPlanAssociation);
                            applied |= PersistentRuleApplyOptions.PreservePriority;

                            this.logger.LogInformation(
                                "Applied priority '{Priority}' to process {ProcessName} (PID: {ProcessId})",
                                priority, process.Name, process.ProcessId);

                            await this.enhancedLogger.LogProcessMonitoringEventAsync(
                                LogEventTypes.ProcessMonitoring.AssociationTriggered,
                                process.Name, process.ProcessId,
                                $"Priority '{priority}' applied automatically from association");
                        }
                        catch (Exception ex)
                        {
                            var blockedReason = BuildAffinityOrPriorityBlockedMessage(ex);
                            if (!string.IsNullOrEmpty(blockedReason))
                            {
                                await this.notificationService.ShowNotificationAsync(
                                    UiText.Text("Msg_Process_PriorityBlocked", "Priority blocked"),
                                    blockedReason,
                                    NotificationType.Warning);
                            }

                            this.logger.LogWarning(
                                ex,
                                "Failed to apply priority '{Priority}' to process {ProcessName} (PID: {ProcessId})",
                                priority, process.Name, process.ProcessId);

                            await this.enhancedLogger.LogErrorAsync(ex, "ProcessMonitorManagerService.ApplyCoreMaskAndPriorityAsync",
                                new Dictionary<string, object>
                                {
                                    ["ProcessName"] = process.Name,
                                    ["ProcessId"] = process.ProcessId,
                                    ["Priority"] = priority.ToString(),
                                });
                        }
                    }
                    else
                    {
                        this.logger.LogWarning(
                            "Invalid priority value '{Priority}' for process {ProcessName}, skipping priority application",
                            association.ProcessPriority, process.Name);
                    }
                }
            }
            catch (Exception ex)
            {
                this.logger.LogError(
                    ex,
                    "Error applying CPU mask and priority to process {ProcessName} (PID: {ProcessId})",
                    process.Name, process.ProcessId);

                await this.enhancedLogger.LogErrorAsync(ex, "ProcessMonitorManagerService.ApplyCoreMaskAndPriorityAsync",
                    new Dictionary<string, object>
                    {
                        ["ProcessName"] = process.Name,
                        ["ProcessId"] = process.ProcessId,
                        ["AssociationId"] = association.Id,
                    });
            }

            return applied;
        }

        private sealed class AssociatedProcess(ProcessModel process)
        {
            public ProcessModel Process { get; set; } = process;
            public bool EffectsAttempted { get; set; }
            public PersistentRuleApplyOptions PreservedSettings { get; set; }
        }

        // Exception messages are localized: classify by exception chain and by our own messages, not by English words only.
        internal static string BuildAffinityOrPriorityBlockedMessage(Exception ex)
        {
            if (ex.Message == ProcessOperationUserMessages.RealtimePriorityBlocked)
            {
                return ProcessOperationUserMessages.RealtimePriorityBlocked;
            }

            if (!AffinityApplyExceptionClassifier.IsAccessDenied(ex))
            {
                return string.Empty;
            }

            return ex.Message != ProcessOperationUserMessages.AccessDenied && AffinityApplyExceptionClassifier.IsAntiCheatLikely(ex)
                ? ProcessOperationUserMessages.AntiCheatProtectedLikely
                : ProcessOperationUserMessages.AccessDenied;
        }

        public void Dispose()
        {
            if (this.disposed)
            {
                return;
            }

            try
            {
                // Dispose can be called from the WPF UI thread; stop on the thread pool to avoid
                // deadlocking on a captured SynchronizationContext during async shutdown.
                Task.Run(this.StopAsync).GetAwaiter().GetResult();
            }
            finally
            {
                this.processMonitorService.ProcessStarted -= this.OnProcessStarted;
                this.processMonitorService.ProcessStopped -= this.OnProcessStopped;
                this.processMonitorService.MonitoringStatusChanged -= this.OnMonitoringStatusChanged;
                this.associationService.ConfigurationChanged -= this.OnConfigurationChanged;
                SystemEvents.PowerModeChanged -= this.OnSystemPowerModeChanged;

                this.delayTimer?.Dispose();
                this.powerPlanChangeSemaphore?.Dispose();
                this.stateMutationSemaphore?.Dispose();
                this.processMonitorService?.Dispose();
                this.automationLifetime.Dispose();

                this.disposed = true;
            }
        }
    }
}
