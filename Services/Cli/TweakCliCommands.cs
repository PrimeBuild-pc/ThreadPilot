namespace ThreadPilot.Services.Cli
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using ThreadPilot.Cli.Protocol;
    using ThreadPilot.Models;

    public sealed record TweakDto(string Name, bool Enabled, bool Available, string? Status, string? Error);

    public sealed record GameBoostStatusDto(
        bool Enabled,
        string Mode,
        bool AboveNormalPriority,
        bool NetworkPriority,
        bool ReleaseOnSwitch,
        string? ActiveGame,
        string Topology,
        CpuSelection? GameCpus,
        CpuSelection? BackgroundCpus,
        IReadOnlyList<string> ManualGames,
        IReadOnlyList<string> ExcludedGames,
        IReadOnlyList<string> ApoGames,
        IReadOnlyList<string> BackgroundProcesses);

    public sealed record GameBoostListDto(string List, IReadOnlyList<string> Entries);

    public sealed record GameInspectDto(string Report, string Topology, string? PowerPlan);

    /// <summary>The "tweak" and "gameboost" groups.</summary>
    public static class TweakCliCommands
    {
        public static void Register(
            CliCommandDispatcher dispatcher,
            ISystemTweaksService tweaks,
            IGameSessionService gameSession,
            IApplicationSettingsService settings,
            IPowerPlanService powerPlans)
        {
            var readers = Readers(tweaks);

            // Sequential on purpose: some readers shell out (powercfg, bcdedit) and the service is not built for parallel calls.
            dispatcher.Register("tweak.list", CliAccess.Read, async (_, ct) =>
            {
                var result = new List<TweakDto>();
                foreach (var (tweak, read) in readers)
                {
                    ct.ThrowIfCancellationRequested();
                    result.Add(Dto(tweak, await read().ConfigureAwait(false)));
                }

                return result;
            });

            dispatcher.Register("tweak.get", CliAccess.Read, async (args, _) =>
            {
                var tweak = Parse(CliArgs.Required(args, "name"));
                return Dto(tweak, await readers[tweak]().ConfigureAwait(false));
            });

            dispatcher.Register("gameboost.status", CliAccess.Read, async (_, _) =>
            {
                var s = settings.Settings;
                var decision = await gameSession.GetDecisionAsync().ConfigureAwait(false);
                return new GameBoostStatusDto(
                    s.GameBoostEnabled,
                    s.GameBoostMode.ToString(),
                    s.GameBoostAboveNormalPriority,
                    s.GameBoostNetworkPriority,
                    s.GameBoostReleaseOnSwitch,
                    gameSession.ActiveGameName,
                    decision.Kind.ToString(),
                    decision.GameSelection,
                    decision.BackgroundSelection,
                    s.GameBoostManualGames.ToList(),
                    s.GameBoostExcludedGames.ToList(),
                    s.GameBoostApoGames.ToList(),
                    s.GameBoostBackgroundProcesses.ToList());
            });

            // Same report as "Inspect game" in System Tweaks.
            dispatcher.Register("gameboost.inspect", CliAccess.Read, async (_, ct) =>
            {
                var decision = await gameSession.GetDecisionAsync().ConfigureAwait(false);
                var report = await Task.Run(() => GameDiagnosticReport.Read(decision), ct).ConfigureAwait(false);
                var plan = await powerPlans.GetActivePowerPlan().ConfigureAwait(false);
                return new GameInspectDto(report.Trim(), decision.Kind.ToString(), plan?.Name);
            });

            dispatcher.RegisterWrite("tweak.set", async (args, dryRun, _) =>
            {
                var tweak = Parse(CliArgs.Required(args, "name"));
                var enabled = CliArgs.Required(args, "state").ToLowerInvariant() switch
                {
                    "on" => true,
                    "off" => false,
                    _ => throw new ArgumentException("'state' must be on or off."),
                };
                var name = Name(tweak);
                var before = await readers[tweak]().ConfigureAwait(false);
                var after = enabled ? "on" : "off";
                if (SystemTweakActions.IsGuided(tweak))
                {
                    // As the System Tweaks card: ThreadPilot does not write this one, it opens the Windows Settings page.
                    var opened = !dryRun && await tweaks.OpenSettingsAsync(tweak).ConfigureAwait(false);
                    return new[] { new CliChange(name, "state", OnOff(before), OnOff(before), CliChange.Unchanged, dryRun ? "Changed in Windows Settings; tp would open the page." : opened ? "Changed in Windows Settings: the page is open." : "Changed in Windows Settings.") };
                }

                // Locked on (GPU MSI Mode on MSI-only hardware): it cannot be switched, but "on" is already true.
                if (!before.IsAvailable && enabled && before.IsEnabled)
                {
                    return new[] { new CliChange(name, "state", "on", "on", CliChange.Unchanged, before.ErrorMessage) };
                }

                if (!before.IsAvailable)
                {
                    throw new CliCommandException(CliErrorCodes.NotFound, $"{name} is not available on this system{(string.IsNullOrEmpty(before.ErrorMessage) ? "." : $": {before.ErrorMessage}")}");
                }

                if (dryRun)
                {
                    // On for one power source only counts as off (or on), but setting that state still changes the other source.
                    return new[]
                    {
                        before.PowerSources == null
                            ? CliChange.Planned(name, "state", OnOff(before), after)
                            : new CliChange(name, "state", OnOff(before), after, CliChange.WouldChange, PowerSourceText(before)),
                    };
                }

                var ok = await tweaks.SetAsync(tweak, enabled).ConfigureAwait(false);
                var now = await readers[tweak]().ConfigureAwait(false);
                return new[] { new CliChange(name, "state", OnOff(before), OnOff(now), ok ? CliChange.Applied : CliChange.Failed, now.ErrorMessage ?? now.StatusText ?? PowerSourceText(now)) };
            });

            dispatcher.Register("gameboost.lists.show", CliAccess.Read, (_, _) => Task.FromResult<object?>(
                Lists.Select(l => new GameBoostListDto(l.Key, l.Get(settings.Settings).ToList())).ToList()));

            // The four lists of System Tweaks; entries are saved as typed (a bare name, or a full path for one executable).
            dispatcher.RegisterWrite("gameboost.lists.add", (args, dryRun, _) => EditListAsync(settings, args, dryRun, add: true));
            dispatcher.RegisterWrite("gameboost.lists.remove", (args, dryRun, _) => EditListAsync(settings, args, dryRun, add: false));

            dispatcher.RegisterWrite("gameboost.on", (_, dryRun, _) => SetGameBoostAsync(settings, true, dryRun));
            dispatcher.RegisterWrite("gameboost.off", (_, dryRun, _) => SetGameBoostAsync(settings, false, dryRun));
        }

        private static readonly (string Key, Func<ApplicationSettingsModel, List<string>> Get, Action<ApplicationSettingsModel, List<string>> Set)[] Lists =
        [
            ("games", s => s.GameBoostManualGames, (s, v) => s.GameBoostManualGames = v),
            ("excluded", s => s.GameBoostExcludedGames, (s, v) => s.GameBoostExcludedGames = v),
            ("apo", s => s.GameBoostApoGames, (s, v) => s.GameBoostApoGames = v),
            ("background", s => s.GameBoostBackgroundProcesses, (s, v) => s.GameBoostBackgroundProcesses = v),
        ];

        private static async Task<object?> EditListAsync(IApplicationSettingsService settings, System.Text.Json.JsonElement args, bool dryRun, bool add)
        {
            var key = CliArgs.Required(args, "list").ToLowerInvariant();
            var list = Lists.FirstOrDefault(l => l.Key == key);
            if (list.Key is null)
            {
                throw new ArgumentException("'list' must be games, excluded, apo or background.");
            }

            var entry = CliArgs.Required(args, "entry").Trim();
            var current = list.Get(settings.Settings);
            var existing = current.FirstOrDefault(e => SameEntry(e, entry));
            if (!add && existing is null)
            {
                throw new CliCommandException(CliErrorCodes.NotFound, $"'{entry}' is not in the {key} list. See 'tp gameboost lists show'.");
            }

            var changed = add ? existing is null : true;
            var status = !changed ? CliChange.Unchanged : dryRun ? CliChange.WouldChange : CliChange.Applied;
            if (changed && !dryRun)
            {
                await settings.EditSettingsAsync(draft =>
                {
                    var items = list.Get(draft).Where(e => !SameEntry(e, entry)).ToList();
                    if (add)
                    {
                        items.Add(entry);
                    }

                    list.Set(draft, items);
                }).ConfigureAwait(false);
            }

            return new[] { new CliChange(key, "entry", add ? null : existing, add ? entry : null, status) };
        }

        // "C:\x\Game.exe", "Game.exe" and "game" are one entry unless a directory pins an exact executable.
        private static bool SameEntry(string a, string b) =>
            a.Contains('\\') || b.Contains('\\')
                ? string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase)
                : string.Equals(GameBoostProcessLists.Normalize(a), GameBoostProcessLists.Normalize(b), StringComparison.OrdinalIgnoreCase);

        private static string OnOff(TweakStatus status) => status.IsEnabled ? "on" : "off";

        // Same settings write as the Game Boost switch in System Tweaks; the game session service reacts to it.
        private static async Task<object?> SetGameBoostAsync(IApplicationSettingsService settings, bool enabled, bool dryRun)
        {
            var before = settings.Settings.GameBoostEnabled ? "on" : "off";
            var after = enabled ? "on" : "off";
            if (dryRun)
            {
                return new[] { CliChange.Planned("Game Boost", "state", before, after) };
            }

            await settings.EditSettingsAsync(draft => draft.GameBoostEnabled = enabled).ConfigureAwait(false);
            return new[] { new CliChange("Game Boost", "state", before, after, CliChange.Applied) };
        }

        /// <summary>CLI name of a tweak: kebab case of the enum (CStates → c-states, GpuMsiMode → gpu-msi-mode).</summary>
        internal static string Name(SystemTweak tweak)
        {
            var text = tweak.ToString();
            var name = new StringBuilder();
            for (var i = 0; i < text.Length; i++)
            {
                if (i > 0 && char.IsUpper(text[i]))
                {
                    name.Append('-');
                }

                name.Append(char.ToLowerInvariant(text[i]));
            }

            return name.ToString();
        }

        /// <summary>Accepts the kebab name or the enum name, any case ("hags", "gpu-msi-mode", "GpuMsiMode").</summary>
        internal static SystemTweak Parse(string name) =>
            Enum.TryParse<SystemTweak>(name.Replace("-", string.Empty, StringComparison.Ordinal), ignoreCase: true, out var tweak)
            && Enum.IsDefined(tweak)
            && !int.TryParse(name, out _)
                ? tweak
                : throw new CliCommandException(CliErrorCodes.NotFound, $"Unknown tweak '{name}'. See 'tp tweak list'.");

        private static TweakDto Dto(SystemTweak tweak, TweakStatus status) =>
            new(Name(tweak), status.IsEnabled, status.IsAvailable, status.StatusText ?? PowerSourceText(status), status.ErrorMessage);

        private static string? PowerSourceText(TweakStatus status) => status.PowerSources is { } sources
            ? $"{(sources.PluggedIn ? "on" : "off")} while plugged in, {(sources.OnBattery ? "on" : "off")} on battery"
            : null;

        private static Dictionary<SystemTweak, Func<Task<TweakStatus>>> Readers(ISystemTweaksService t) => new()
        {
            [SystemTweak.GameMode] = t.GetGameModeStatusAsync,
            [SystemTweak.CoreParking] = t.GetCoreParkingStatusAsync,
            [SystemTweak.CStates] = t.GetCStatesStatusAsync,
            [SystemTweak.MemoryIntegrity] = t.GetMemoryIntegrityStatusAsync,
            [SystemTweak.Hags] = t.GetHagsStatusAsync,
            [SystemTweak.WindowedOptimizations] = t.GetWindowedOptimizationsStatusAsync,
            [SystemTweak.UsbSelectiveSuspend] = t.GetUsbSelectiveSuspendStatusAsync,
            [SystemTweak.PointerPrecision] = t.GetPointerPrecisionStatusAsync,
            [SystemTweak.AccessibilityShortcuts] = t.GetAccessibilityShortcutsStatusAsync,
            [SystemTweak.EthernetPowerSaving] = t.GetEthernetPowerSavingStatusAsync,
            [SystemTweak.InterruptModeration] = t.GetInterruptModerationStatusAsync,
            [SystemTweak.GpuMsiMode] = t.GetGpuMsiModeStatusAsync,
            [SystemTweak.SysMain] = t.GetSysMainStatusAsync,
            [SystemTweak.Prefetch] = t.GetPrefetchStatusAsync,
            [SystemTweak.PowerThrottling] = t.GetPowerThrottlingStatusAsync,
            [SystemTweak.HighSchedulingCategory] = t.GetHighSchedulingCategoryStatusAsync,
            [SystemTweak.MenuShowDelay] = t.GetMenuShowDelayStatusAsync,
            [SystemTweak.BackgroundRecording] = t.GetBackgroundRecordingStatusAsync,
        };
    }
}
