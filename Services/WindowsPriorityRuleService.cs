/*
 * ThreadPilot - rule priorities that Windows applies by itself (IFEO PerfOptions).
 * Copyright (C) 2025 Prime Build
 * Licensed under the GNU Affero General Public License v3.0 only.
 */
namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using Microsoft.Win32;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;

    /// <summary>
    /// What an opted-in rule may hand to Windows. The IFEO entry is matched by executable name alone and applies to
    /// every copy, so protected and system names are refused outright.
    /// </summary>
    internal static class WindowsPriorityRulePolicy
    {
        internal const string CpuValueName = "CpuPriorityClass";
        internal const string IoValueName = "IoPriority";

        /// <summary>PerfOptions numbers; null for what Windows does not take from there (Realtime).</summary>
        internal static int? CpuValue(PersistentProcessRule rule) =>
            rule.ApplyPriorityOnStart && rule.Priority is { } priority ? CpuValue(priority) : null;

        internal static int? CpuValue(ProcessPriorityClass priority) => priority switch
        {
            ProcessPriorityClass.Idle => 1,
            ProcessPriorityClass.Normal => 2,
            ProcessPriorityClass.High => 3,
            ProcessPriorityClass.BelowNormal => 5,
            ProcessPriorityClass.AboveNormal => 6,
            _ => null,
        };

        /// <summary>Windows ignores a High I/O priority from PerfOptions, so it is never written.</summary>
        internal static int? IoValue(PersistentProcessRule rule) =>
            rule.ApplyIoPriorityOnStart && rule.IoPriority is { } io && io != ProcessIoPriority.High ? (int)io : null;

        internal static string ExecutableName(PersistentProcessRule rule)
        {
            if (!string.IsNullOrWhiteSpace(rule.ExecutablePath))
            {
                return Path.GetFileName(rule.ExecutablePath.Trim());
            }

            var name = rule.ProcessName?.Trim() ?? string.Empty;
            return name.Length == 0 || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name : name + ".exe";
        }

        /// <summary>Why the rule cannot be handed to Windows; null when it can.</summary>
        internal static string? Refusal(PersistentProcessRule rule, IEnumerable<PersistentProcessRule> all)
        {
            var exe = ExecutableName(rule);
            if (rule.AppliesToAllGames || exe.Length <= 4 || exe.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return UiText.Text("Msg_WindowsPriority_NeedsExecutable", "Windows can apply a priority only to a rule for one executable.");
            }

            if (IsProtectedOrSystem(exe, rule.ExecutablePath))
            {
                return UiText.Text("Msg_WindowsPriority_Protected", "{0} is a protected or Windows executable: ThreadPilot does not change how Windows starts it.", exe);
            }

            var cpu = CpuValue(rule);
            var io = IoValue(rule);
            if (cpu == null && io == null)
            {
                return UiText.Text("Msg_WindowsPriority_NothingToApply", "Windows can apply only a CPU priority, or an I/O priority up to Normal: set one first.");
            }

            var conflict = all.Any(other => other.Id != rule.Id && other.IsEnabled && other.ApplyPriorityViaWindows
                && string.Equals(ExecutableName(other), exe, StringComparison.OrdinalIgnoreCase)
                && (CpuValue(other) != cpu || IoValue(other) != io));
            return conflict
                ? UiText.Text("Msg_WindowsPriority_Conflict", "Another rule already asks Windows for a different priority for {0}. Windows matches by name, so only one can apply.", exe)
                : null;
        }

        internal static bool IsProtectedOrSystem(string exe, string? path)
        {
            var name = exe[..^4];
            if (SecurityService.IsProtectedName(name) || name.StartsWith("system", StringComparison.OrdinalIgnoreCase)
                || ProcessFilterService.IsSystemName(name))
            {
                return true;
            }

            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrWhiteSpace(path) && Path.GetFullPath(path).StartsWith(windows + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return new[] { windows, Path.Combine(windows, "System32"), Path.Combine(windows, "SysWOW64") }
                .Any(folder => File.Exists(Path.Combine(folder, exe)));
        }
    }

    /// <summary>Which values ThreadPilot wrote for an executable, and which keys it had to create for them.</summary>
    internal sealed record WindowsPriorityMark(bool Cpu, bool Io, bool CreatedImageKey, bool CreatedOptionsKey);

    /// <summary>The registry side, replaced by a fake in tests.</summary>
    internal interface IWindowsPriorityRegistry
    {
        /// <summary>The value now set, as text; null when absent.</summary>
        string? Read(string exe, string valueName);

        /// <summary>ThreadPilot wrote the current value, and there was none before.</summary>
        bool IsOwned(string exe, string valueName);

        bool ImageKeyExists(string exe);

        bool OptionsKeyExists(string exe);

        void Write(string exe, string valueName, int value);

        /// <summary>Undoes a tracked write; a value changed since by someone else stays.</summary>
        void Restore(string exe, string valueName, List<string> residuals, List<string> failures);

        void DeleteEmptyKeys(string exe, bool image, bool options);

        IReadOnlyDictionary<string, WindowsPriorityMark> LoadMarks();

        void SaveMark(string exe, WindowsPriorityMark? mark);
    }

    internal sealed class WindowsPriorityRegistry : IWindowsPriorityRegistry
    {
        private const string IfeoPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
        private const string MarksRoot = @"SOFTWARE\ThreadPilot\WindowsPriorityRules";

        private static string ImagePath(string exe) => IfeoPath + "\\" + exe;

        private static string OptionsPath(string exe) => ImagePath(exe) + @"\PerfOptions";

        private static string MarksPath => MarksRoot + "\\" + RegistryTweakHistory.CurrentUserSid;

        public string? Read(string exe, string valueName) =>
            RegistryTweakHistory.Read(Registry.LocalMachine, OptionsPath(exe), valueName).Text;

        public bool IsOwned(string exe, string valueName) =>
            RegistryTweakHistory.GetTracked(Matches(exe, valueName))
                .Any(entry => entry.Original.Text == null && entry.Current == entry.Written && entry.Current.Text != null);

        public bool ImageKeyExists(string exe) => Exists(ImagePath(exe));

        public bool OptionsKeyExists(string exe) => Exists(OptionsPath(exe));

        public void Write(string exe, string valueName, int value) =>
            RegistryTweakHistory.Write(Registry.LocalMachine, OptionsPath(exe), valueName, value, RegistryValueKind.DWord);

        public void Restore(string exe, string valueName, List<string> residuals, List<string> failures) =>
            RegistryTweakHistory.Restore(residuals, failures, Matches(exe, valueName));

        public void DeleteEmptyKeys(string exe, bool image, bool options)
        {
            if (options)
            {
                DeleteIfEmpty(OptionsPath(exe));
            }

            if (image)
            {
                DeleteIfEmpty(ImagePath(exe));
            }
        }

        public IReadOnlyDictionary<string, WindowsPriorityMark> LoadMarks()
        {
            var marks = new Dictionary<string, WindowsPriorityMark>(StringComparer.OrdinalIgnoreCase);
            using var key = Registry.LocalMachine.OpenSubKey(MarksPath);
            foreach (var exe in key?.GetValueNames() ?? [])
            {
                if (key!.GetValue(exe) is string json && JsonSerializer.Deserialize<WindowsPriorityMark>(json) is { } mark)
                {
                    marks[exe] = mark;
                }
            }

            return marks;
        }

        public void SaveMark(string exe, WindowsPriorityMark? mark)
        {
            if (mark != null)
            {
                using var key = Registry.LocalMachine.CreateSubKey(MarksPath);
                key.SetValue(exe, JsonSerializer.Serialize(mark));
                key.Flush();
                return;
            }

            using (var key = Registry.LocalMachine.OpenSubKey(MarksPath, writable: true))
            {
                key?.DeleteValue(exe, throwOnMissingValue: false);
            }

            DeleteIfEmpty(MarksPath);
            DeleteIfEmpty(MarksRoot);
        }

        private static Func<string, string, bool> Matches(string exe, string valueName) => (path, name) =>
            string.Equals(path, OptionsPath(exe), StringComparison.OrdinalIgnoreCase) && name == valueName;

        private static bool Exists(string path)
        {
            using var key = Registry.LocalMachine.OpenSubKey(path);
            return key != null;
        }

        private static void DeleteIfEmpty(string path)
        {
            using (var key = Registry.LocalMachine.OpenSubKey(path))
            {
                if (key is not { ValueCount: 0, SubKeyCount: 0 })
                {
                    return;
                }
            }

            Registry.LocalMachine.DeleteSubKey(path, throwOnMissingSubKey: false);
        }
    }

    internal sealed record WindowsPriorityOutcome(string Executable, bool Problem, string Message);

    /// <summary>Makes the IFEO entries ThreadPilot owns match the enabled, opted-in rules.</summary>
    public sealed class WindowsPriorityRuleService
    {
        private const string Category = "Rules";
        private readonly IPersistentProcessRuleStore ruleStore;
        private readonly IActivityAuditService activity;
        private readonly ILogger<WindowsPriorityRuleService> logger;
        private readonly IWindowsPriorityRegistry registry;
        private readonly SemaphoreSlim gate = new(1, 1);

        public WindowsPriorityRuleService(IPersistentProcessRuleStore ruleStore, IActivityAuditService activity, ILogger<WindowsPriorityRuleService> logger)
            : this(ruleStore, activity, logger, new WindowsPriorityRegistry())
        {
        }

        internal WindowsPriorityRuleService(
            IPersistentProcessRuleStore ruleStore,
            IActivityAuditService activity,
            ILogger<WindowsPriorityRuleService> logger,
            IWindowsPriorityRegistry registry)
        {
            this.ruleStore = ruleStore;
            this.activity = activity;
            this.logger = logger;
            this.registry = registry;
        }

        /// <summary>Applies the saved rules now and again after every change to them.</summary>
        public Task StartAsync()
        {
            this.ruleStore.Changed -= this.OnRulesChanged;
            this.ruleStore.Changed += this.OnRulesChanged;
            return Task.Run(this.SyncAsync);
        }

        public async Task SyncAsync()
        {
            await this.gate.WaitAsync().ConfigureAwait(false);
            try
            {
                // An edit that changes nothing: unlike LoadAsync it throws on an unreadable file instead of returning
                // "no rules", which would remove everything.
                var outcomes = await this.ruleStore.EditAsync(rules => Task.FromResult(Reconcile(rules, this.registry))).ConfigureAwait(false);
                foreach (var outcome in outcomes)
                {
                    var log = outcome.Problem
                        ? this.activity.LogWarningAsync(Category, outcome.Message, outcome.Executable)
                        : this.activity.LogSuccessAsync(Category, outcome.Message, outcome.Executable);
                    await log.ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Could not update the priorities Windows applies for saved rules");
                await this.activity.LogErrorAsync(Category, UiText.Text("Msg_WindowsPriority_SyncFailed", "Could not update the priorities Windows applies for saved rules."), ex.Message).ConfigureAwait(false);
            }
            finally
            {
                this.gate.Release();
            }
        }

        /// <summary>
        /// The per-process registry priority toggle, under the same ownership rules as saved rules. Returns why nothing
        /// was changed; null on success. It leaves no mark: a mark without a rule is removed by the next sync.
        /// </summary>
        internal static string? SetToggle(IWindowsPriorityRegistry registry, string path, bool enable, int value)
        {
            const string name = WindowsPriorityRulePolicy.CpuValueName;
            var exe = Path.GetFileName(path);
            if (enable && !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return UiText.Text("Msg_WindowsPriority_NeedsExecutable", "Windows can apply a priority only to a rule for one executable.");
            }

            if (enable && WindowsPriorityRulePolicy.IsProtectedOrSystem(exe, path))
            {
                return UiText.Text("Msg_WindowsPriority_Protected", "{0} is a protected or Windows executable: ThreadPilot does not change how Windows starts it.", exe);
            }

            if (registry.LoadMarks().TryGetValue(exe, out var mark) && mark.Cpu)
            {
                return UiText.Text("Msg_WindowsPriority_RuleManaged", "A saved rule sets the Windows priority for {0}: change it in the rule.", exe);
            }

            var foreign = UiText.Text("Msg_WindowsPriority_Foreign", "Windows priority for {0} was not changed: another program already set it.", exe);
            var current = registry.Read(exe, name);
            if (enable)
            {
                if (current != null && !registry.IsOwned(exe, name))
                {
                    return foreign;
                }

                registry.Write(exe, name, value);
                return null;
            }

            var residuals = new List<string>();
            var failures = new List<string>();
            registry.Restore(exe, name, residuals, failures);
            if (failures.Count != 0)
            {
                return string.Join(" ", failures);
            }

            // Restore touches only tracked writes, so a value that did not move is not ThreadPilot's.
            return current != null && registry.Read(exe, name) == current ? foreign : null;
        }

        /// <summary>Removes everything ThreadPilot wrote for this account: uninstall.</summary>
        internal static void RemoveAll(List<string> residuals, List<string> failures, IWindowsPriorityRegistry? registry = null)
        {
            registry ??= new WindowsPriorityRegistry();
            foreach (var (exe, mark) in registry.LoadMarks())
            {
                try
                {
                    Remove(registry, exe, mark, residuals, failures);
                }
                catch (Exception ex)
                {
                    failures.Add($"{exe}: the Windows priority could not be removed ({ex.Message}).");
                }
            }
        }

        internal static IReadOnlyList<WindowsPriorityOutcome> Reconcile(IReadOnlyList<PersistentProcessRule> rules, IWindowsPriorityRegistry registry)
        {
            var outcomes = new List<WindowsPriorityOutcome>();
            var desired = new Dictionary<string, (int? Cpu, int? Io)>(StringComparer.OrdinalIgnoreCase);
            foreach (var rule in rules.Where(rule => rule.IsEnabled && rule.ApplyPriorityViaWindows))
            {
                var exe = WindowsPriorityRulePolicy.ExecutableName(rule);
                if (WindowsPriorityRulePolicy.Refusal(rule, rules) is { } refusal)
                {
                    outcomes.Add(new(exe, true, refusal));
                    continue;
                }

                desired[exe] = (WindowsPriorityRulePolicy.CpuValue(rule), WindowsPriorityRulePolicy.IoValue(rule));
            }

            var marks = registry.LoadMarks();
            foreach (var exe in desired.Keys.Union(marks.Keys, StringComparer.OrdinalIgnoreCase).ToList())
            {
                try
                {
                    Apply(registry, exe, desired.GetValueOrDefault(exe), marks.GetValueOrDefault(exe), outcomes);
                }
                catch (Exception ex)
                {
                    outcomes.Add(new(exe, true, UiText.Text("Msg_WindowsPriority_Failed", "Windows priority for {0} was not updated: {1}", exe, ex.Message)));
                }
            }

            return outcomes;
        }

        private static void Apply(IWindowsPriorityRegistry registry, string exe, (int? Cpu, int? Io) want, WindowsPriorityMark? mark, List<WindowsPriorityOutcome> outcomes)
        {
            var residuals = new List<string>();
            var failures = new List<string>();
            var next = mark ?? new(false, false, !registry.ImageKeyExists(exe), !registry.OptionsKeyExists(exe));
            var changed = false;
            var foreign = false;
            foreach (var (name, value, marked) in new[]
            {
                (WindowsPriorityRulePolicy.CpuValueName, want.Cpu, next.Cpu),
                (WindowsPriorityRulePolicy.IoValueName, want.Io, next.Io),
            })
            {
                var keep = marked;
                if (value is { } wanted)
                {
                    var current = registry.Read(exe, name);
                    var text = wanted.ToString(CultureInfo.InvariantCulture);
                    var owned = current != null && registry.IsOwned(exe, name);
                    if (current != null && !owned)
                    {
                        // Someone else's value, equal or not: it is never taken over, so it is never removed later either.
                        keep = false;
                        foreign |= current != text;
                    }
                    else
                    {
                        keep = true;
                        next = name == WindowsPriorityRulePolicy.CpuValueName ? next with { Cpu = true } : next with { Io = true };
                        // The mark goes first: a value written and then lost track of could never be removed.
                        registry.SaveMark(exe, next);
                        if (current != text)
                        {
                            registry.Write(exe, name, wanted);
                            changed = true;
                        }
                    }
                }
                else if (marked)
                {
                    registry.Restore(exe, name, residuals, failures);
                    keep = failures.Count != 0;
                    changed = true;
                }

                next = name == WindowsPriorityRulePolicy.CpuValueName ? next with { Cpu = keep } : next with { Io = keep };
            }

            if (next is { Cpu: false, Io: false })
            {
                if (mark != null)
                {
                    registry.DeleteEmptyKeys(exe, next.CreatedImageKey, next.CreatedOptionsKey);
                    registry.SaveMark(exe, null);
                }
            }
            else
            {
                registry.SaveMark(exe, next);
            }

            if (foreign)
            {
                outcomes.Add(new(exe, true, UiText.Text("Msg_WindowsPriority_Foreign", "Windows priority for {0} was not changed: another program already set it.", exe)));
            }

            foreach (var problem in failures.Concat(residuals))
            {
                outcomes.Add(new(exe, true, problem));
            }

            if (changed && failures.Count == 0)
            {
                outcomes.Add(new(exe, false, want.Cpu == null && want.Io == null
                    ? UiText.Text("Msg_WindowsPriority_Removed", "Windows no longer applies a priority to {0}.", exe)
                    : UiText.Text("Msg_WindowsPriority_Applied", "Windows now applies the saved priority to every program named {0}, even when ThreadPilot is closed.", exe)));
            }
        }

        private static void Remove(IWindowsPriorityRegistry registry, string exe, WindowsPriorityMark mark, List<string> residuals, List<string> failures)
        {
            var before = failures.Count;
            if (mark.Cpu)
            {
                registry.Restore(exe, WindowsPriorityRulePolicy.CpuValueName, residuals, failures);
            }

            if (mark.Io)
            {
                registry.Restore(exe, WindowsPriorityRulePolicy.IoValueName, residuals, failures);
            }

            if (failures.Count == before)
            {
                registry.DeleteEmptyKeys(exe, mark.CreatedImageKey, mark.CreatedOptionsKey);
                registry.SaveMark(exe, null);
            }
        }

        private void OnRulesChanged(object? sender, EventArgs e) => TaskSafety.FireAndForget(Task.Run(this.SyncAsync), _ => { });
    }
}
