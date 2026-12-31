namespace ThreadPilot.Services.Cli
{
    using System;
    using System.IO;
    using System.Linq;
    using System.Threading.Tasks;
    using ThreadPilot.Cli.Protocol;
    using ThreadPilot.Models;

    public sealed record PowerPlanRowDto(string Guid, string Name, bool Active, string? Description);

    public sealed record ActivePowerPlanDto(string? Guid, string? Name, string? DefaultGuid, string? DefaultName);

    public sealed record MonitorStatusDto(bool Running, string Status);

    /// <summary>The "powerplan" and "monitor" groups.</summary>
    public static class PowerPlanCliCommands
    {
        public static void Register(
            CliCommandDispatcher dispatcher,
            IPowerPlanService powerPlans,
            IProcessPowerPlanAssociationService associations,
            IProcessMonitorManagerService monitor,
            ICpuTopologyProvider cpuTopology)
        {
            dispatcher.RegisterWrite("powerplan.antistutter", async (args, dryRun, _) =>
            {
                var cStatesOff = CliArgs.Bool(args, "cstatesOff");
                var name = AntiStutterPreset.NameFor(cStatesOff);
                if (dryRun)
                {
                    return new[] { CliChange.Planned(name, "power plan", null, "created from the active plan, not activated") };
                }

                var topology = await cpuTopology.GetTopologySnapshotAsync().ConfigureAwait(false);
                var result = await powerPlans.CreateAntiStutterPlanAsync(cStatesOff, topology).ConfigureAwait(false);
                return new[] { new CliChange(name, "power plan", null, result.Success ? (result.AlreadyExisted ? "settings written again" : "created") + (result.SkippedSettings > 0 ? $" ({result.SkippedSettings} settings not on this PC skipped)" : string.Empty) : null, result.Success ? CliChange.Applied : CliChange.Failed, result.Success ? null : result.Error ?? "Windows could not create this power plan.") };
            });

            dispatcher.Register("powerplan.list", CliAccess.Read, async (_, _) =>
                (await powerPlans.GetPowerPlansAsync().ConfigureAwait(false))
                    .Select(p => new PowerPlanRowDto(p.Guid, p.Name, p.IsActive, string.IsNullOrEmpty(p.Description) ? null : p.Description))
                    .ToList());

            // Default = the plan ThreadPilot restores when no associated process runs.
            dispatcher.Register("powerplan.active", CliAccess.Read, async (_, _) =>
            {
                var active = await powerPlans.GetActivePowerPlan().ConfigureAwait(false);
                var configuration = associations.Configuration;
                return new ActivePowerPlanDto(
                    active?.Guid,
                    active?.Name,
                    NullIfEmpty(configuration.DefaultPowerPlanGuid),
                    NullIfEmpty(configuration.DefaultPowerPlanName));
            });

            dispatcher.Register("monitor.status", CliAccess.Read, (_, _) =>
                Task.FromResult<object?>(new MonitorStatusDto(monitor.IsRunning, monitor.Status)));

            dispatcher.RegisterWrite("powerplan.set", async (args, dryRun, _) =>
            {
                var plan = await FindAsync(powerPlans, CliArgs.Required(args, "plan")).ConfigureAwait(false);
                var before = (await powerPlans.GetActivePowerPlan().ConfigureAwait(false))?.Name;
                if (dryRun)
                {
                    return new[] { CliChange.Planned("system", "power plan", before, plan.Name) };
                }

                var ok = await powerPlans.SetActivePowerPlan(plan).ConfigureAwait(false);
                return new[] { new CliChange("system", "power plan", before, plan.Name, ok ? CliChange.Applied : CliChange.Failed, ok ? null : $"Windows did not switch to {plan.Name}.") };
            });

            // The plan ThreadPilot restores when no associated process runs (Associations tab).
            dispatcher.RegisterWrite("powerplan.default", async (args, dryRun, _) =>
            {
                var plan = await FindAsync(powerPlans, CliArgs.Required(args, "plan")).ConfigureAwait(false);
                var before = NullIfEmpty(associations.Configuration.DefaultPowerPlanName);
                if (dryRun)
                {
                    return new[] { CliChange.Planned("ThreadPilot", "default power plan", before, plan.Name) };
                }

                var ok = await associations.SetDefaultPowerPlanAsync(plan.Guid, plan.Name).ConfigureAwait(false);
                return new[] { new CliChange("ThreadPilot", "default power plan", before, plan.Name, ok ? CliChange.Applied : CliChange.Failed) };
            });

            // The elevated app never opens a path the client names: tp sends the .pow bytes, the app writes them where only admins can.
            dispatcher.RegisterWrite("powerplan.import", async (args, dryRun, _) =>
            {
                var name = Path.GetFileName(CliArgs.Required(args, "name"));
                var bytes = DecodePlanFile(CliArgs.Required(args, "content"), name);
                if (dryRun)
                {
                    return new[] { CliChange.Planned(name, "power plan", null, "imported") };
                }

                var before = (await powerPlans.GetPowerPlansAsync().ConfigureAwait(false)).Select(p => p.Guid).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var directory = AdminOnlyDirectory.Create(Path.Combine(ImportRoot, $"ThreadPilot-powerplan-{Guid.NewGuid():N}"));
                try
                {
                    var file = Path.Combine(directory, "plan.pow");
                    await File.WriteAllBytesAsync(file, bytes).ConfigureAwait(false);
                    var ok = await powerPlans.ImportCustomPowerPlan(file).ConfigureAwait(false);
                    var added = ok
                        ? (await powerPlans.GetPowerPlansAsync().ConfigureAwait(false)).Where(p => !before.Contains(p.Guid)).Select(p => p.Name).ToList()
                        : [];
                    return new[] { new CliChange(name, "power plan", null, added.Count > 0 ? string.Join(", ", added) : (ok ? "imported" : null), ok ? CliChange.Applied : CliChange.Failed, ok ? null : "Windows could not import this power plan file.") };
                }
                finally
                {
                    TryDelete(directory);
                }
            });

            dispatcher.RegisterWrite("powerplan.delete", async (args, dryRun, _) =>
            {
                var plan = await FindAsync(powerPlans, CliArgs.Required(args, "plan")).ConfigureAwait(false);
                var active = await powerPlans.GetActivePowerPlan().ConfigureAwait(false);
                if (plan.IsActive || string.Equals(plan.Guid, active?.Guid, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException("Switch to another power plan before deleting the active plan ('tp powerplan set').");
                }

                if (dryRun)
                {
                    return new[] { CliChange.Planned(plan.Name, "power plan", "installed", "deleted") };
                }

                var ok = await powerPlans.DeletePowerPlanAsync(plan.Guid).ConfigureAwait(false);
                return new[] { new CliChange(plan.Name, "power plan", "installed", ok ? "deleted" : null, ok ? CliChange.Applied : CliChange.Failed, ok ? null : "Windows may not allow this plan to be removed.") };
            });

            dispatcher.RegisterWrite("monitor.start", (_, dryRun, _) => SetMonitoringAsync(monitor, true, dryRun));
            dispatcher.RegisterWrite("monitor.stop", (_, dryRun, _) => SetMonitoringAsync(monitor, false, dryRun));
        }

        /// <summary>Largest .pow file accepted (a real plan is a few KB).</summary>
        internal const int MaxPlanFileBytes = 1024 * 1024;

        /// <summary>Gets or sets where the import writes its temporary copy; tests point it at a plain temp folder.</summary>
        internal static string ImportRoot { get; set; } = AdminOnlyDirectory.DefaultRoot;

        /// <summary>The bytes of a .pow file sent as base64; a plan is a registry hive, so it starts with "regf".</summary>
        internal static byte[] DecodePlanFile(string base64, string name)
        {
            if (!string.Equals(Path.GetExtension(name), ".pow", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Only .pow files are supported.");
            }

            var bytes = Convert.FromBase64String(base64);
            if (bytes.Length == 0 || bytes.Length > MaxPlanFileBytes)
            {
                throw new ArgumentException($"A power plan file must be between 1 byte and {MaxPlanFileBytes / 1024} KB.");
            }

            return bytes.AsSpan().StartsWith("regf"u8) ? bytes : throw new ArgumentException($"'{name}' is not a Windows power plan file.");
        }

        private static void TryDelete(string directory)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Left in the admin-only temp folder; uninstall cleanup removes ThreadPilot-* leftovers.
            }
        }

        /// <summary>A plan by GUID or by name, any case. Invisible characters in either name do not matter.</summary>
        internal static async Task<PowerPlanModel> FindAsync(IPowerPlanService powerPlans, string key)
        {
            var plans = await powerPlans.GetPowerPlansAsync().ConfigureAwait(false);
            return plans.FirstOrDefault(p => string.Equals(p.Guid, key.Trim('{', '}'), StringComparison.OrdinalIgnoreCase))
                ?? plans.FirstOrDefault(p => string.Equals(PowerPlanService.CleanPlanName(p.Name), PowerPlanService.CleanPlanName(key), StringComparison.OrdinalIgnoreCase))
                ?? throw new CliCommandException(CliErrorCodes.NotFound, $"No power plan named '{key}'. See 'tp powerplan list'.");
        }

        // Same call as the Associations tab buttons; the tab's "are you sure" dialog stays a GUI thing.
        private static async Task<object?> SetMonitoringAsync(IProcessMonitorManagerService monitor, bool enabled, bool dryRun)
        {
            var before = monitor.IsRunning ? "running" : "stopped";
            var after = enabled ? "running" : "stopped";
            if (dryRun)
            {
                return new[] { CliChange.Planned("ThreadPilot", "monitoring", before, after) };
            }

            await monitor.SetAutomationMonitoringEnabledAsync(enabled).ConfigureAwait(false);
            return new[] { new CliChange("ThreadPilot", "monitoring", before, after, CliChange.Applied) };
        }

        private static string? NullIfEmpty(string value) => string.IsNullOrEmpty(value) ? null : value;
    }
}
