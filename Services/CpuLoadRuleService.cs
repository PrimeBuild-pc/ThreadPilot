/*
 * ThreadPilot - priority rules that follow the sustained CPU load of their process.
 */
namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;

    /// <summary>What a rule with a CPU load condition may contain.</summary>
    internal static class CpuLoadRulePolicy
    {
        /// <summary>Why the rule cannot be saved, or null.</summary>
        public static string? Refusal(PersistentProcessRule rule)
        {
            if (rule.CpuLoad is not { } condition)
            {
                return null;
            }

            if (condition.AbovePercent is < 1 or > 100 || condition.Seconds is < CpuLoadCondition.MinSeconds or > CpuLoadCondition.MaxSeconds)
            {
                return UiText.Text("Msg_CpuLoadRule_Range", "Enter a CPU load from 1 to 100% and a time from {0} to {1} seconds.", CpuLoadCondition.MinSeconds, CpuLoadCondition.MaxSeconds);
            }

            if (rule.AppliesToAllGames || rule.ApplyPriorityViaWindows)
            {
                return UiText.Text("Msg_CpuLoadRule_Scope", "A CPU load condition needs a rule for one program, without the Windows priority option.");
            }

            return rule.Priority is null
                ? UiText.Text("Msg_CpuLoadRule_Priority", "A CPU load condition needs a CPU priority to apply.")
                : null;
        }
    }

    public interface ICpuLoadRuleService
    {
        /// <summary>Puts back every priority this service changed and forgets the running observation windows.</summary>
        Task RestoreAllAsync();
    }

    /// <summary>
    /// Raises (or lowers) the priority of a process once its CPU load has stayed above the rule's threshold for the
    /// rule's window, and puts it back once it has stayed below for the same window. At most one change per process
    /// lifetime. It samples on the monitoring watchdog's tick and only the processes named by a load rule.
    /// </summary>
    public sealed class CpuLoadRuleService : ICpuLoadRuleService
    {
        // Longer than three ticks without a sample (sleep, a stalled machine) says nothing about what happened between.
        private static readonly TimeSpan MaxSampleGap = TimeSpan.FromSeconds(35);

        private readonly IProcessMonitorService processMonitorService;
        private readonly IPersistentProcessRuleStore ruleStore;
        private readonly IPersistentProcessRuleMatcher matcher;
        private readonly IProcessService processService;
        private readonly IApplicationSettingsService settingsService;
        private readonly ILogger<CpuLoadRuleService> logger;
        private readonly IActivityAuditService? activityAuditService;
        private readonly IEnhancedLoggingService? enhancedLogger;
        private readonly ProcessPolicyApplyGate? applyGate;
        private readonly Func<int, (DateTime StartTimeUtc, TimeSpan CpuTime)?> read;
        private readonly ProcessCpuUsageSampler sampler = new();
        private readonly Dictionary<int, State> states = new();
        private readonly SemaphoreSlim gate = new(1, 1);

        public CpuLoadRuleService(
            IProcessMonitorService processMonitorService,
            IPersistentProcessRuleStore ruleStore,
            IPersistentProcessRuleMatcher matcher,
            IProcessService processService,
            IApplicationSettingsService settingsService,
            ILogger<CpuLoadRuleService> logger,
            IActivityAuditService? activityAuditService = null,
            IEnhancedLoggingService? enhancedLogger = null,
            ProcessPolicyApplyGate? applyGate = null)
            : this(processMonitorService, ruleStore, matcher, processService, settingsService, logger, ReadProcess, activityAuditService, enhancedLogger, applyGate)
        {
        }

        internal CpuLoadRuleService(
            IProcessMonitorService processMonitorService,
            IPersistentProcessRuleStore ruleStore,
            IPersistentProcessRuleMatcher matcher,
            IProcessService processService,
            IApplicationSettingsService settingsService,
            ILogger<CpuLoadRuleService> logger,
            Func<int, (DateTime StartTimeUtc, TimeSpan CpuTime)?> read,
            IActivityAuditService? activityAuditService = null,
            IEnhancedLoggingService? enhancedLogger = null,
            ProcessPolicyApplyGate? applyGate = null)
        {
            this.processMonitorService = processMonitorService ?? throw new ArgumentNullException(nameof(processMonitorService));
            this.ruleStore = ruleStore ?? throw new ArgumentNullException(nameof(ruleStore));
            this.matcher = matcher ?? throw new ArgumentNullException(nameof(matcher));
            this.processService = processService ?? throw new ArgumentNullException(nameof(processService));
            this.settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
            this.read = read ?? throw new ArgumentNullException(nameof(read));
            this.activityAuditService = activityAuditService;
            this.enhancedLogger = enhancedLogger;
            this.applyGate = applyGate;
            this.processMonitorService.SamplingTick += this.OnSamplingTick;
        }

        public async Task RestoreAllAsync()
        {
            await this.gate.WaitAsync().ConfigureAwait(false);
            try
            {
                foreach (var state in this.states.Values)
                {
                    await this.DeactivateAsync(state, "automation stopped").ConfigureAwait(false);
                    state.ResetWindow();
                }
            }
            finally
            {
                this.gate.Release();
            }
        }

        internal async Task TickAsync(DateTime now)
        {
            if (!await this.gate.WaitAsync(0).ConfigureAwait(false))
            {
                return; // The previous tick is still writing.
            }

            try
            {
                var rules = this.settingsService.Settings.ApplyPersistentRulesOnProcessStart
                    ? (await this.ruleStore.LoadAsync().ConfigureAwait(false))
                        .Where(rule => rule is { IsEnabled: true, AppliesToAllGames: false, CpuLoad: not null, Priority: not null })
                        .ToList()
                    : [];
                if (rules.Count == 0 && this.states.Count == 0)
                {
                    return;
                }

                var seen = new HashSet<int>();
                if (rules.Count > 0)
                {
                    foreach (var process in await this.processMonitorService.GetRunningProcessesAsync().ConfigureAwait(false))
                    {
                        if (process.ProcessId > 4 && process.ProcessId != Environment.ProcessId
                            && rules.Any(rule => MayMatch(rule, process.Name))
                            && await this.ObserveAsync(process, rules, now).ConfigureAwait(false))
                        {
                            seen.Add(process.ProcessId);
                        }
                    }
                }

                // Exited processes are forgotten; a rule that no longer applies gives the priority back.
                foreach (var (processId, state) in this.states.Where(entry => !seen.Contains(entry.Key)).ToList())
                {
                    state.ResetWindow();
                    if (this.read(processId)?.StartTimeUtc != state.StartTimeUtc)
                    {
                        this.states.Remove(processId);
                        this.sampler.Invalidate(processId);
                    }
                    else
                    {
                        await this.DeactivateAsync(state, "the rule no longer applies").ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                this.gate.Release();
            }
        }

        private static (DateTime StartTimeUtc, TimeSpan CpuTime)? ReadProcess(int processId)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                return (process.StartTime.ToUniversalTime(), process.TotalProcessorTime);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return null; // Exited, or protected from being read.
            }
        }

        // Cheap filter before anything touches the process; the matcher has the last word.
        private static bool MayMatch(PersistentProcessRule rule, string processName)
        {
            var name = string.IsNullOrWhiteSpace(rule.ProcessName) ? Path.GetFileName(rule.ExecutablePath) : rule.ProcessName;
            return !string.IsNullOrWhiteSpace(name) && (name.AsSpan().IndexOfAny('*', '?') >= 0 || string.Equals(
                Path.GetFileNameWithoutExtension(name.Trim()),
                Path.GetFileNameWithoutExtension(processName),
                StringComparison.OrdinalIgnoreCase));
        }

        private void OnSamplingTick(object? sender, EventArgs e) =>
            TaskSafety.FireAndForget(this.TickAsync(DateTime.UtcNow), ex => this.logger.LogWarning(ex, "CPU load rules could not be evaluated"));

        private async Task<bool> ObserveAsync(ProcessModel process, IReadOnlyList<PersistentProcessRule> rules, DateTime now)
        {
            if (string.IsNullOrWhiteSpace(process.ExecutablePath) && rules.Any(rule => !string.IsNullOrWhiteSpace(rule.ExecutablePath)))
            {
                try
                {
                    await this.processService.RefreshProcessInfo(process).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    this.logger.LogDebug(ex, "Could not read the path of process {ProcessId} for a CPU load rule", process.ProcessId);
                }
            }

            if (PersistentRuleResolution.MatchInApplyOrder(rules, process, this.matcher) is not [.., var rule]
                || this.read(process.ProcessId) is not { } reading)
            {
                return false;
            }

            if (!this.states.TryGetValue(process.ProcessId, out var state) || state.StartTimeUtc != reading.StartTimeUtc)
            {
                this.states[process.ProcessId] = state = new State(reading.StartTimeUtc);
            }

            state.Process = process;
            var target = new Target(rule.Id, rule.Priority!.Value, rule.CpuLoad!);
            if (state.Target != target)
            {
                if (state.Target != null)
                {
                    await this.DeactivateAsync(state, "the rule changed").ConfigureAwait(false);
                    state.ResetWindow();

                    // A preview wrote nothing, so the edited rule starts over; a real change stays the only one.
                    state.Done = state.Written != null;
                }

                state.Target = target;
                state.Name = rule.Name;
            }

            var previousSample = state.LastSample;
            var usage = this.sampler.Sample(process.ProcessId, reading.StartTimeUtc, now, () => reading.CpuTime, _ => { });
            state.LastSample = now;
            if (usage is not { } load || previousSample is not { } since || now - since > MaxSampleGap)
            {
                state.AboveSince = state.BelowSince = null;
                return true;
            }

            var condition = target.Condition;
            if (load >= condition.AbovePercent)
            {
                state.BelowSince = null;
                state.AboveSince ??= since;
            }
            else
            {
                state.AboveSince = null;
                state.BelowSince ??= since;
            }

            var window = TimeSpan.FromSeconds(condition.Seconds);
            if (!state.Active && !state.Done && now - state.AboveSince >= window)
            {
                await this.ActivateAsync(state, load).ConfigureAwait(false);
            }
            else if (state.Active && now - state.BelowSince >= window)
            {
                await this.DeactivateAsync(state, UiText.Text("Msg_CpuLoadRule_Below", "CPU load stayed below {0}% for {1} s", condition.AbovePercent, condition.Seconds)).ConfigureAwait(false);
            }

            return true;
        }

        private async Task ActivateAsync(State state, double load)
        {
            var process = state.Process!;
            var target = state.Target!;
            var observed = UiText.Text("Msg_CpuLoadRule_Above", "CPU load at or above {0}% of all processors for {1} s (last sample {2}%)", target.Condition.AbovePercent, target.Condition.Seconds, load.ToString("0.0", CultureInfo.CurrentCulture));
            if (target.Condition.PreviewOnly)
            {
                state.Active = true;
                await this.RecordAsync(state, UiText.Text("Msg_CpuLoadRule_PreviewSet", "Preview: would set {0} to {1}", process.Name, LocalizedTexts.Priority(target.Priority)), observed).ConfigureAwait(false);
                return;
            }

            try
            {
                using var shared = this.applyGate == null ? null : await this.applyGate.EnterAsync().ConfigureAwait(false);
                await this.processService.RefreshProcessInfo(process).ConfigureAwait(false);
                var previous = process.Priority;
                if (previous == target.Priority || this.read(process.ProcessId)?.StartTimeUtc != state.StartTimeUtc)
                {
                    return; // Nothing to change, or another process took the ID.
                }

                await this.processService.SetProcessPriority(process, target.Priority, ProcessPriorityWriteSource.CpuLoadRule).ConfigureAwait(false);
                state.Previous = previous;
                state.Written = process.Priority;
                state.Active = true;
                await this.RecordAsync(state, UiText.Text("Msg_CpuLoadRule_Set", "Set {0} to {1} (was {2})", process.Name, LocalizedTexts.Priority(process.Priority), LocalizedTexts.Priority(previous)), observed).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                state.Done = true; // Refused (protected process, access denied): do not try again every tick.
                await this.RecordAsync(state, UiText.Text("Msg_CpuLoadRule_SetFailed", "Could not set {0} to {1}: {2}", process.Name, LocalizedTexts.Priority(target.Priority), ex.Message), observed).ConfigureAwait(false);
            }
        }

        private async Task DeactivateAsync(State state, string reason)
        {
            if (!state.Active)
            {
                return;
            }

            state.Active = false;
            state.Done = true;
            var process = state.Process!;
            if (state.Written is not { } written)
            {
                await this.RecordAsync(state, UiText.Text("Msg_CpuLoadRule_PreviewRestore", "Preview: would restore the priority of {0}", process.Name), reason).ConfigureAwait(false);
                return;
            }

            try
            {
                using var shared = this.applyGate == null ? null : await this.applyGate.EnterAsync().ConfigureAwait(false);
                if (this.read(process.ProcessId)?.StartTimeUtc != state.StartTimeUtc)
                {
                    return;
                }

                await this.processService.RefreshProcessInfo(process).ConfigureAwait(false);
                if (process.Priority != written)
                {
                    await this.RecordAsync(state, UiText.Text("Msg_CpuLoadRule_Left", "Left {0} at {1}: it was changed after the rule set it", process.Name, LocalizedTexts.Priority(process.Priority)), reason).ConfigureAwait(false);
                    return;
                }

                await this.processService.SetProcessPriority(process, state.Previous, ProcessPriorityWriteSource.CleanupOrRestore).ConfigureAwait(false);
                await this.RecordAsync(state, UiText.Text("Msg_CpuLoadRule_Restored", "Restored {0} to {1}", process.Name, LocalizedTexts.Priority(state.Previous)), reason).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await this.RecordAsync(state, UiText.Text("Msg_CpuLoadRule_RestoreFailed", "Could not restore the priority of {0}: {1}", process.Name, ex.Message), reason).ConfigureAwait(false);
            }
        }

        private async Task RecordAsync(State state, string outcome, string details)
        {
            var process = state.Process!;
            var message = UiText.Text("Msg_CpuLoadRule_Outcome", "{0} (rule {1}, PID {2})", outcome, state.Name, process.ProcessId);
            try
            {
                if (this.activityAuditService != null)
                {
                    await this.activityAuditService.LogInfoAsync(ActivityAuditCategories.Rules, message, details).ConfigureAwait(false);
                }

                if (this.enhancedLogger != null)
                {
                    await this.enhancedLogger.LogProcessMonitoringEventAsync("CpuLoadRule", process.Name, process.ProcessId, $"{message}. {details}").ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                this.logger.LogDebug(ex, "Could not record a CPU load rule outcome");
            }
        }

        private sealed record Target(string RuleId, ProcessPriorityClass Priority, CpuLoadCondition Condition);

        private sealed class State(DateTime startTimeUtc)
        {
            public DateTime StartTimeUtc { get; } = startTimeUtc;

            public ProcessModel? Process { get; set; }

            public Target? Target { get; set; }

            public string Name { get; set; } = string.Empty;

            public DateTime? LastSample { get; set; }

            public DateTime? AboveSince { get; set; }

            public DateTime? BelowSince { get; set; }

            public bool Active { get; set; }

            public bool Done { get; set; }

            public ProcessPriorityClass Previous { get; set; }

            /// <summary>What the rule wrote; null while nothing was (preview).</summary>
            public ProcessPriorityClass? Written { get; set; }

            public void ResetWindow() => this.LastSample = this.AboveSince = this.BelowSince = null;
        }
    }
}
