namespace ThreadPilot.Services.Cli
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Reflection;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using System.Threading.Tasks;
    using ThreadPilot.Cli.Protocol;
    using ThreadPilot.Models;

    public sealed record UpdateCheckDto(string Status, string Current, string? Latest, bool UpdateAvailable, bool Prerelease, string? ReleasePage, string Message);

    /// <summary>The "settings" group, write side (set, export, import, reset), and the "update" group.</summary>
    public static class SettingsCliCommands
    {
        // Settings that need more than the value: the app does the rest when the GUI changes them, or tp has a command for it.
        private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
        {
            "id", "createdAt", "updatedAt",
            "customTrayIconPath", // a path the elevated app would load
            "autostartWithWindows", // also registers or removes the startup task: use the Settings tab
            "defaultPowerPlanId", "defaultPowerPlanName", // live in the associations: tp powerplan default
            "enableAutomationMonitoring", // tp monitor start | stop
            "enableCommandLineControl", // turning it off would cut tp off mid-answer: use the Settings tab
            "hasMigratedCpuAssignmentModeDefault", "hasMigratedPersistentRuleCpuAssignmentModes",
        };

        private static readonly Lazy<IReadOnlyDictionary<string, PropertyInfo>> Keys = new(() =>
            typeof(ApplicationSettingsModel)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanRead && p.CanWrite && p.GetCustomAttribute<JsonIgnoreAttribute>() is null && IsSimple(p.PropertyType))
                .ToDictionary(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name), p => p, StringComparer.OrdinalIgnoreCase)
                .Where(k => !Excluded.Contains(k.Key))
                .ToDictionary(k => k.Key, k => k.Value, StringComparer.OrdinalIgnoreCase));

        public static void Register(
            CliCommandDispatcher dispatcher,
            IApplicationSettingsService settings,
            ConfigurationBackupService backup,
            IUpdateService updates)
        {
            dispatcher.RegisterWrite("settings.set", async (args, dryRun, _) =>
            {
                var key = CliArgs.Required(args, "key");
                var text = CliArgs.String(args, "value") ?? throw new ArgumentException("'value' is required.");
                if (!Keys.Value.TryGetValue(key, out var property))
                {
                    throw new ArgumentException($"'{key}' is not a setting tp can change. Settings: {string.Join(", ", Keys.Value.Keys.Order(StringComparer.OrdinalIgnoreCase))}.");
                }

                var name = JsonNamingPolicy.CamelCase.ConvertName(property.Name);
                var value = Convert(text, property.PropertyType, name);
                var before = Show(property.GetValue(settings.Settings));
                if (dryRun)
                {
                    return new[] { CliChange.Planned("settings", name, before, Show(value)) };
                }

                await settings.EditSettingsAsync(draft => property.SetValue(draft, value)).ConfigureAwait(false);

                // The service may have corrected the value (a duration clamped to its range): report what is stored.
                var after = Show(property.GetValue(settings.Settings));
                return new[] { new CliChange("settings", name, before, after, before == after ? CliChange.Unchanged : CliChange.Applied, after == Show(value) ? null : "ThreadPilot corrected the value.") };
            });

            // Read access on purpose: it writes nothing; tp writes the file, the app never opens a path from the client.
            dispatcher.Register("settings.export", CliAccess.Read, async (_, _) =>
                ConfigurationBackupService.Serialize(await backup.CaptureAsync(settings.Settings).ConfigureAwait(false)));

            dispatcher.RegisterWrite("settings.import", async (args, dryRun, _) =>
            {
                var json = CliArgs.Required(args, "content");
                var name = Path.GetFileName(CliArgs.String(args, "name") ?? "configuration.json");
                if (json.Length > 4 * 1024 * 1024)
                {
                    throw new ArgumentException("A configuration file can be at most 4 MB.");
                }

                if (dryRun)
                {
                    ConfigurationBackup? bundle;
                    try
                    {
                        bundle = ConfigurationBackupService.Parse(json);
                    }
                    catch (InvalidDataException ex)
                    {
                        throw new ArgumentException(ex.Message);
                    }

                    var changes = new List<CliChange> { CliChange.Planned(name, "settings", "current", "replaced") };
                    if (bundle != null)
                    {
                        changes.Add(CliChange.Planned(name, "associations", null, $"replaced with {bundle.ProcessMonitorConfiguration!.Associations.Count}"));
                        changes.Add(CliChange.Planned(name, "rules", null, bundle.PersistentProcessRules == null ? "kept" : $"replaced with {bundle.PersistentProcessRules.Count}"));
                    }

                    return changes;
                }

                ConfigurationImportResult result;
                try
                {
                    result = await backup.ImportJsonAsync(json).ConfigureAwait(false);
                }
                catch (InvalidDataException ex)
                {
                    throw new ArgumentException(ex.Message);
                }

                var done = new List<CliChange> { new(name, "settings", "current", "replaced", CliChange.Applied) };
                if (result.IsBundle)
                {
                    done.Add(new(name, "associations", null, $"replaced with {result.Associations}", CliChange.Applied));
                    done.Add(new(name, "rules", null, result.Rules is { } n ? $"replaced with {n}" : "kept", CliChange.Applied));
                }

                return done;
            });

            dispatcher.RegisterWrite("settings.reset", async (_, dryRun, _) =>
            {
                if (dryRun)
                {
                    return new[] { CliChange.Planned("settings", "all", "current", "defaults") };
                }

                await settings.ResetToDefaultsAsync().ConfigureAwait(false);
                return new[] { new CliChange("settings", "all", "current", "defaults", CliChange.Applied) };
            });

            dispatcher.Register("update.check", CliAccess.Read, async (_, ct) =>
            {
                ThrowIfStore();
                var result = await updates.CheckForUpdatesAsync(new UpdateCheckRequest(UpdateCheckTrigger.Manual), ct).ConfigureAwait(false);
                return new UpdateCheckDto(
                    result.Status.ToString(),
                    result.CurrentVersion.ToString(),
                    result.Release?.Version.ToString(),
                    result.IsUpdateAvailable,
                    result.Release?.IsPrerelease ?? false,
                    result.Release?.ReleasePageUrl.ToString(),
                    result.Message);
            });

            // The installer closes ThreadPilot and restarts it: the reply goes out first, the install runs after.
            dispatcher.RegisterWrite("update.install", async (_, dryRun, ct) =>
            {
                ThrowIfStore();
                var check = await updates.CheckForUpdatesAsync(new UpdateCheckRequest(UpdateCheckTrigger.Manual), ct).ConfigureAwait(false);
                if (check.Status == UpdateCheckStatus.Failed)
                {
                    return new[] { new CliChange("ThreadPilot", "version", check.CurrentVersion.ToString(), null, CliChange.Failed, check.Message) };
                }

                if (!check.IsUpdateAvailable)
                {
                    return new[] { new CliChange("ThreadPilot", "version", check.CurrentVersion.ToString(), check.CurrentVersion.ToString(), CliChange.Unchanged, "Already up to date.") };
                }

                var latest = check.Release!.Version.ToString();
                if (dryRun)
                {
                    return new[] { CliChange.Planned("ThreadPilot", "version", check.CurrentVersion.ToString(), latest) };
                }

                var install = await updates.DownloadAndInstallAsync(check.Release, ct).ConfigureAwait(false);
                var started = install.Status == UpdateInstallStatus.Started;
                return new[] { new CliChange("ThreadPilot", "version", check.CurrentVersion.ToString(), started ? latest : null, started ? CliChange.Applied : CliChange.Failed, install.Message) };
            });
        }

        private static void ThrowIfStore()
        {
            if (StoreDistribution.IsStoreBuild)
            {
                throw new CliCommandException(CliErrorCodes.UpdatesManagedByStore, "Updates are handled by the Microsoft Store.");
            }
        }

        private static bool IsSimple(Type type) =>
            type == typeof(bool) || type == typeof(int) || type == typeof(double) || type == typeof(string) || type.IsEnum;

        private static string Show(object? value) => value switch
        {
            null => string.Empty,
            bool b => b ? "true" : "false",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };

        /// <summary>bool: true/false/on/off/yes/no; numbers in invariant culture; enums by name (any case), never by number.</summary>
        internal static object Convert(string text, Type type, string name)
        {
            if (type == typeof(string))
            {
                return text;
            }

            if (type == typeof(bool))
            {
                return text.ToLowerInvariant() switch
                {
                    "true" or "on" or "yes" or "1" => true,
                    "false" or "off" or "no" or "0" => false,
                    _ => throw new ArgumentException($"'{name}' takes true/false or on/off."),
                };
            }

            if (type == typeof(int))
            {
                return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : throw new ArgumentException($"'{name}' takes a whole number.");
            }

            if (type == typeof(double))
            {
                return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : throw new ArgumentException($"'{name}' takes a number (use . as the decimal separator).");
            }

            return Enum.TryParse(type, text.Replace("-", string.Empty, StringComparison.Ordinal), ignoreCase: true, out var e) && Enum.IsDefined(type, e!) && !int.TryParse(text, out _)
                ? e!
                : throw new ArgumentException($"'{name}' takes one of: {string.Join(", ", Enum.GetNames(type))}.");
        }
    }
}
