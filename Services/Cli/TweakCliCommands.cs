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
        string? ActiveGame,
        string Topology,
        CpuSelection? GameCpus,
        CpuSelection? BackgroundCpus,
        IReadOnlyList<string> ManualGames,
        IReadOnlyList<string> ExcludedGames,
        IReadOnlyList<string> ApoGames,
        IReadOnlyList<string> BackgroundProcesses);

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

                if (!before.IsAvailable)
                {
                    throw new CliCommandException(CliErrorCodes.NotFound, $"{name} is not available on this system{(string.IsNullOrEmpty(before.ErrorMessage) ? "." : $": {before.ErrorMessage}")}");
                }

                if (dryRun)
                {
                    return new[] { CliChange.Planned(name, "state", OnOff(before), after) };
                }

                var ok = await tweaks.SetAsync(tweak, enabled).ConfigureAwait(false);
                var now = await readers[tweak]().ConfigureAwait(false);
                return new[] { new CliChange(name, "state", OnOff(before), OnOff(now), ok ? CliChange.Applied : CliChange.Failed, now.ErrorMessage ?? now.StatusText) };
            });

            dispatcher.RegisterWrite("gameboost.on", (_, dryRun, _) => SetGameBoostAsync(settings, true, dryRun));
            dispatcher.RegisterWrite("gameboost.off", (_, dryRun, _) => SetGameBoostAsync(settings, false, dryRun));
        }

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
            new(Name(tweak), status.IsEnabled, status.IsAvailable, status.StatusText, status.ErrorMessage);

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
