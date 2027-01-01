namespace ThreadPilot.ViewModels
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Threading.Tasks;
    using CommunityToolkit.Mvvm.Input;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public partial class PerformanceViewModel
    {
        internal void OpenLatencyMon() => this.OpenExternalLink("https://www.resplendence.com/latencymon_using");

        [RelayCommand]
        private void OpenScsKiller() => this.OpenExternalLink("https://github.com/BlueHeisenberg/SCSKiller");

        internal async Task<string> GetCaptureContextAsync()
        {
            var lines = await this.ActivityLinesAsync(DateTime.Now.AddHours(-2), DateTime.MaxValue);
            return string.Join(Environment.NewLine, lines);
        }

        // Read when the measured segment starts. Each value is read on its own: one failure leaves only that field empty.
        internal async Task<CaptureContext> StartCaptureContextAsync(int processId)
        {
            var start = DateTimeOffset.Now;
            var process = await this.TryReadAsync(() => this.processService.GetProcessByIdAsync(processId));
            IReadOnlyList<int>? cpuSets = process == null
                ? null
                : await this.TryReadAsync(() => this.processService.GetCpuAssignmentLogicalProcessorIndexesAsync(process, CpuAssignmentMode.CpuSets));
            var plan = await this.TryReadAsync(() => this.powerPlanService.GetActivePowerPlan());
            var settings = this.settingsService?.Settings;
            var session = this.gameSessionService?.ActiveGameName;
            return new CaptureContext
            {
                Start = start,
                AppVersion = this.versionProvider?.DisplayVersion,
                Process = process == null ? null : CaptureContext.WithoutPaths(process.Name),
                Priority = process?.Priority.ToString(),
                Affinity = process is { ProcessorAffinity: not 0 } ? CaptureContext.Ranges(process.ProcessorAffinity) : null,
                CpuSets = cpuSets == null ? null : CaptureContext.Ranges(cpuSets),
                Rules = process == null ? null : await this.TryReadAsync(() => this.MatchingRulesAsync(process)),
                GameBoostEnabled = settings?.GameBoostEnabled,
                GameBoostMode = settings?.GameBoostMode.ToString(),
                GameBoostSession = this.gameSessionService == null ? null : CaptureContext.WithoutPaths(session ?? string.Empty),
                GameBoostCpuSets = this.gameSessionService?.HasAppliedCpuSets(processId),
                PowerPlan = plan?.Name,
            };
        }

        internal async Task<CaptureContext> EndCaptureContextAsync(CaptureContext context, Guid capture)
        {
            var end = DateTimeOffset.Now;
            string[]? changes = null;
            if (this.ActivityAuditService != null && context.Start is { } start)
            {
                changes = await this.TryReadAsync(async () =>
                    (await this.ActivityLinesAsync(start.LocalDateTime, end.LocalDateTime)).ToArray());
            }

            // A plan changed outside ThreadPilot is not in the activity log.
            var plan = (await this.TryReadAsync(() => this.powerPlanService.GetActivePowerPlan()))?.Name;
            if (plan != null && context.PowerPlan != null && plan != context.PowerPlan)
            {
                changes = [.. changes ?? [], $"{context.PowerPlan} → {plan}"];
            }

            return context with { Capture = capture, End = end, Changes = changes };
        }

        // Who waited the game for at least this long in a 30 s capture is worth an action.
        private const double MinimumWaitMs = 20;

        internal string[] BackgroundCandidates(IEnumerable<ProcessWait> waits, double minimumMs = MinimumWaitMs)
        {
            var settings = this.settingsService?.Settings;
            if (settings == null)
            {
                return [];
            }

            var system = new ProcessFilterService();
            return waits
                .GroupBy(w => GameBoostProcessLists.Normalize(w.Name), w => w.Ms, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Max() >= minimumMs
                    && !g.Key.StartsWith("PID ", StringComparison.Ordinal)
                    && !g.Key.StartsWith("PresentMon", StringComparison.OrdinalIgnoreCase)
                    && !g.Key.Equals("ThreadPilot", StringComparison.OrdinalIgnoreCase)
                    && !system.IsSystemProcess(new ProcessModel { Name = g.Key })
                    && !GameBoostProcessLists.IsListedBackground(g.Key, null, settings.GameBoostMode, settings.GameBoostBackgroundProcesses))
                .OrderByDescending(g => g.Max())
                .Take(3)
                .Select(g => g.Key)
                .ToArray();
        }

        internal async Task<string> AddBackgroundProcessAsync(string name)
        {
            var settings = this.settingsService!;
            await settings.EditSettingsAsync(draft =>
            {
                if (!draft.GameBoostBackgroundProcesses.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    draft.GameBoostBackgroundProcesses = [.. draft.GameBoostBackgroundProcesses, name];
                }
            });
            await this.LogUserActionAsync("GameBoostSettingsChanged", UiText.Text("Activity_BackgroundAdded", "Game Boost background list: added {0}", name), "GameBoost");
            return UiText.Text(
                settings.Settings.GameBoostEnabled ? "Msg_Performance_AddedToBackground" : "Msg_Performance_AddedToBackgroundOff",
                settings.Settings.GameBoostEnabled
                    ? "{0} was added to Game Boost's background apps"
                    : "{0} was added to Game Boost's background apps. Game Boost is off: turn it on in Tweaks.",
                name);
        }

        // Newest first, without folders: this text can be copied and shared.
        private async Task<List<string>> ActivityLinesAsync(DateTime from, DateTime to)
        {
            var lines = this.TimelineEvents.Select(e => (Timestamp: e.Timestamp.ToLocalTime(), Text: $"{e.Category} · {e.Detail}")).ToList();
            if (this.ActivityAuditService != null)
            {
                var entries = await this.ActivityAuditService.GetEntriesAsync(from);
                lines.AddRange(entries.Where(e => e.Category is ActivityAuditCategories.GameBoost or ActivityAuditCategories.Rules
                    or ActivityAuditCategories.PowerPlans or ActivityAuditCategories.Affinity or ActivityAuditCategories.Priority)
                    .Select(e => (e.Timestamp, $"{e.Category} · {e.Message} {e.Details}")));
            }

            return lines.Where(e => e.Timestamp >= from && e.Timestamp <= to)
                .OrderByDescending(e => e.Timestamp).Take(40)
                .Select(e => CaptureContext.WithoutPaths($"{e.Timestamp:HH:mm:ss} · {e.Text}"))
                .ToList();
        }

        // Saved rules that apply to this process. Paths and ids stay out.
        private async Task<string[]?> MatchingRulesAsync(ProcessModel process)
        {
            if (this.ruleStore == null || this.ruleMatcher == null)
            {
                return null;
            }

            var lines = (await this.ruleStore.LoadAsync())
                .Where(rule => this.ruleMatcher.IsMatch(rule, process))
                .Select(Describe)
                .ToList();
            var association = await this.associationService.FindMatchingAssociationAsync(process);
            if (association != null)
            {
                lines.Add($"{Path.GetFileName(association.ExecutableName)} · PowerPlan={association.PowerPlanName}");
            }

            return lines.Select(CaptureContext.WithoutPaths).Order(StringComparer.Ordinal).ToArray();
        }

        private static string Describe(PersistentProcessRule rule)
        {
            var parts = new List<string> { string.IsNullOrWhiteSpace(rule.Name) ? rule.ProcessName ?? "?" : rule.Name };
            if (rule.ApplyAffinityOnStart)
            {
                var cpus = rule.CpuSelection is { GlobalLogicalProcessorIndexes.Count: > 0 } selection
                    ? CaptureContext.Ranges(selection.GlobalLogicalProcessorIndexes)
                    : rule.LegacyAffinityMask is { } mask ? CaptureContext.Ranges(mask) : "?";
                parts.Add($"CPU={cpus} ({rule.CpuAssignmentMode})");
            }

            if (rule.ApplyPriorityOnStart) parts.Add($"Priority={rule.Priority}");
            if (rule.ApplyMemoryPriorityOnStart) parts.Add($"Memory={rule.MemoryPriority}");
            if (rule.ApplyIoPriorityOnStart) parts.Add($"IO={rule.IoPriority}");
            if (rule.ApplyEfficiencyModeOnStart) parts.Add($"Efficiency={rule.EfficiencyMode}");
            return string.Join(" · ", parts);
        }

        private async Task<T?> TryReadAsync<T>(Func<Task<T>> read)
        {
            try
            {
                return await read();
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Capture context value unavailable");
                return default;
            }
        }
    }
}
