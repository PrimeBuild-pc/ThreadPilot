namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Collections.ObjectModel;
    using System.IO;
    using System.Linq;
    using System.Text.RegularExpressions;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Models;
    using ThreadPilot.Services.Abstractions;
    using ThreadPilot.Helpers;

    public class PowerPlanService : IPowerPlanService
    {
        private static readonly Lazy<string> powerPlansPath = new(GetPowerPlansPath);
        private static readonly string powerCfgExecutablePath = Path.Combine(Environment.SystemDirectory, "powercfg.exe");
        private static readonly TimeSpan powerCfgTimeout = TimeSpan.FromSeconds(20);
        private static readonly Regex powerSchemeRegex = new(@"^.*?\b([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})[ \t]+\((.*)\)[ \t]*(\*)?[ \t]*\r?$", RegexOptions.Multiline | RegexOptions.Compiled);
        private static readonly Regex pathTraversalRegex = new(@"(^|[\\/])\.\.([\\/]|$)", RegexOptions.Compiled);

        private static string PowerPlansPath => powerPlansPath.Value;

        private readonly ILogger<PowerPlanService> logger;
        private readonly IEnhancedLoggingService enhancedLogger;
        private readonly IProcessRunner processRunner;
        private readonly Func<string> powerPlansPathProvider;

        public event EventHandler<PowerPlanChangedEventArgs>? PowerPlanChanged;

        public PowerPlanService(ILogger<PowerPlanService> logger, IEnhancedLoggingService enhancedLogger)
            : this(logger, enhancedLogger, new SystemProcessRunner(), null)
        {
        }

        public PowerPlanService(ILogger<PowerPlanService> logger, IEnhancedLoggingService enhancedLogger, IProcessRunner processRunner)
            : this(logger, enhancedLogger, processRunner, null)
        {
        }

        public PowerPlanService(
            ILogger<PowerPlanService> logger,
            IEnhancedLoggingService enhancedLogger,
            IProcessRunner processRunner,
            Func<string>? powerPlansPathProvider)
        {
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
            this.enhancedLogger = enhancedLogger ?? throw new ArgumentNullException(nameof(enhancedLogger));
            this.processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
            this.powerPlansPathProvider = powerPlansPathProvider ?? (() => PowerPlansPath);

            // Only a real powercfg call can be checked against the real Windows state.
            this.ReadActivePlan = processRunner is SystemProcessRunner
                ? () => WindowsPowerSettings.Instance.TryGetActivePlan(out var plan, out _) ? plan : null
                : () => null;
        }

        /// <summary>Gets the plan Windows reports as active, or null when it cannot be told; tests replace it.</summary>
        internal Func<Guid?> ReadActivePlan { get; init; }

        private static string GetPowerPlansPath()
        {
            StoragePaths.EnsureAppDataDirectories();

            if (StoreDistribution.IsStoreBuild)
            {
                return StoragePaths.PowerPlansDirectory;
            }

            // Check portable mode first (Powerplans folder next to EXE)
            var exeDir = AppContext.BaseDirectory;
            var portablePath = Path.Combine(exeDir, "Powerplans");
            if (Directory.Exists(portablePath) && Directory.EnumerateFiles(portablePath, "*.pow", SearchOption.AllDirectories).Any())
            {
                return portablePath;
            }

            // Installed mode: use AppData
            var appDataPath = StoragePaths.PowerPlansDirectory;

            // Ensure directory exists
            if (!Directory.Exists(appDataPath))
            {
                Directory.CreateDirectory(appDataPath);

                // If portable path exists but was empty, or we have bundled plans to copy
                // Copy any .pow files from portable location to AppData
                if (Directory.Exists(portablePath))
                {
                    foreach (var file in Directory.EnumerateFiles(portablePath, "*.pow", SearchOption.AllDirectories))
                    {
                        var relativePath = Path.GetRelativePath(portablePath, file);
                        var destFile = Path.Combine(appDataPath, relativePath);
                        if (!File.Exists(destFile))
                        {
                            try
                            {
                                Directory.CreateDirectory(Path.GetDirectoryName(destFile) ?? appDataPath);
                                File.Copy(file, destFile);
                            }
                            catch
                            {
                                // Ignore copy errors, plans may not be available
                            }
                        }
                    }
                }
            }

            return appDataPath;
        }

        public async Task<ObservableCollection<PowerPlanModel>> GetPowerPlansAsync()
        {
            var powerPlans = new ObservableCollection<PowerPlanModel>();
            var result = await this.RunPowerCfgAsync("/list").ConfigureAwait(false);
            var matches = powerSchemeRegex.Matches(result.StandardOutput);

            foreach (Match match in matches)
            {
                powerPlans.Add(this.ToPlan(match, match.Groups[3].Success));
            }

            return powerPlans;
        }

        /// <summary>Gets the full name of a plan by GUID, or null to use the one powercfg printed; tests replace it.</summary>
        internal Func<string, string?> ReadPlanName { get; init; } = WindowsPowerSettings.ReadPlanName;

        // powercfg prints in the console code page: a character that is not in it, such as the invisible left-to-right
        // mark at the end of some manufacturers' plan names, arrives here as "?".
        private PowerPlanModel ToPlan(Match match, bool isActive)
        {
            var guid = match.Groups[1].Value.Trim();
            var name = this.ReadPlanName(guid);
            return new PowerPlanModel
            {
                Guid = guid,
                Name = CleanPlanName(string.IsNullOrWhiteSpace(name) ? match.Groups[2].Value : name),
                IsActive = isActive,
            };
        }

        /// <summary>
        /// A plan name without invisible formatting characters (text direction marks and the like), which nobody can see or
        /// type. The two joiners stay: they change how some scripts are written.
        /// </summary>
        internal static string CleanPlanName(string name) => string.Concat(name.Where(c =>
            c is '\u200C' or '\u200D' || char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format)).Trim();

        public async Task<ObservableCollection<PowerPlanModel>> GetCustomPowerPlansAsync()
        {
            var customPlans = new ObservableCollection<PowerPlanModel>();
            var powerPlansPath = this.powerPlansPathProvider();
            if (!Directory.Exists(powerPlansPath))
            {
                return customPlans;
            }

            foreach (var file in Directory.EnumerateFiles(powerPlansPath, "*.pow", SearchOption.AllDirectories))
            {
                customPlans.Add(new PowerPlanModel
                {
                    Name = Path.GetFileNameWithoutExtension(file),
                    FilePath = file,
                    IsCustomPlan = true,
                });
            }

            return await Task.FromResult(customPlans).ConfigureAwait(false);
        }

        public async Task<bool> SetActivePowerPlan(PowerPlanModel powerPlan)
        {
            return await this.SetActivePowerPlanByGuidAsync(powerPlan.Guid, false).ConfigureAwait(false);
        }

        public async Task<bool> SetActivePowerPlanByGuidAsync(string powerPlanGuid, bool preventDuplicateChanges = true)
        {
            if (!Guid.TryParse(powerPlanGuid, out _))
            {
                this.logger.LogWarning("Rejected invalid power plan GUID: {PowerPlanGuid}", powerPlanGuid);
                return false;
            }

            try
            {
                // Check if change is needed when duplicate prevention is enabled
                if (preventDuplicateChanges)
                {
                    var isChangeNeeded = await this.IsPowerPlanChangeNeededAsync(powerPlanGuid).ConfigureAwait(false);
                    if (!isChangeNeeded)
                    {
                        this.logger.LogDebug("Power plan change skipped - already active: {PowerPlanGuid}", powerPlanGuid);
                        return true; // No change needed, consider it successful
                    }
                }

                // One "/list" names both plans and marks the active one: no separate /getactivescheme, and no
                // second /list after the switch (each call starts powercfg.exe).
                var plans = await this.GetPowerPlansAsync().ConfigureAwait(false);
                var previousPowerPlan = plans.FirstOrDefault(plan => plan.IsActive);
                var targetPowerPlan = plans.FirstOrDefault(plan => string.Equals(plan.Guid, powerPlanGuid, StringComparison.OrdinalIgnoreCase));

                this.logger.LogInformation(
                    "Attempting to change power plan from '{FromPlan}' to '{ToPlan}'",
                    previousPowerPlan?.Name ?? "Unknown", targetPowerPlan?.Name ?? "Unknown");

                await this.enhancedLogger.LogPowerPlanChangeAsync(
                    previousPowerPlan?.Name ?? "Unknown",
                    targetPowerPlan?.Name ?? "Unknown",
                    "Manual power plan change requested").ConfigureAwait(false);

                var result = await this.RunPowerCfgAsync("/setactive", powerPlanGuid).ConfigureAwait(false);
                var success = result.ExitCode == 0;

                // powercfg can succeed while Windows keeps another plan: read back what is really active.
                if (success && this.ReadActivePlan() is { } active && active != Guid.Parse(powerPlanGuid))
                {
                    var kept = plans.FirstOrDefault(plan => Guid.TryParse(plan.Guid, out var guid) && guid == active)?.Name ?? active.ToString("D");
                    this.logger.LogWarning("Windows kept the power plan '{ActivePlan}' instead of '{PowerPlanGuid}'", kept, powerPlanGuid);
                    await this.enhancedLogger.LogSystemEventAsync(
                        LogEventTypes.PowerPlan.ChangeFailed,
                        $"Windows kept the power plan '{kept}' instead of '{targetPowerPlan?.Name ?? powerPlanGuid}'",
                        Microsoft.Extensions.Logging.LogLevel.Warning).ConfigureAwait(false);
                    return false;
                }

                if (success)
                {
                    var newPowerPlan = targetPowerPlan == null
                        ? null
                        : new PowerPlanModel { Guid = targetPowerPlan.Guid, Name = targetPowerPlan.Name, IsActive = true };

                    this.logger.LogInformation("Power plan successfully changed to '{PowerPlan}'", newPowerPlan?.Name ?? "Unknown");

                    await this.enhancedLogger.LogPowerPlanChangeAsync(
                        previousPowerPlan?.Name ?? "Unknown",
                        newPowerPlan?.Name ?? "Unknown",
                        "Manual power plan change completed").ConfigureAwait(false);

                    this.PowerPlanChanged?.Invoke(this, new PowerPlanChangedEventArgs(
                        previousPowerPlan, newPowerPlan, "Manual power plan change"));
                }
                else
                {
                    this.logger.LogWarning(
                        "Failed to change power plan to '{PowerPlanGuid}' - powercfg exit code: {ExitCode}, stderr: {StdErr}",
                        powerPlanGuid,
                        result.ExitCode,
                        result.StandardError);

                    await this.enhancedLogger.LogSystemEventAsync(
                        LogEventTypes.PowerPlan.ChangeFailed,
                        $"Failed to change power plan to '{targetPowerPlan?.Name ?? powerPlanGuid}' - Exit code: {result.ExitCode}",
                        Microsoft.Extensions.Logging.LogLevel.Warning).ConfigureAwait(false);
                }

                return success;
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Exception occurred while changing power plan to '{PowerPlanGuid}'", powerPlanGuid);

                await this.enhancedLogger.LogErrorAsync(ex, "PowerPlanService.SetActivePowerPlanByGuidAsync",
                    new Dictionary<string, object>
                    {
                        ["PowerPlanGuid"] = powerPlanGuid,
                        ["PreventDuplicateChanges"] = preventDuplicateChanges,
                    }).ConfigureAwait(false);

                return false;
            }
        }

        public async Task<PowerPlanModel?> GetActivePowerPlan()
        {
            try
            {
                var result = await this.RunPowerCfgAsync("/getactivescheme").ConfigureAwait(false);
                var match = powerSchemeRegex.Match(result.StandardOutput);

                if (match.Success)
                {
                    return this.ToPlan(match, isActive: true);
                }

                this.logger.LogWarning("Could not parse active power plan from powercfg output.");
                return null;
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to read active power plan.");
                return null;
            }
        }

        public async Task<bool> ImportCustomPowerPlan(string filePath)
        {
            if (!this.TryNormalizePowerPlanPath(filePath, out var normalizedPath, out var validationError))
            {
                this.logger.LogWarning("Rejected power plan import path '{FilePath}': {ValidationError}", filePath, validationError);
                return false;
            }

            try
            {
                if (!await WindowsTweakHistory.ImportPlanAsync(normalizedPath, this.processRunner).ConfigureAwait(false))
                {
                    this.logger.LogWarning("Windows could not import the power plan from {Path}", normalizedPath);
                    return false;
                }

                this.logger.LogInformation("Imported custom power plan from '{Path}'", normalizedPath);
                return true;
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Exception occurred while importing custom power plan from '{Path}'", normalizedPath);
                await this.enhancedLogger.LogErrorAsync(ex, "PowerPlanService.ImportCustomPowerPlan",
                    new Dictionary<string, object> { ["Path"] = normalizedPath }).ConfigureAwait(false);
                return false;
            }
        }

        /// <summary>Gets records a created plan so uninstall can remove it, like an imported one; tests replace it.</summary>
        internal Func<string, IReadOnlyList<(Guid Setting, uint Value)>, IProcessRunner, Task> TrackCreatedPlanAsync { get; init; } = WindowsTweakHistory.TrackPlanAsync;

        /// <summary>Gets what drops the records of a deleted plan; tests replace it.</summary>
        internal Action<string> ForgetPlan { get; init; } = WindowsTweakHistory.ForgetPlan;

        /// <summary>Gets the processor name that selects the vendor settings; tests replace it.</summary>
        internal Func<string> CpuBrand { get; init; } = AntiStutterPreset.ReadCpuBrand;

        public async Task<AntiStutterPlanResult> CreateAntiStutterPlanAsync(bool cStatesOff, CpuTopologySnapshot topology)
        {
            ArgumentNullException.ThrowIfNull(topology);

            var guid = AntiStutterPreset.GuidFor(cStatesOff);
            var name = AntiStutterPreset.NameFor(cStatesOff);
            var exists = false;
            var isActive = false;
            var created = false;
            var success = false;
            var skipped = 0;
            string? error = null;

            try
            {
                var plans = await this.GetPowerPlansAsync().ConfigureAwait(false);
                var existing = plans.FirstOrDefault(plan => string.Equals(plan.Guid, guid, StringComparison.OrdinalIgnoreCase));
                exists = existing != null;
                isActive = existing?.IsActive == true;
                if (!exists)
                {
                    var active = plans.FirstOrDefault(plan => plan.IsActive);
                    if (active == null)
                    {
                        return new AntiStutterPlanResult(false, false, guid, name);
                    }

                    await this.RunRequiredPowerCfgAsync("/duplicatescheme", active.Guid, guid).ConfigureAwait(false);
                    created = true;
                    this.ForgetDeletedPlan(guid); // the preset keeps its GUID: records of an earlier copy deleted elsewhere are not about this one
                    await this.RunRequiredPowerCfgAsync("/changename", guid, name).ConfigureAwait(false);
                }

                var written = new List<(Guid Setting, uint Value)>();
                foreach (var value in AntiStutterPreset.Values(topology, this.CpuBrand(), cStatesOff))
                {
                    if (await this.TryWritePlanValueAsync(guid, value).ConfigureAwait(false))
                    {
                        written.Add((value.Setting, value.Value));
                    }
                    else
                    {
                        skipped++;
                    }
                }

                await this.TrackCreatedPlanAsync(guid, written, this.processRunner).ConfigureAwait(false);
                if (isActive)
                {
                    // Windows uses new values of the active plan only once it is set again.
                    await this.RunRequiredPowerCfgAsync("/setactive", guid).ConfigureAwait(false);
                }

                success = true;

                await this.enhancedLogger.LogUserActionAsync(
                    "PowerPlanCreated",
                    $"Created power plan {name}",
                    $"Guid: {guid}").ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                this.logger.LogError(ex, "Failed to create the power plan '{PowerPlan}'", name);
                await this.enhancedLogger.LogErrorAsync(ex, "PowerPlanService.CreateAntiStutterPlanAsync",
                    new Dictionary<string, object> { ["PowerPlanGuid"] = guid }).ConfigureAwait(false);
            }
            finally
            {
                // A half-written copy must not stay behind under a name that promises the preset.
                if (created && !success)
                {
                    await this.RunPowerCfgAsync("/delete", guid).ConfigureAwait(false);
                }
            }

            return new AntiStutterPlanResult(success, exists, guid, name, skipped, error);
        }

        /// <summary>False when this PC does not have the setting and the plan can do without it; throws when Windows rejects it.</summary>
        private async Task<bool> TryWritePlanValueAsync(string plan, PlanValue value)
        {
            var subgroup = value.Subgroup.ToString("D");
            var setting = value.Setting.ToString("D");
            var text = value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            try
            {
                await this.RunRequiredPowerCfgAsync("/setacvalueindex", plan, subgroup, setting, text).ConfigureAwait(false);
                await this.RunRequiredPowerCfgAsync("/setdcvalueindex", plan, subgroup, setting, text).ConfigureAwait(false);
                return true;
            }
            catch (InvalidOperationException) when (!AntiStutterPreset.IsRequired(value.Setting))
            {
                // Asked only after a failure: an absent setting fails the query too, a rejected value does not.
                var query = await this.RunPowerCfgAsync("/qh", plan, subgroup, setting).ConfigureAwait(false);
                if (query.ExitCode == 0)
                {
                    throw;
                }

                this.logger.LogInformation("Power setting {Setting} is not on this PC: skipped", setting);
                return false;
            }
        }

        private async Task RunRequiredPowerCfgAsync(params string[] arguments)
        {
            var result = await this.RunPowerCfgAsync(arguments).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    $"powercfg {string.Join(' ', arguments)} failed with exit code {result.ExitCode}: {result.StandardError.Trim()}");
            }
        }

        public async Task<bool> AddCustomPowerPlanFileAsync(string filePath)
        {
            if (!this.TryNormalizePowerPlanPath(filePath, out var normalizedPath, out var validationError))
            {
                this.logger.LogWarning("Rejected custom power plan file '{FilePath}': {ValidationError}", filePath, validationError);
                return false;
            }

            try
            {
                var powerPlansPath = this.powerPlansPathProvider();
                Directory.CreateDirectory(powerPlansPath);

                var fileName = Path.GetFileName(normalizedPath);
                var destinationPath = Path.Combine(powerPlansPath, fileName);

                // If user selects a file already in the managed folder, treat as success.
                if (string.Equals(normalizedPath, destinationPath, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (File.Exists(destinationPath))
                {
                    var baseName = Path.GetFileNameWithoutExtension(fileName);
                    var extension = Path.GetExtension(fileName);
                    var suffix = 1;

                    do
                    {
                        destinationPath = Path.Combine(powerPlansPath, $"{baseName}_{suffix}{extension}");
                        suffix++;
                    }
                    while (File.Exists(destinationPath));
                }

                File.Copy(normalizedPath, destinationPath, false);

                this.logger.LogInformation(
                    "Added custom power plan file '{SourcePath}' as '{DestinationPath}'",
                    normalizedPath,
                    destinationPath);

                await Task.CompletedTask.ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Failed to add custom power plan file '{Path}'", normalizedPath);
                await this.enhancedLogger.LogErrorAsync(ex, "PowerPlanService.AddCustomPowerPlanFileAsync",
                    new Dictionary<string, object> { ["Path"] = normalizedPath }).ConfigureAwait(false);
                return false;
            }
        }

        public async Task<bool> DeletePowerPlanAsync(string powerPlanGuid)
        {
            if (!Guid.TryParse(powerPlanGuid, out _))
            {
                this.logger.LogWarning("Rejected invalid power plan GUID for delete: {PowerPlanGuid}", powerPlanGuid);
                return false;
            }

            try
            {
                var activePlan = await this.GetActivePowerPlan().ConfigureAwait(false);
                if (string.Equals(activePlan?.Guid, powerPlanGuid, StringComparison.OrdinalIgnoreCase))
                {
                    this.logger.LogWarning("Blocked deletion of active power plan: {PowerPlanGuid}", powerPlanGuid);
                    await this.enhancedLogger.LogSystemEventAsync(
                        LogEventTypes.PowerPlan.ChangeFailed,
                        $"Blocked deletion of active power plan '{activePlan?.Name ?? powerPlanGuid}'",
                        Microsoft.Extensions.Logging.LogLevel.Warning).ConfigureAwait(false);
                    return false;
                }

                var targetPlan = await this.GetPowerPlanByGuidAsync(powerPlanGuid).ConfigureAwait(false);
                var result = await this.RunPowerCfgAsync("/delete", powerPlanGuid).ConfigureAwait(false);
                var success = result.ExitCode == 0;

                if (success)
                {
                    this.ForgetDeletedPlan(powerPlanGuid);
                    this.logger.LogInformation("Deleted power plan '{PowerPlan}' ({PowerPlanGuid})", targetPlan?.Name ?? "Unknown", powerPlanGuid);
                    await this.enhancedLogger.LogUserActionAsync(
                        "PowerPlanDeleted",
                        $"Deleted power plan {targetPlan?.Name ?? powerPlanGuid}",
                        $"Guid: {powerPlanGuid}").ConfigureAwait(false);
                }
                else
                {
                    this.logger.LogWarning(
                        "Failed to delete power plan '{PowerPlanGuid}' - powercfg exit code: {ExitCode}, stderr: {StdErr}",
                        powerPlanGuid,
                        result.ExitCode,
                        result.StandardError);

                    await this.enhancedLogger.LogSystemEventAsync(
                        LogEventTypes.PowerPlan.ChangeFailed,
                        $"Failed to delete power plan '{targetPlan?.Name ?? powerPlanGuid}' - Exit code: {result.ExitCode}",
                        Microsoft.Extensions.Logging.LogLevel.Warning).ConfigureAwait(false);
                }

                return success;
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Exception occurred while deleting power plan '{PowerPlanGuid}'", powerPlanGuid);
                await this.enhancedLogger.LogErrorAsync(ex, "PowerPlanService.DeletePowerPlanAsync",
                    new Dictionary<string, object> { ["PowerPlanGuid"] = powerPlanGuid }).ConfigureAwait(false);
                return false;
            }
        }

        // Best effort: a record left behind is dropped at uninstall, so it must not turn a deleted plan into a failure.
        private void ForgetDeletedPlan(string powerPlanGuid)
        {
            try
            {
                this.ForgetPlan(powerPlanGuid);
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Could not remove the records of the deleted power plan {PowerPlanGuid}", powerPlanGuid);
            }
        }

        public async Task<string?> GetActivePowerPlanGuidAsync()
        {
            var activePlan = await this.GetActivePowerPlan().ConfigureAwait(false);
            return activePlan?.Guid;
        }

        public async Task<bool> PowerPlanExistsAsync(string powerPlanGuid)
        {
            if (!Guid.TryParse(powerPlanGuid, out _))
            {
                return false;
            }

            var powerPlans = await this.GetPowerPlansAsync().ConfigureAwait(false);
            return powerPlans.Any(p => string.Equals(p.Guid, powerPlanGuid, StringComparison.OrdinalIgnoreCase));
        }

        public async Task<PowerPlanModel?> GetPowerPlanByGuidAsync(string powerPlanGuid)
        {
            if (!Guid.TryParse(powerPlanGuid, out _))
            {
                return null;
            }

            var powerPlans = await this.GetPowerPlansAsync().ConfigureAwait(false);
            return powerPlans.FirstOrDefault(p => string.Equals(p.Guid, powerPlanGuid, StringComparison.OrdinalIgnoreCase));
        }

        public async Task<bool> IsPowerPlanChangeNeededAsync(string targetPowerPlanGuid)
        {
            try
            {
                var currentGuid = await this.GetActivePowerPlanGuidAsync().ConfigureAwait(false);

                // Only the plan active now counts: one set earlier may have been replaced outside ThreadPilot.
                // Automatic switches are also limited by PowerPlanTransitionGate (same plan, 2 seconds).
                return !string.Equals(currentGuid, targetPowerPlanGuid, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Could not determine if power plan change is needed for '{PowerPlanGuid}'", targetPowerPlanGuid);
                return true; // If we can't determine, assume change is needed
            }
        }

        private bool TryNormalizePowerPlanPath(string filePath, out string normalizedPath, out string error)
        {
            normalizedPath = string.Empty;

            if (string.IsNullOrWhiteSpace(filePath))
            {
                error = UiText.Text("Msg_PowerPlan_PathIsEmpty", "Path is empty.");
                return false;
            }

            if (pathTraversalRegex.IsMatch(filePath))
            {
                error = UiText.Text("Msg_PowerPlan_PathTraversalSegmentsAreNot", "Path traversal segments are not allowed.");
                return false;
            }

            if (!Path.IsPathFullyQualified(filePath))
            {
                error = UiText.Text("Msg_PowerPlan_PathMustBeAbsolute", "Path must be absolute.");
                return false;
            }

            try
            {
                normalizedPath = Path.GetFullPath(filePath);
            }
            catch (Exception ex)
            {
                error = UiText.Text("Msg_PowerPlan_InvalidFilePath", "Invalid file path: {0}", ex.Message);
                return false;
            }

            if (!string.Equals(Path.GetExtension(normalizedPath), ".pow", StringComparison.OrdinalIgnoreCase))
            {
                error = UiText.Text("Msg_PowerPlan_OnlyPowFilesAreSupported", "Only .pow files are supported.");
                return false;
            }

            if (!File.Exists(normalizedPath))
            {
                error = UiText.Text("Msg_PowerPlan_FileDoesNotExist", "File does not exist.");
                return false;
            }

            var fileInfo = new FileInfo(normalizedPath);
            if (fileInfo.Length == 0)
            {
                error = UiText.Text("Msg_PowerPlan_PowerPlanFileIsEmpty", "Power plan file is empty.");
                return false;
            }

            if (fileInfo.Length > 10 * 1024 * 1024)
            {
                error = UiText.Text("Msg_PowerPlan_PowerPlanFileSizeExceeds", "Power plan file size exceeds 10 MB limit.");
                return false;
            }

            error = string.Empty;
            return true;
        }

        private Task<ProcessRunResult> RunPowerCfgAsync(params string[] arguments) =>
            this.processRunner.RunAsync(powerCfgExecutablePath, arguments, powerCfgTimeout);
    }
}
