namespace ThreadPilot.Services;

using System.IO;
using System.Security.Cryptography;
using System.ServiceProcess;
using System.Text.Json;
using Microsoft.Win32;
using ThreadPilot.Services.Abstractions;

internal static class WindowsTweakHistory
{
    private static readonly SystemProcessRunner Runner = new();
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(25);
    private static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private const string PowerSchemes = @"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes";
    private const string BatterySuffix = "/battery";
    private const string SysMainPath = @"SYSTEM\CurrentControlSet\Services\SysMain";

    internal static RegistryKey Open(string section) =>
        Registry.LocalMachine.CreateSubKey($@"SOFTWARE\ThreadPilot\{section}\{RegistryTweakHistory.CurrentUserSid}");

    /// <summary>Records the Windows power mode replaced on a power source; going back to it forgets the record.</summary>
    internal static void RecordPowerMode(PowerSource source, Guid current, Guid desired)
    {
        using var history = Open("PowerMode");
        var id = source.ToString();
        var previous = Read<PowerModeChange>(history, id);
        var original = previous?.Written == current ? previous.Original : current;
        if (original == desired)
        {
            history.DeleteValue(id, throwOnMissingValue: false);
            return;
        }

        Store(history, id, new PowerModeChange(original, desired));
    }

    /// <summary>The mode a rule still has to put back on a power source; <see cref="RecordPowerMode"/> also covers the user's own choices.</summary>
    internal static PowerModeChange? ReadRulePowerMode(PowerSource source)
    {
        using var history = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\ThreadPilot\PowerModeRules\{RegistryTweakHistory.CurrentUserSid}");
        return history == null ? null : Read<PowerModeChange>(history, source.ToString());
    }

    internal static void StoreRulePowerMode(PowerSource source, PowerModeChange? change)
    {
        using var history = Open("PowerModeRules");
        if (change == null)
        {
            history.DeleteValue(source.ToString(), throwOnMissingValue: false);
        }
        else
        {
            Store(history, source.ToString(), change);
        }
    }

    internal static void RecordPowerSetting(PowerSettingId setting, uint current, uint desired)
    {
        if (current == desired)
        {
            return;
        }

        using var history = Open("PowerSettings");
        var id = PowerSettingName(setting);
        var previous = Read<PowerSettingChange>(history, id);
        var original = previous?.Written == current || previous?.PreviousWritten == current ? previous.Original : current;
        var entry = new PowerSettingChange(original, desired, original == current ? null : current);
        Store(history, id, entry);
    }

    internal static uint? ReadPowerSettingOriginal(PowerSettingId setting)
    {
        using var history = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\ThreadPilot\PowerSettings\{RegistryTweakHistory.CurrentUserSid}");
        return history == null ? null : Read<PowerSettingChange>(history, PowerSettingName(setting))?.Original;
    }

    internal static void ConfirmPowerSetting(PowerSettingId setting, uint written)
    {
        using var history = Open("PowerSettings");
        var id = PowerSettingName(setting);
        var change = Read<PowerSettingChange>(history, id);
        if (change?.Written == written && change.PreviousWritten.HasValue)
        {
            Store(history, id, change with { PreviousWritten = null });
        }
    }

    /// <summary>The name of a recorded setting. Plugged-in values keep the name of versions that wrote only those.</summary>
    internal static string PowerSettingName(PowerSettingId id) =>
        $"{id.Scheme:D}/{id.Subgroup:D}/{id.Setting:D}{(id.Source == PowerSource.OnBattery ? BatterySuffix : string.Empty)}";

    internal static PowerSettingId? ParsePowerSettingName(string name)
    {
        var onBattery = name.EndsWith(BatterySuffix, StringComparison.Ordinal);
        var parts = (onBattery ? name[..^BatterySuffix.Length] : name).Split('/');
        return parts.Length == 3 && Guid.TryParse(parts[0], out var scheme)
            && Guid.TryParse(parts[1], out var subgroup) && Guid.TryParse(parts[2], out var setting)
                ? new PowerSettingId(scheme, subgroup, setting, onBattery ? PowerSource.OnBattery : PowerSource.PluggedIn)
                : null;
    }

    /// <summary>Drops what was recorded about a plan that no longer exists: a new plan with the same GUID starts clean.</summary>
    internal static void ForgetPlan(string planGuid)
    {
        using (var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\ThreadPilot", writable: true))
        {
            if (root != null)
            {
                ForgetPlan(root, RegistryTweakHistory.CurrentUserSid, planGuid);
            }
        }
    }

    internal static void ForgetPlan(RegistryKey root, string userSid, string planGuid)
    {
        foreach (var section in new[] { "ImportedPlans", "PowerSettings" })
        {
            using (var history = root.OpenSubKey($@"{section}\{userSid}", writable: true))
            {
                if (history == null)
                {
                    continue;
                }

                foreach (var name in history.GetValueNames().Where(name =>
                    name.Equals(planGuid, StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith(planGuid + "/", StringComparison.OrdinalIgnoreCase)))
                {
                    history.DeleteValue(name, throwOnMissingValue: false);
                }

                if (history.ValueCount != 0 || history.SubKeyCount != 0)
                {
                    continue;
                }
            }

            root.DeleteSubKey($@"{section}\{userSid}", throwOnMissingSubKey: false);
            using var parent = root.OpenSubKey(section);
            if (parent is { SubKeyCount: 0, ValueCount: 0 })
            {
                root.DeleteSubKey(section, throwOnMissingSubKey: false);
            }
        }
    }

    internal static async Task<bool> ImportPlanAsync(string file, IProcessRunner runner)
    {
        var id = Guid.NewGuid().ToString("D");
        using var history = Open("ImportedPlans");
        Store(history, id, new ImportedPlan(null));
        string? fingerprint = null;
        try
        {
            var import = await PowerCfg(runner, "/import", file, id).ConfigureAwait(false);
            if (import.ExitCode != 0)
            {
                return false;
            }

            fingerprint = await FingerprintAsync(id, runner).ConfigureAwait(false);
            Store(history, id, new ImportedPlan(fingerprint));
            return true;
        }
        finally
        {
            // Without a fingerprint the uninstaller could never remove this plan.
            if (fingerprint == null)
            {
                if (PowerPlanExists(id))
                {
                    await PowerCfg(runner, "/delete", id).ConfigureAwait(false);
                }

                if (!PowerPlanExists(id))
                {
                    history.DeleteValue(id);
                }
            }
        }
    }

    /// <summary>
    /// Records a plan ThreadPilot created itself, so uninstall removes it like an imported one. The settings
    /// ThreadPilot wrote are recorded too: see <see cref="OwnFingerprint"/>.
    /// </summary>
    internal static async Task TrackPlanAsync(string id, IReadOnlyList<(Guid Setting, uint Value)> written, IProcessRunner runner)
    {
        var fingerprint = await FingerprintAsync(id, runner).ConfigureAwait(false);
        var values = written.ToDictionary(item => item.Setting, item => item.Value);
        using var history = Open("ImportedPlans");
        Store(history, id, new ImportedPlan(fingerprint, ReadOwnFingerprint(id, values.Keys, values), [.. values.Keys]));
    }

    /// <summary>
    /// Identifies a plan by what a user would change in it: its name, every setting outside the processor group and the
    /// processor settings ThreadPilot wrote. The other processor settings do not count, because platform drivers change them
    /// when the plan is used and leave other values behind (energy preference, heterogeneous policy, frequency limits and
    /// parking times on a Core Ultra 7 258V): with them, a plan that was used once would never be recognized again.
    /// </summary>
    /// <param name="plan">The registry key of the plan.</param>
    /// <param name="written">The processor settings ThreadPilot wrote.</param>
    /// <param name="values">
    /// When the plan is recorded: the values written, used in place of the ones read. A driver can replace them in the plan in
    /// use before they are read back, and puts them in again when the plan is left.
    /// </param>
    internal static string OwnFingerprint(RegistryKey plan, IReadOnlyCollection<Guid> written, IReadOnlyDictionary<Guid, uint>? values = null)
    {
        var text = new System.Text.StringBuilder().Append(plan.GetValue("FriendlyName", null, RegistryValueOptions.DoNotExpandEnvironmentNames)).Append('\n');
        Add(plan, string.Empty, inProcessorGroup: false);
        return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text.ToString())));

        void Add(RegistryKey parent, string path, bool inProcessorGroup)
        {
            foreach (var name in parent.GetSubKeyNames().Order(StringComparer.OrdinalIgnoreCase))
            {
                var isGuid = Guid.TryParse(name, out var setting);
                if (inProcessorGroup && !(isGuid && written.Contains(setting)))
                {
                    continue;
                }

                using var key = parent.OpenSubKey(name);
                if (key == null)
                {
                    continue;
                }

                var keyPath = $"{path}/{name.ToLowerInvariant()}";
                object? recorded = isGuid && values != null && values.TryGetValue(setting, out var own) ? own : null;
                if ((recorded ?? key.GetValue("ACSettingIndex")) is { } pluggedIn)
                {
                    text.Append(keyPath).Append(" AC ").Append(pluggedIn).Append('\n');
                }

                if ((recorded ?? key.GetValue("DCSettingIndex")) is { } onBattery)
                {
                    text.Append(keyPath).Append(" DC ").Append(onBattery).Append('\n');
                }

                Add(key, keyPath, isGuid && setting == AntiStutterPreset.ProcessorSubgroup);
            }
        }
    }

    /// <summary>
    /// Deletes a plan ThreadPilot added and answers true, or answers false when it was changed. A plan in use can also differ
    /// because a driver keeps rewriting it, so it is compared again once Balanced is active, and used again if it stays.
    /// </summary>
    internal static bool RemovePlanIfUnchanged(Func<bool> isUnchanged, bool isActive, Action useBalanced, Action useAgain, Action delete, TimeSpan settleTime)
    {
        var unchanged = isUnchanged();
        if (!unchanged && !isActive)
        {
            return false;
        }

        if (isActive)
        {
            useBalanced();
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (!unchanged && !(unchanged = isUnchanged()) && waited.Elapsed < settleTime)
            {
                Thread.Sleep(250);
            }

            if (!unchanged)
            {
                useAgain();
                return false;
            }
        }

        delete();
        return true;
    }

    internal static async Task SetSysMainAsync(bool enabled)
    {
        var current = ReadSysMain();
        var desired = new SysMainState(enabled ? ServiceStartMode.Automatic : ServiceStartMode.Disabled, false, enabled);
        if (current == desired)
        {
            return;
        }

        using var history = Open("ServiceSettings");
        var previous = Read<SysMainChange>(history, "SysMain");
        var original = previous?.Written == current || previous?.PreviousWritten == current ? previous.Original : current;
        Store(history, "SysMain", new SysMainChange(original, desired, current));
        await WriteSysMainAsync(desired).ConfigureAwait(false);
        Store(history, "SysMain", new SysMainChange(original, desired, null));
    }

    internal static void Restore(List<string> residuals, List<string> failures)
    {
        RestoreSection("PowerSettings", (history, id) =>
        {
            var setting = ParsePowerSettingName(id) ?? throw new InvalidDataException("Invalid recorded power setting.");
            if (!PowerPlanExists(setting.Scheme.ToString("D")))
            {
                return true;
            }

            var entry = Read<PowerSettingChange>(history, id) ?? throw new InvalidDataException(id);
            return SystemTweaksService.RestorePowerSetting(WindowsPowerSettings.Instance, setting, entry.Original, entry.Written, entry.PreviousWritten);
        });
        RestoreSection("PowerMode", (history, id) =>
        {
            var entry = Read<PowerModeChange>(history, id) ?? throw new InvalidDataException(id);
            var modes = new PowerModeService(Microsoft.Extensions.Logging.Abstractions.NullLogger<PowerModeService>.Instance);
            if (modes.ReadSource().ToString() != id)
            {
                throw new InvalidOperationException("The power mode of the other power source can be restored only while the PC runs on it");
            }

            var current = modes.ReadMode(modes.ReadSource());
            if (current == entry.Original)
            {
                return true;
            }

            if (current != entry.Written)
            {
                return false;
            }

            var result = modes.WriteMode(entry.Original);
            return result == 0 ? true : throw new InvalidOperationException($"Windows refused the power mode (error {result})");
        });
        RestoreSection("PowerModeRules", (_, _) => false);
        RestoreSection("ServiceSettings", (history, id) =>
        {
            if (id != "SysMain")
            {
                throw new InvalidDataException("Unrecognized service in recovery history.");
            }

            var entry = Read<SysMainChange>(history, id) ?? throw new InvalidDataException(id);
            var current = ReadSysMain();
            if (current == entry.Original)
            {
                return true;
            }

            if (current != entry.Written && current != entry.PreviousWritten)
            {
                if (entry.PreviousWritten.HasValue)
                {
                    throw new InvalidOperationException("SysMain has an unverified startup or running state after an incomplete write.");
                }

                return false;
            }

            WriteSysMainAsync(entry.Original).GetAwaiter().GetResult();
            return true;
        });
        // Null keeps the record: a device that is not connected can still be restored later.
        RestoreSection(DevicePowerSavingService.HistorySection,
            (_, id) => DevicePowerSavingService.RestoreDevice(id) ? true : null);
        RestoreSection("ImportedPlans", (history, id) =>
        {
            if (!Guid.TryParseExact(id, "D", out var scheme))
            {
                throw new InvalidDataException("Invalid recorded power plan identifier.");
            }

            if (!PowerPlanExists(id))
            {
                return true;
            }

            var entry = Read<ImportedPlan>(history, id) ?? throw new InvalidDataException(id);
            if (entry.Fingerprint == null)
            {
                throw new InvalidDataException("The imported plan fingerprint is missing.");
            }

            if (!WindowsPowerSettings.Instance.TryGetActivePlan(out var active, out var error))
            {
                throw new InvalidOperationException(error);
            }

            return RemovePlanIfUnchanged(
                () => FingerprintAsync(id, Runner).GetAwaiter().GetResult() == entry.Fingerprint
                    || (entry is { OwnFingerprint: not null, Written: not null } && ReadOwnFingerprint(id, entry.Written) == entry.OwnFingerprint),
                active == scheme,
                () => Activate(Balanced),
                () => Activate(scheme),
                () =>
                {
                    if (PowerCfg(Runner, "/delete", id).GetAwaiter().GetResult().ExitCode != 0 || PowerPlanExists(id))
                    {
                        throw new InvalidOperationException("Windows did not remove the imported power plan.");
                    }
                },
                TimeSpan.FromSeconds(5));
        });

        static void Activate(Guid plan)
        {
            var id = plan.ToString("D");
            if (!PowerPlanExists(id)
                || PowerCfg(Runner, "/setactive", id).GetAwaiter().GetResult().ExitCode != 0
                || !WindowsPowerSettings.Instance.TryGetActivePlan(out var active, out _) || active != plan)
            {
                throw new InvalidOperationException(plan == Balanced
                    ? "Could not activate the Balanced plan before removal."
                    : "Could not activate the changed power plan again.");
            }
        }

        void RestoreSection(string section, Func<RegistryKey, string, bool?> restore)
        {
            var path = $@"SOFTWARE\ThreadPilot\{section}\{RegistryTweakHistory.CurrentUserSid}";
            using (var history = Registry.LocalMachine.OpenSubKey(path, writable: true))
            {
                if (history == null)
                {
                    return;
                }

                RestoreEntries(history, restore, residuals, failures);

                if (history.ValueCount != 0)
                {
                    return;
                }
            }

            Registry.LocalMachine.DeleteSubKey(path, throwOnMissingSubKey: false);
            var sectionPath = $@"SOFTWARE\ThreadPilot\{section}";
            using var parent = Registry.LocalMachine.OpenSubKey(sectionPath);
            if (parent is { SubKeyCount: 0, ValueCount: 0 })
            {
                Registry.LocalMachine.DeleteSubKey(sectionPath, throwOnMissingSubKey: false);
            }
        }
    }

    /// <summary>
    /// Restores each recorded value. True: restored, entry deleted. False: a later change was preserved, entry deleted.
    /// Null: the device is not connected, entry kept.
    /// </summary>
    internal static void RestoreEntries(
        RegistryKey history, Func<RegistryKey, string, bool?> restore, List<string> residuals, List<string> failures)
    {
        foreach (var id in history.GetValueNames())
        {
            try
            {
                var restored = restore(history, id);
                if (restored == null)
                {
                    residuals.Add($"{id}: the device is not connected, so it was not restored. Recovery entry retained.");
                    continue;
                }

                if (restored == false)
                {
                    residuals.Add($"{id}: a later change was preserved.");
                }

                history.DeleteValue(id);
            }
            catch (Exception ex)
            {
                failures.Add($"{id}: restore failed ({ex.Message}). Recovery entry retained.");
            }
        }
    }

    private static SysMainState ReadSysMain()
    {
        using var controller = new ServiceController("SysMain");
        if (controller.Status is not (ServiceControllerStatus.Stopped or ServiceControllerStatus.Running)
            || controller.StartType is not (ServiceStartMode.Automatic or ServiceStartMode.Manual or ServiceStartMode.Disabled))
        {
            throw new InvalidOperationException("SysMain is in a state that cannot be safely restored.");
        }

        using var key = Registry.LocalMachine.OpenSubKey(SysMainPath);
        return new(controller.StartType, controller.StartType == ServiceStartMode.Automatic && Equals(key?.GetValue("DelayedAutoStart"), 1),
            controller.Status == ServiceControllerStatus.Running);
    }

    private static async Task WriteSysMainAsync(SysMainState state)
    {
        var start = state.Start switch
        {
            ServiceStartMode.Automatic => state.Delayed ? "delayed-auto" : "auto",
            ServiceStartMode.Manual => "demand",
            ServiceStartMode.Disabled => "disabled",
            _ => throw new InvalidOperationException(),
        };
        using var controller = new ServiceController("SysMain");
        // A disabled service can be running if its startup type was changed after it started.
        if (state.Start == ServiceStartMode.Disabled && state.Running && controller.Status != ServiceControllerStatus.Running)
        {
            await Configure("demand").ConfigureAwait(false);
            controller.Start();
            controller.WaitForStatus(ServiceControllerStatus.Running, CommandTimeout);
        }

        await Configure(start).ConfigureAwait(false);
        controller.Refresh();
        if (state.Running && controller.Status == ServiceControllerStatus.Stopped)
        {
            controller.Start();
            controller.WaitForStatus(ServiceControllerStatus.Running, CommandTimeout);
        }
        else if (!state.Running && controller.Status == ServiceControllerStatus.Running)
        {
            controller.Stop();
            controller.WaitForStatus(ServiceControllerStatus.Stopped, CommandTimeout);
        }

        if (ReadSysMain() != state)
        {
            throw new InvalidOperationException("SysMain startup configuration or running status could not be verified.");
        }

        static async Task Configure(string start)
        {
            var result = await Runner.RunAsync(Path.Combine(Environment.SystemDirectory, "sc.exe"),
                ["config", "SysMain", "start=", start], CommandTimeout).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException("Windows did not change the SysMain startup configuration.");
            }
        }
    }

    private static bool PowerPlanExists(string id)
    {
        using var key = Registry.LocalMachine.OpenSubKey(PowerSchemes + "\\" + id);
        return key != null;
    }

    private static string ReadOwnFingerprint(string id, IReadOnlyCollection<Guid> written, IReadOnlyDictionary<Guid, uint>? values = null)
    {
        using var plan = Registry.LocalMachine.OpenSubKey(PowerSchemes + "\\" + id)
            ?? throw new InvalidOperationException("Windows could not read back the power plan.");
        return OwnFingerprint(plan, written, values);
    }

    private static async Task<string> FingerprintAsync(string id, IProcessRunner runner)
    {
        var result = await PowerCfg(runner, "/qh", id).ConfigureAwait(false);
        if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            throw new InvalidOperationException("Windows could not read back the imported power plan.");
        }

        return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(result.StandardOutput)));
    }

    private static Task<ProcessRunResult> PowerCfg(IProcessRunner runner, params string[] arguments) =>
        runner.RunAsync(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), arguments, CommandTimeout);

    private static T? Read<T>(RegistryKey key, string name) where T : class =>
        key.GetValue(name) is string json ? JsonSerializer.Deserialize<T>(json) : null;

    private static void Store<T>(RegistryKey key, string name, T entry)
    {
        key.SetValue(name, JsonSerializer.Serialize(entry));
        key.Flush();
    }

    private sealed record PowerSettingChange(uint Original, uint Written, uint? PreviousWritten);

    private sealed record ImportedPlan(string? Fingerprint, string? OwnFingerprint = null, IReadOnlyList<Guid>? Written = null);

    private sealed record SysMainChange(SysMainState Original, SysMainState Written, SysMainState? PreviousWritten);

    private readonly record struct SysMainState(ServiceStartMode Start, bool Delayed, bool Running);
}
