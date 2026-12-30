namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.ComponentModel;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Management;
    using System.Runtime.InteropServices;
    using System.Security;
    using System.ServiceProcess;
    using System.Text.Json;
    using System.Text.RegularExpressions;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using Microsoft.Win32;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;

    public class SystemTweaksService : ISystemTweaksService
    {
        private static readonly string ScExecutablePath = Path.Combine(Environment.SystemDirectory, "sc.exe");
        private static readonly TimeSpan ExternalCommandTimeout = TimeSpan.FromSeconds(20);
        private static readonly Guid ProcessorSettingsSubgroupGuid = new("54533251-82be-4824-96c1-47b60b740d00");
        private static readonly Guid CoreParkingSettingGuid = new("0cc5b647-c1df-4637-891a-dec35c318583");
        private static readonly Guid ProcessorIdleDisableSettingGuid = new("5d76a2ca-e8c0-402f-a133-2158492d58ad");
        private static readonly Guid UsbSettingsSubgroupGuid = new("2a737441-1930-4402-8d77-b2bebba308a3");
        private static readonly Guid UsbSelectiveSuspendSettingGuid = new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");
        private static readonly string[] EthernetPowerSavingValueNames = ["*EEE", "AdvancedEEE", "EnableGreenEthernet", "PowerSavingMode"];
        private static readonly string[] InterruptModerationValueNames = ["*InterruptModeration"];
        private const string NetworkAdapterClassPath = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";
        private const string MsiPropertiesSuffix = @"Device Parameters\Interrupt Management\MessageSignaledInterruptProperties";
        private const string GamesSchedulingKeyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games";
        private const string SchedulingCategoryValueName = "Scheduling Category";
        private const string DirectXUserGpuPreferencesPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
        private const string DirectXGlobalSettingsName = "DirectXUserGlobalSettings";
        private const string SwapEffectUpgradeKey = "SwapEffectUpgradeEnable";
        private const string GraphicsDriversKeyPath = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
        private const string HwSchModeValueName = "HwSchMode";
        internal const string HagsRestartPendingStatus = "Restart required";
        internal const string HighSchedulingCategoryEnabledValue = "High";
        private const string HighSchedulingCategoryDisabledValue = "Medium";
        private readonly ILogger<SystemTweaksService> logger;
        private readonly IElevationService elevationService;
        private readonly IGameModeService gameModeService;

        public event EventHandler<TweakStatusChangedEventArgs>? TweakStatusChanged;

        public SystemTweaksService(
            ILogger<SystemTweaksService> logger,
            IElevationService elevationService,
            IGameModeService gameModeService)
        {
            this.logger = logger;
            this.elevationService = elevationService;
            this.gameModeService = gameModeService;
        }

        public async Task<TweakStatus> GetGameModeStatusAsync() => new()
        {
            IsEnabled = await this.gameModeService.IsGameModeEnabledAsync(),
            IsAvailable = true,
        };

        public async Task<bool> SetGameModeAsync(bool enabled)
        {
            var success = await this.gameModeService.SetGameModeAsync(enabled);
            if (success)
            {
                this.RaiseStatusChanged(nameof(SystemTweak.GameMode), await this.GetGameModeStatusAsync());
            }

            return success;
        }

        public Task<TweakStatus> GetUsbSelectiveSuspendStatusAsync()
        {
            var available = TryReadAcPowerSetting(
                UsbSettingsSubgroupGuid,
                UsbSelectiveSuspendSettingGuid,
                out var value,
                out var error);
            return Task.FromResult(new TweakStatus
            {
                IsEnabled = value != 0,
                IsAvailable = available,
                ErrorMessage = error,
            });
        }

        public async Task<bool> SetUsbSelectiveSuspendAsync(bool enabled)
        {
            string? error = UiText.Text("Msg_SystemTweaks_AdministratorPrivilegesAreRequired", "Administrator privileges are required.");
            if (!this.elevationService.IsRunningAsAdministrator() ||
                !TryWriteAcPowerSetting(
                    UsbSettingsSubgroupGuid,
                    UsbSelectiveSuspendSettingGuid,
                    enabled ? 1u : 0u,
                    out error))
            {
                this.logger.LogWarning("Could not update USB selective suspend: {Error}", error);
                return false;
            }

            var status = await this.GetUsbSelectiveSuspendStatusAsync();
            this.RaiseStatusChanged(nameof(SystemTweak.UsbSelectiveSuspend), status);
            return status.IsAvailable && status.IsEnabled == enabled;
        }

        public Task<TweakStatus> GetPointerPrecisionStatusAsync()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Mouse");
                var mouseSpeed = key?.GetValue("MouseSpeed")?.ToString();
                if (int.TryParse(mouseSpeed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var speed))
                {
                    return Task.FromResult(new TweakStatus { IsEnabled = speed != 0, IsAvailable = true });
                }

                var values = new int[3];
                var available = NativeMethods.SystemParametersInfo(NativeMethods.SpiGetMouse, 0, values, 0);
                return Task.FromResult(new TweakStatus
                {
                    IsEnabled = available && values[2] != 0,
                    IsAvailable = available,
                    ErrorMessage = available ? null : new Win32Exception(Marshal.GetLastWin32Error()).Message,
                });
            }
            catch (Exception ex)
            {
                return Task.FromResult(new TweakStatus { IsAvailable = false, ErrorMessage = ex.Message });
            }
        }

        public async Task<bool> SetPointerPrecisionAsync(bool enabled)
        {
            var values = new int[3];
            if (!NativeMethods.SystemParametersInfo(NativeMethods.SpiGetMouse, 0, values, 0))
            {
                return false;
            }

            values = GetPointerPrecisionValues(enabled, values);
            try
            {
                const string path = @"Control Panel\Mouse";
                RegistryTweakHistory.Write(Registry.CurrentUser, path, "MouseThreshold1", values[0].ToString(CultureInfo.InvariantCulture), RegistryValueKind.String);
                RegistryTweakHistory.Write(Registry.CurrentUser, path, "MouseThreshold2", values[1].ToString(CultureInfo.InvariantCulture), RegistryValueKind.String);
                RegistryTweakHistory.Write(Registry.CurrentUser, path, "MouseSpeed", values[2].ToString(CultureInfo.InvariantCulture), RegistryValueKind.String);
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Could not persist pointer precision settings.");
                return false;
            }

            if (!NativeMethods.SystemParametersInfo(NativeMethods.SpiSetMouse, 0, values, NativeMethods.SpifSendChange))
            {
                this.logger.LogWarning("Windows did not apply pointer precision immediately: {Error}", new Win32Exception(Marshal.GetLastWin32Error()).Message);
                return false;
            }

            var status = await this.GetPointerPrecisionStatusAsync();
            this.RaiseStatusChanged(nameof(SystemTweak.PointerPrecision), status);
            return status.IsAvailable && status.IsEnabled == enabled;
        }

        // Sticky, Toggle and Filter keys: get/set action, structure size in bytes, registry key.
        private static readonly (uint Get, uint Set, int Size, string Path)[] AccessibilityFeatures =
        [
            (0x003A, 0x003B, 8, @"Control Panel\Accessibility\StickyKeys"),
            (0x0034, 0x0035, 8, @"Control Panel\Accessibility\ToggleKeys"),
            (0x0032, 0x0033, 24, @"Control Panel\Accessibility\Keyboard Response"),
        ];

        // In every one of the three structures: the feature is on, its hotkey works, the hotkey asks first.
        private const int AccessibilityFeatureOn = 0x1;
        private const int AccessibilityHotkeyActive = 0x4;
        private const int AccessibilityHotkeyFlags = AccessibilityHotkeyActive | 0x8;

        public Task<TweakStatus> GetAccessibilityShortcutsStatusAsync()
        {
            var enabled = false;
            foreach (var feature in AccessibilityFeatures)
            {
                if (!TryReadAccessibility(feature, out var values))
                {
                    return Task.FromResult(new TweakStatus
                    {
                        IsAvailable = false,
                        ErrorMessage = new Win32Exception(Marshal.GetLastWin32Error()).Message,
                    });
                }

                enabled |= (values[1] & (AccessibilityFeatureOn | AccessibilityHotkeyActive)) == AccessibilityHotkeyActive;
            }

            return Task.FromResult(new TweakStatus { IsEnabled = enabled, IsAvailable = true });
        }

        public async Task<bool> SetAccessibilityShortcutsAsync(bool enabled)
        {
            try
            {
                // Read the recorded originals before writing anything: a write changes what counts as tracked.
                var originals = AccessibilityFeatures
                    .Select(feature => int.TryParse(
                        RegistryTweakHistory.GetTrackedOriginal(Registry.CurrentUser, feature.Path, "Flags")?.Text,
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var flags) ? flags : (int?)null)
                    .ToArray();

                // Recorded values that already blocked every popup give nothing to go back to.
                var recordedAllowedPopups = originals.Any(original => (original & AccessibilityHotkeyActive) == AccessibilityHotkeyActive);

                for (var index = 0; index < AccessibilityFeatures.Length; index++)
                {
                    var feature = AccessibilityFeatures[index];
                    if (!TryReadAccessibility(feature, out var values))
                    {
                        return false;
                    }

                    var flags = GetAccessibilityFlags(enabled, values[1], originals[index], recordedAllowedPopups);
                    if (flags == values[1])
                    {
                        continue;
                    }

                    values[1] = flags;
                    RegistryTweakHistory.Write(Registry.CurrentUser, feature.Path, "Flags", flags.ToString(CultureInfo.InvariantCulture), RegistryValueKind.String);
                    if (!NativeMethods.SystemParametersInfo(feature.Set, (uint)feature.Size, values, NativeMethods.SpifSendChange))
                    {
                        this.logger.LogWarning("Windows did not apply {Key} immediately: {Error}", feature.Path, new Win32Exception(Marshal.GetLastWin32Error()).Message);
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Could not change the accessibility shortcuts.");
                return false;
            }

            var status = await this.GetAccessibilityShortcutsStatusAsync();
            this.RaiseStatusChanged(nameof(SystemTweak.AccessibilityShortcuts), status);
            return status.IsAvailable && status.IsEnabled == enabled;
        }

        /// <summary>
        /// The flags to set for one feature. Blocking clears the hotkey bits; allowing puts back the recorded ones,
        /// or Windows' defaults when nothing recorded ever allowed a popup. A feature that is on is never changed.
        /// </summary>
        internal static int GetAccessibilityFlags(bool enabled, int current, int? original, bool recordedAllowedPopups)
        {
            if ((current & AccessibilityFeatureOn) != 0)
            {
                return current;
            }

            if (!enabled)
            {
                return current & ~AccessibilityHotkeyFlags;
            }

            var restored = recordedAllowedPopups ? original ?? current : AccessibilityHotkeyFlags;
            return (current & ~AccessibilityHotkeyFlags) | (restored & AccessibilityHotkeyFlags);
        }

        private static bool TryReadAccessibility((uint Get, uint Set, int Size, string Path) feature, out int[] values)
        {
            values = new int[feature.Size / sizeof(int)];
            values[0] = feature.Size;
            return NativeMethods.SystemParametersInfo(feature.Get, (uint)feature.Size, values, 0);
        }

        internal static int[] GetPointerPrecisionValues(bool enabled, IReadOnlyList<int> current)
        {
            if (current.Count < 3)
            {
                throw new ArgumentException("Three mouse parameters are required.", nameof(current));
            }

            if (!enabled)
            {
                // Windows may normalize acceleration back to enabled when non-zero
                // thresholds are submitted with acceleration disabled.
                return [0, 0, 0];
            }

            return
            [
                current[0] > 0 ? current[0] : 6,
                current[1] > 0 ? current[1] : 10,
                current[2] > 0 ? current[2] : 1,
            ];
        }

        public Task<TweakStatus> GetEthernetPowerSavingStatusAsync() =>
            Task.FromResult(GetRegistryTargetsStatus(FindEthernetTargets(EthernetPowerSavingValueNames), enabledValue: 0));

        public Task<bool> SetEthernetPowerSavingAsync(bool enabled) =>
            this.SetRegistryTargetsAsync(
                SystemTweak.EthernetPowerSaving,
                FindEthernetTargets(EthernetPowerSavingValueNames),
                enabled,
                enabledValue: 0,
                disabledValue: 1);

        public Task<TweakStatus> GetInterruptModerationStatusAsync() =>
            Task.FromResult(GetRegistryTargetsStatus(FindEthernetTargets(InterruptModerationValueNames), enabledValue: 0));

        public Task<bool> SetInterruptModerationAsync(bool enabled) =>
            this.SetRegistryTargetsAsync(
                SystemTweak.InterruptModeration,
                FindEthernetTargets(InterruptModerationValueNames),
                enabled,
                enabledValue: 0,
                disabledValue: 1);

        public Task<TweakStatus> GetGpuMsiModeStatusAsync() =>
            Task.FromResult(GetGpuMsiStatus(FindGpuMsiTargets()));

        public Task<bool> SetGpuMsiModeAsync(bool enabled) =>
            this.SetRegistryTargetsAsync(
                SystemTweak.GpuMsiMode,
                SelectGpuMsiTargets(FindGpuMsiTargets(), enabled),
                enabled,
                enabledValue: 1,
                disabledValue: 0,
                restoreOriginalWhenDisabled: false);

        public Task<TweakStatus> GetMemoryIntegrityStatusAsync()
        {
            // CI\State is only populated on some builds. DeviceGuard\Scenarios is where the
            // running HVCI state actually lives on current Windows, so read that first and keep
            // CI\State as the fallback - checking only the latter reported "not exposed" on
            // machines where Memory Integrity is plainly on.
            var value =
                ReadRegistryIntValueOrNull(@"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled")
                ?? ReadRegistryIntValueOrNull(@"SYSTEM\CurrentControlSet\Control\CI\State", "HVCIEnabled");

            return Task.FromResult(new TweakStatus
            {
                IsEnabled = value == 1,
                IsAvailable = value.HasValue,
                ErrorMessage = value.HasValue ? null : UiText.Text("Msg_SystemTweaks_MemoryIntegrityStateIsNot", "Memory Integrity state is not exposed by Windows."),
            });
        }

        private static int? ReadRegistryIntValueOrNull(string path, string valueName)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(path);
                return key == null ? null : ReadRegistryIntValue(key, valueName);
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
            {
                return null;
            }
        }

        public bool IsHagsSupported() => GameDiagnosticReport.IsHagsSupported();

        public Task<TweakStatus> GetHagsStatusAsync()
        {
            try
            {
                return Task.FromResult(DescribeHags(ReadRegistryIntValueOrNull(GraphicsDriversKeyPath, HwSchModeValueName),
                    GameDiagnosticReport.IsHagsRunning()));
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error getting HAGS status");
                return Task.FromResult(new TweakStatus { IsAvailable = false, ErrorMessage = ex.Message });
            }
        }

        // HwSchMode is what Windows Settings writes (2 on, 1 off); the drivers read it only at boot,
        // so a preference that differs from what runs now waits for a restart.
        internal static TweakStatus DescribeHags(int? preference, bool? running)
        {
            if (running == null)
            {
                return new TweakStatus { IsAvailable = false, ErrorMessage = UiText.Text("Msg_SystemTweaks_NoDisplayAdapterReportsHags", "No display adapter reports HAGS support.") };
            }

            bool? preferred = preference switch { 2 => true, 1 => false, _ => null };
            var enabled = preferred ?? running.Value;
            return new TweakStatus
            {
                IsAvailable = true,
                IsEnabled = enabled,
                StatusText = enabled != running.Value ? HagsRestartPendingStatus : null,
            };
        }

        public async Task<bool> SetHagsAsync(bool enabled)
        {
            if (!this.elevationService.IsRunningAsAdministrator() || !this.IsHagsSupported())
            {
                this.logger.LogWarning("HAGS not changed: administrator rights and a supporting adapter are required");
                return false;
            }

            try
            {
                RegistryTweakHistory.Write(Registry.LocalMachine, GraphicsDriversKeyPath, HwSchModeValueName,
                    enabled ? 2 : 1, RegistryValueKind.DWord);
                var status = await this.GetHagsStatusAsync();
                this.RaiseStatusChanged(nameof(SystemTweak.Hags), status);
                return status.IsAvailable && status.IsEnabled == enabled;
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error setting HAGS to {Enabled}", enabled);
                return false;
            }
        }

        public Task<TweakStatus> GetBackgroundRecordingStatusAsync()
        {
            try
            {
                using var policy = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\GameDVR");
                var restriction = policy?.GetValue("AllowGameDVR");
                if (restriction is 0 || !WindowsSessionUser.IsCurrent())
                    return Task.FromResult(new TweakStatus { IsAvailable = true, StatusText = restriction is 0
                        ? UiText.Text("Msg_SystemTweaks_DisabledByWindowsPolicy", "Disabled by Windows policy") : UiText.Text("Msg_SystemTweaks_UnknownDifferentOrUnavailableSession", "Unknown (different or unavailable session user)") });

                using var settings = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\GameDVR");
                using var store = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore");
                return Task.FromResult(new TweakStatus
                {
                    IsAvailable = true,
                    StatusText = DescribeRecording(restriction, settings?.GetValue("AppCaptureEnabled"),
                        store?.GetValue("GameDVR_Enabled"), settings?.GetValue("HistoricalCaptureEnabled")),
                });
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or System.Security.Principal.IdentityNotMappedException)
            {
                return Task.FromResult(new TweakStatus { IsAvailable = true, StatusText = "Unknown (check Windows Captures)" });
            }
        }

        internal static string DescribeRecording(object? policy, object? capture, object? gameDvr, object? history)
        {
            if (policy is 0) return UiText.Text("Msg_SystemTweaks_DisabledByWindowsPolicy", "Disabled by Windows policy");
            if (policy is not (null or 1)) return "Unknown Windows policy";
            if (capture is 0 || gameDvr is 0 || history is 0) return "Disabled";
            return capture is 1 && gameDvr is 1 && history is 1 ? "Enabled" : "Unknown (check Windows Captures)";
        }

        public Task<bool> OpenSettingsAsync(SystemTweak tweak)
        {
            var uri = tweak switch
            {
                SystemTweak.MemoryIntegrity => "windowsdefender://coreisolation",
                SystemTweak.BackgroundRecording => "ms-settings:gaming-gamedvr",
                SystemTweak.Hags or SystemTweak.WindowedOptimizations => "ms-settings:display-advancedgraphics-default",
                _ => null,
            };

            if (uri == null)
            {
                return Task.FromResult(false);
            }

            try
            {
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
                return Task.FromResult(true);
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Could not open Windows settings for {Tweak}", tweak);
                return Task.FromResult(false);
            }
        }

        public Task<TweakStatus> GetCoreParkingStatusAsync()
        {
            try
            {
                if (!TryReadCoreParking(out var acValue, out var error))
                {
                    return Task.FromResult(new TweakStatus { IsAvailable = false, ErrorMessage = error });
                }

                // ON = disable parking (keep all cores unparked, typically 100)
                return Task.FromResult(new TweakStatus
                {
                    IsEnabled = acValue >= 100,
                    IsAvailable = true,
                });
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error getting Core Parking status");
                return Task.FromResult(new TweakStatus { IsAvailable = false, ErrorMessage = ex.Message });
            }
        }

        public async Task<bool> SetCoreParkingAsync(bool enabled)
        {
            try
            {
                if (!this.elevationService.IsRunningAsAdministrator())
                {
                    this.logger.LogWarning("Administrator privileges required to modify Core Parking");
                    return false;
                }

                if (!TryWriteCoreParking(enabled, out var error))
                {
                    this.logger.LogError("Failed setting Core Parking AC value: {Error}", error);
                    return false;
                }

                var status = await this.GetCoreParkingStatusAsync();
                this.TweakStatusChanged?.Invoke(this, new TweakStatusChangedEventArgs("CoreParking", status));

                var persisted = status.IsAvailable && status.IsEnabled == enabled;
                this.logger.LogInformation("Core Parking {Status}; persisted={Persisted}", enabled ? "enabled" : "disabled", persisted);
                return persisted;
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error setting Core Parking to {Enabled}", enabled);
                return false;
            }
        }

        public Task<TweakStatus> GetCStatesStatusAsync()
        {
            try
            {
                if (!TryReadAcPowerSetting(ProcessorIdleDisableSettingGuid, out var acValue, out var error))
                {
                    return Task.FromResult(new TweakStatus { IsAvailable = false, ErrorMessage = error });
                }

                // ON = enable C-States (IDLEDISABLE=0), OFF = disable C-States (IDLEDISABLE=1)
                return Task.FromResult(new TweakStatus
                {
                    IsEnabled = acValue == 0,
                    IsAvailable = true,
                });
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error getting C-States status");
                return Task.FromResult(new TweakStatus { IsAvailable = false, ErrorMessage = ex.Message });
            }
        }

        public async Task<bool> SetCStatesAsync(bool enabled)
        {
            try
            {
                if (!this.elevationService.IsRunningAsAdministrator())
                {
                    this.logger.LogWarning("Administrator privileges required to modify C-States");
                    return false;
                }

                var value = enabled ? 0u : 1u;
                if (!TryWriteAcPowerSetting(ProcessorIdleDisableSettingGuid, value, out var error))
                {
                    this.logger.LogError("Failed setting C-States AC value: {Error}", error);
                    return false;
                }

                var status = await this.GetCStatesStatusAsync();
                this.TweakStatusChanged?.Invoke(this, new TweakStatusChangedEventArgs("CStates", status));

                var persisted = status.IsAvailable && status.IsEnabled == enabled;
                this.logger.LogInformation("C-States {Status}; persisted={Persisted}", enabled ? "enabled" : "disabled", persisted);
                return persisted;
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error setting C-States to {Enabled}", enabled);
                return false;
            }
        }

        public Task<TweakStatus> GetSysMainStatusAsync()
        {
            try
            {
                using var serviceController = new ServiceController("SysMain");
                serviceController.Refresh();
                var isEnabled = serviceController.StartType != ServiceStartMode.Disabled;
                var isAvailable = true;

                return Task.FromResult(new TweakStatus
                {
                    IsEnabled = isEnabled,
                    IsAvailable = isAvailable,
                });
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error getting SysMain status");
                return Task.FromResult(new TweakStatus { IsAvailable = false, ErrorMessage = ex.Message });
            }
        }

        public async Task<bool> SetSysMainAsync(bool enabled)
        {
            try
            {
                if (!this.elevationService.IsRunningAsAdministrator())
                {
                    this.logger.LogWarning("Administrator privileges required to modify SysMain service");
                    return false;
                }

                await WindowsTweakHistory.SetSysMainAsync(enabled);
                var status = await this.GetSysMainStatusAsync();
                this.TweakStatusChanged?.Invoke(this, new TweakStatusChangedEventArgs("SysMain", status));

                var persisted = status.IsAvailable && status.IsEnabled == enabled;
                this.logger.LogInformation("SysMain service {Status}; persisted={Persisted}", enabled ? "started" : "stopped", persisted);
                return persisted;
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error setting SysMain service to {Enabled}", enabled);
                return false;
            }
        }

        public Task<TweakStatus> GetPrefetchStatusAsync()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters");
                if (key == null)
                {
                    return Task.FromResult(new TweakStatus { IsAvailable = false, ErrorMessage = UiText.Text("Msg_SystemTweaks_PrefetchRegistryKeyNotFound", "Prefetch registry key not found") });
                }

                var enablePrefetcher = ReadRegistryIntValue(key, "EnablePrefetcher");
                if (enablePrefetcher is < 0 or > 3 || !enablePrefetcher.HasValue)
                {
                    return Task.FromResult(new TweakStatus { IsAvailable = false, ErrorMessage = UiText.Text("Msg_SystemTweaks_PrefetchRegistryValueIsMissing", "Prefetch registry value is missing or invalid") });
                }

                return Task.FromResult(new TweakStatus
                {
                    IsEnabled = enablePrefetcher.Value != 0,
                    IsAvailable = true,
                });
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error getting Prefetch status");
                return Task.FromResult(new TweakStatus { IsAvailable = false, ErrorMessage = ex.Message });
            }
        }

        public async Task<bool> SetPrefetchAsync(bool enabled)
        {
            try
            {
                if (!this.elevationService.IsRunningAsAdministrator())
                {
                    this.logger.LogWarning("Administrator privileges required to modify Prefetch");
                    return false;
                }

                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters", true);
                if (key == null)
                {
                    this.logger.LogError("Prefetch registry key not found");
                    return false;
                }

                // Set EnablePrefetcher: 0 = disabled, 3 = enabled for both applications and boot
                RegistryTweakHistory.Write(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters", "EnablePrefetcher", enabled ? 3 : 0, RegistryValueKind.DWord);

                var status = await this.GetPrefetchStatusAsync();
                this.TweakStatusChanged?.Invoke(this, new TweakStatusChangedEventArgs("Prefetch", status));

                var persisted = status.IsAvailable && status.IsEnabled == enabled;
                this.logger.LogInformation("Prefetch {Status}; persisted={Persisted}", enabled ? "enabled" : "disabled", persisted);
                return persisted;
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error setting Prefetch to {Enabled}", enabled);
                return false;
            }
        }

        // PowerThrottlingOff=1 turns Windows power throttling off system-wide, which also voids per-process efficiency mode.
        public static bool IsPowerThrottlingOff()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling");
                return key?.GetValue("PowerThrottlingOff") is int value && value == 1;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                return false;
            }
        }

        public Task<TweakStatus> GetPowerThrottlingStatusAsync()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling");
                var powerThrottlingOff = key == null ? null : ReadRegistryIntValue(key, "PowerThrottlingOff");
                // ON = disable throttling (PowerThrottlingOff=1)
                return Task.FromResult(new TweakStatus
                {
                    IsEnabled = powerThrottlingOff.GetValueOrDefault(0) == 1,
                    IsAvailable = true,
                });
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error getting Power Throttling status");
                return Task.FromResult(new TweakStatus { IsAvailable = false, ErrorMessage = ex.Message });
            }
        }

        public async Task<bool> SetPowerThrottlingAsync(bool enabled)
        {
            try
            {
                if (!this.elevationService.IsRunningAsAdministrator())
                {
                    this.logger.LogWarning("Administrator privileges required to modify Power Throttling");
                    return false;
                }

                using var key = Registry.LocalMachine.CreateSubKey(@"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling");
                if (key == null)
                {
                    this.logger.LogError("Could not create Power Throttling registry key");
                    return false;
                }

                // Set PowerThrottlingOff: 1 = throttling disabled, 0 = throttling enabled
                RegistryTweakHistory.Write(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff", enabled ? 1 : 0, RegistryValueKind.DWord);

                var status = await this.GetPowerThrottlingStatusAsync();
                this.TweakStatusChanged?.Invoke(this, new TweakStatusChangedEventArgs("PowerThrottling", status));

                var persisted = status.IsAvailable && status.IsEnabled == enabled;
                this.logger.LogInformation("Power Throttling {Status}; persisted={Persisted}", enabled ? "enabled" : "disabled", persisted);
                return persisted;
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error setting Power Throttling to {Enabled}", enabled);
                return false;
            }
        }

        public Task<TweakStatus> GetHighSchedulingCategoryStatusAsync()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(GamesSchedulingKeyPath);
                if (key == null)
                {
                    return Task.FromResult(new TweakStatus { IsAvailable = false, ErrorMessage = UiText.Text("Msg_SystemTweaks_MmcssGamesRegistryKeyNot", "MMCSS Games registry key not found") });
                }

                var category = key.GetValue(SchedulingCategoryValueName) as string;
                if (string.IsNullOrWhiteSpace(category))
                {
                    return Task.FromResult(new TweakStatus { IsAvailable = false, ErrorMessage = UiText.Text("Msg_SystemTweaks_MmcssGamesSchedulingCategoryIs", "MMCSS Games scheduling category is missing") });
                }

                return Task.FromResult(new TweakStatus
                {
                    IsEnabled = string.Equals(category, HighSchedulingCategoryEnabledValue, StringComparison.OrdinalIgnoreCase),
                    IsAvailable = true,
                });
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error getting High Scheduling Category status");
                return Task.FromResult(new TweakStatus { IsAvailable = false, ErrorMessage = ex.Message });
            }
        }

        public async Task<bool> SetHighSchedulingCategoryAsync(bool enabled)
        {
            try
            {
                if (!this.elevationService.IsRunningAsAdministrator())
                {
                    this.logger.LogWarning("Administrator privileges required to modify High Scheduling Category");
                    return false;
                }

                using var key = Registry.LocalMachine.OpenSubKey(GamesSchedulingKeyPath, true);
                if (key == null)
                {
                    this.logger.LogError("MMCSS Games registry key not found");
                    return false;
                }

                RegistryTweakHistory.Write(Registry.LocalMachine, GamesSchedulingKeyPath, SchedulingCategoryValueName, GetHighSchedulingCategoryRegistryValue(enabled), RegistryValueKind.String);

                var status = await this.GetHighSchedulingCategoryStatusAsync();
                this.TweakStatusChanged?.Invoke(this, new TweakStatusChangedEventArgs("HighSchedulingCategory", status));

                var persisted = status.IsAvailable && status.IsEnabled == enabled;
                this.logger.LogInformation("High Scheduling Category {Status}; persisted={Persisted}", enabled ? "enabled" : "disabled", persisted);
                return persisted;
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error setting High Scheduling Category to {Enabled}", enabled);
                return false;
            }
        }

        // OFF puts back the plan's value from before ThreadPilot raised it; 10 only when none was recorded.
        internal static uint GetCoreParkingAcValue(bool enabled, uint? recordedOriginal) =>
            enabled ? 100u : recordedOriginal is < 100u ? recordedOriginal.Value : 10u;

        // The Windows power mode ("Best performance", "Best power efficiency") has its own core parking value, which
        // replaces the plan's while that mode is on. "Balanced" is the empty GUID and leaves the plan in charge.
        internal static IReadOnlyList<Guid> GetCoreParkingSchemes(Guid activePlan, Guid powerMode) =>
            powerMode == Guid.Empty ? [activePlan] : [activePlan, powerMode];

        private static bool TryReadCoreParking(out uint value, out string? error)
        {
            value = 0;
            return TryGetActivePowerScheme(out var plan, out error)
                && TryReadAcPowerSetting(GetCoreParkingSchemes(plan, GetActivePowerMode())[^1], ProcessorSettingsSubgroupGuid, CoreParkingSettingGuid, out value, out error);
        }

        private static bool TryWriteCoreParking(bool enabled, out string? error)
        {
            if (!TryGetActivePowerScheme(out var plan, out error))
            {
                return false;
            }

            foreach (var scheme in GetCoreParkingSchemes(plan, GetActivePowerMode()))
            {
                var original = WindowsTweakHistory.ReadPowerSettingOriginal(scheme, ProcessorSettingsSubgroupGuid, CoreParkingSettingGuid);
                if (!TryWriteTrackedAcPowerSetting(scheme, plan, ProcessorSettingsSubgroupGuid, CoreParkingSettingGuid, GetCoreParkingAcValue(enabled, original), out error))
                {
                    return false;
                }
            }

            return true;
        }

        private static Guid GetActivePowerMode()
        {
            try
            {
                return NativeMethods.PowerGetEffectiveOverlayScheme(out var mode) == 0 ? mode : Guid.Empty;
            }
            catch (EntryPointNotFoundException)
            {
                return Guid.Empty;
            }
        }

        internal static string GetHighSchedulingCategoryRegistryValue(bool enabled) =>
            enabled ? HighSchedulingCategoryEnabledValue : HighSchedulingCategoryDisabledValue;

        private void RaiseStatusChanged(string tweakName, TweakStatus status) =>
            this.TweakStatusChanged?.Invoke(this, new TweakStatusChangedEventArgs(tweakName, status));

        private static List<RegistryTarget> FindEthernetTargets(IEnumerable<string> valueNames)
        {
            var targets = new List<RegistryTarget>();
            var names = valueNames.ToList();

            try
            {
                using var adapters = Registry.LocalMachine.OpenSubKey(NetworkAdapterClassPath);
                if (adapters == null)
                {
                    return targets;
                }

                foreach (var subKeyName in adapters.GetSubKeyNames())
                {
                    // One adapter subkey the current user cannot read - VPN and vendor virtual
                    // adapters ship with tighter ACLs - used to throw out of the whole scan, so the
                    // tweak reported itself unavailable with a raw framework message even though
                    // every real Ethernet adapter on the machine was readable. Skip that key only.
                    CollectEthernetTargetsFromAdapter(targets, subKeyName, names);
                }
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
            {
                return targets;
            }

            return targets;
        }

        private static void CollectEthernetTargetsFromAdapter(
            ICollection<RegistryTarget> targets,
            string subKeyName,
            IReadOnlyCollection<string> valueNames)
        {
            var path = $@"{NetworkAdapterClassPath}\{subKeyName}";

            try
            {
                using var adapter = Registry.LocalMachine.OpenSubKey(path);
                var characteristics = adapter == null ? null : ReadRegistryIntValue(adapter, "Characteristics");
                if (adapter == null ||
                    ReadRegistryIntValue(adapter, "*IfType") != 6 ||
                    !characteristics.HasValue ||
                    (characteristics.Value & 0x4) == 0)
                {
                    return;
                }

                foreach (var valueName in valueNames)
                {
                    AddRegistryTarget(targets, adapter, path, valueName);
                }
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
            {
            }
        }

        private static List<GpuMsiTarget> FindGpuMsiTargets()
        {
            var gpus = new List<GpuMsiTarget>();
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT PNPDeviceID, ConfigManagerErrorCode FROM Win32_VideoController");
                using var results = searcher.Get();
                foreach (ManagementObject device in results)
                {
                    using (device)
                    {
                        var pnpDeviceId = device["PNPDeviceID"]?.ToString();
                        if (string.IsNullOrWhiteSpace(pnpDeviceId))
                        {
                            continue;
                        }

                        var path = $@"SYSTEM\CurrentControlSet\Enum\{pnpDeviceId}\{MsiPropertiesSuffix}";
                        using var key = Registry.LocalMachine.OpenSubKey(path);
                        if (key == null)
                        {
                            continue;
                        }

                        var targets = new List<RegistryTarget>(1);
                        AddRegistryTarget(targets, key, path, "MSISupported");
                        var problem = Convert.ToInt32(device["ConfigManagerErrorCode"] ?? 0, CultureInfo.InvariantCulture);
                        gpus.AddRange(targets.Select(target => new GpuMsiTarget(target, ToInterruptDevice(pnpDeviceId, problem, target.Value))));
                    }
                }
            }
            catch (ManagementException)
            {
                // No supported display adapter information is available.
            }

            return gpus;
        }

        // MsiOffByDriver stays false on purpose: unlike the Interrupts page, this switch exists for GPUs whose driver
        // leaves MSISupported at 0, so it may turn MSI on there when the hardware supports it.
        private static InterruptDevice ToInterruptDevice(string instanceId, int problemCode, int msiSupported) =>
            new(
                instanceId,
                instanceId,
                "Display",
                Working: problemCode == 0,
                MsiCapable: true,
                MsiEnabled: msiSupported == 1,
                MessageLimit: null,
                Policy: 0,
                AffinityMask: 0,
                ProblemCode: problemCode,
                HardwareSupport: InterruptDiagnosticsService.ReadHardwareSupport(instanceId).Support);

        /// <summary>The GPUs whose MSI may be switched, by the same rules as the Interrupts page.</summary>
        internal static List<RegistryTarget> SelectGpuMsiTargets(IReadOnlyCollection<GpuMsiTarget> gpus, bool enable) =>
            gpus.Where(gpu => InterruptPolicy.CheckMsi(gpu.Device, enable) == InterruptGuardResult.Allowed)
                .Select(gpu => gpu.Target)
                .ToList();

        /// <summary>
        /// On when every GPU that can use MSI has it on. Not available, with the reason, when no GPU can be switched:
        /// none can use MSI, or MSI is already on and is the only interrupt type the hardware has.
        /// </summary>
        internal static TweakStatus GetGpuMsiStatus(IReadOnlyCollection<GpuMsiTarget> gpus)
        {
            var usable = SelectGpuMsiTargets(gpus, enable: true);
            var status = GetRegistryTargetsStatus(usable, enabledValue: 1);
            if (gpus.Count == 0 || (usable.Count > 0 && (!status.IsEnabled || SelectGpuMsiTargets(gpus, enable: false).Count > 0)))
            {
                return status;
            }

            status.IsAvailable = false;
            var reason = status.IsEnabled ? InterruptGuardResult.MsiOnlyHardware : InterruptPolicy.CheckMsi(gpus.First().Device, enable: true);
            status.ErrorMessage = reason switch
            {
                InterruptGuardResult.MsiOnlyHardware => UiText.Text("Interrupts_GuardMsiOnly", "The hardware supports only MSI, without line-based interrupts, so MSI cannot be turned off."),
                InterruptGuardResult.MsiNotSupportedByHardware => UiText.Text("Interrupts_GuardNoHardwareMsi", "The hardware does not support MSI, so it cannot be turned on."),
                InterruptGuardResult.DeviceNotWorking => UiText.Text("Interrupts_GuardNotWorking", "The device is disabled or not working."),
                _ => UiText.Text("Msg_SystemTweaks_NoSupportedDriverPropertyWas", "No supported driver property was found."),
            };
            return status;
        }

        /// <summary>Whether the state read back is the requested one. "On" also counts when it can no longer be switched off.</summary>
        internal static bool ConfirmsState(TweakStatus status, bool requested) =>
            status.IsEnabled == requested && (requested || status.IsAvailable);

        private static void AddRegistryTarget(
            ICollection<RegistryTarget> targets,
            RegistryKey key,
            string path,
            string valueName)
        {
            var value = ReadRegistryIntValue(key, valueName);
            if (!value.HasValue)
            {
                return;
            }

            var kind = key.GetValueKind(valueName);
            if (kind is RegistryValueKind.DWord or RegistryValueKind.QWord or RegistryValueKind.String)
            {
                targets.Add(new RegistryTarget(path, valueName, value.Value, kind));
            }
        }

        private static TweakStatus GetRegistryTargetsStatus(IReadOnlyCollection<RegistryTarget> targets, int enabledValue) => new()
        {
            IsAvailable = targets.Count > 0,
            IsEnabled = targets.Count > 0 && targets.All(target => target.Value == enabledValue),
            ErrorMessage = targets.Count == 0 ? UiText.Text("Msg_SystemTweaks_NoSupportedDriverPropertyWas", "No supported driver property was found.") : null,
        };

        private async Task<bool> SetRegistryTargetsAsync(
            SystemTweak tweak,
            IReadOnlyCollection<RegistryTarget> targets,
            bool enabled,
            int enabledValue,
            int disabledValue,
            bool restoreOriginalWhenDisabled = true)
        {
            if (!this.elevationService.IsRunningAsAdministrator() || targets.Count == 0)
            {
                return false;
            }

            var backups = this.LoadRegistryBackups();
            try
            {
                await WriteDriverRegistryTargetsAsync(
                    targets,
                    target =>
                    {
                        if (enabled)
                        {
                            return enabledValue;
                        }

                        if (restoreOriginalWhenDisabled)
                        {
                            var original = RegistryTweakHistory.GetTrackedOriginal(Registry.LocalMachine, target.Path, target.ValueName);
                            var originalValue = int.TryParse(original?.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var initialValue)
                                ? initialValue
                                : backups.GetValueOrDefault(target.BackupKey)?.Value;
                            if (originalValue == enabledValue || originalValue == disabledValue)
                            {
                                return originalValue.Value;
                            }
                        }

                        return disabledValue;
                    },
                    WriteDriverRegistryValue,
                    async () =>
                    {
                        var status = tweak switch
                        {
                            SystemTweak.EthernetPowerSaving => await this.GetEthernetPowerSavingStatusAsync(),
                            SystemTweak.InterruptModeration => await this.GetInterruptModerationStatusAsync(),
                            SystemTweak.GpuMsiMode => await this.GetGpuMsiModeStatusAsync(),
                            _ => new TweakStatus { IsAvailable = false },
                        };
                        if (!ConfirmsState(status, enabled))
                        {
                            return false;
                        }

                        this.RaiseStatusChanged(tweak.ToString(), status);
                        return true;
                    },
                    this.logger);
                return true;
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Could not update driver tweak {Tweak}", tweak);
                return false;
            }
        }

        internal static async Task WriteDriverRegistryTargetsAsync(
            IEnumerable<RegistryTarget> targets,
            Func<RegistryTarget, int> selectValue,
            Action<RegistryTarget, int> write,
            Func<Task<bool>> verify,
            ILogger logger)
        {
            var written = new List<RegistryTarget>();
            try
            {
                foreach (var target in targets)
                {
                    write(target, selectValue(target));
                    written.Add(target);
                }

                if (!await verify())
                {
                    throw new IOException("Windows did not confirm the requested device tweak.");
                }
            }
            catch
            {
                foreach (var target in Enumerable.Reverse(written))
                {
                    try
                    {
                        write(target, target.Value);
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Could not roll back {Path}\\{ValueName}", target.Path, target.ValueName);
                    }
                }

                throw;
            }
        }

        private static void WriteDriverRegistryValue(RegistryTarget target, int value)
        {
            using var key = Registry.LocalMachine.OpenSubKey(target.Path, writable: true)
                ?? throw new IOException($"Device registry key '{target.Path}' is no longer available.");
            object written = target.Kind switch
            {
                RegistryValueKind.String => value.ToString(CultureInfo.InvariantCulture),
                RegistryValueKind.QWord => (long)value,
                _ => value,
            };
            RegistryTweakHistory.Write(Registry.LocalMachine, target.Path, target.ValueName, written, target.Kind);
        }

        private Dictionary<string, RegistryValueBackup> LoadRegistryBackups()
        {
            try
            {
                if (!File.Exists(StoragePaths.DeviceTweakBackupsFilePath))
                {
                    return new Dictionary<string, RegistryValueBackup>(StringComparer.OrdinalIgnoreCase);
                }

                var stored = JsonSerializer.Deserialize<Dictionary<string, RegistryValueBackup>>(
                    File.ReadAllText(StoragePaths.DeviceTweakBackupsFilePath));
                return stored == null
                    ? new Dictionary<string, RegistryValueBackup>(StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, RegistryValueBackup>(stored, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Could not load device tweak backups");
                return new Dictionary<string, RegistryValueBackup>(StringComparer.OrdinalIgnoreCase);
            }
        }

        private static bool TryReadAcPowerSetting(Guid settingGuid, out uint value, out string? error)
            => TryReadAcPowerSetting(ProcessorSettingsSubgroupGuid, settingGuid, out value, out error);

        private static bool TryReadAcPowerSetting(
            Guid subgroupGuid,
            Guid settingGuid,
            out uint value,
            out string? error)
        {
            value = 0;
            if (!TryGetActivePowerScheme(out var schemeGuid, out error))
            {
                return false;
            }

            return TryReadAcPowerSetting(schemeGuid, subgroupGuid, settingGuid, out value, out error);
        }

        private static bool TryReadAcPowerSetting(Guid schemeGuid, Guid subgroupGuid, Guid settingGuid, out uint value, out string? error)
        {
            var result = NativeMethods.PowerReadAcValueIndex(
                IntPtr.Zero,
                ref schemeGuid,
                ref subgroupGuid,
                ref settingGuid,
                out value);
            if (result != 0)
            {
                error = new Win32Exception((int)result).Message;
                return false;
            }

            error = null;
            return true;
        }

        private static bool TryWriteAcPowerSetting(Guid settingGuid, uint value, out string? error)
            => TryWriteAcPowerSetting(ProcessorSettingsSubgroupGuid, settingGuid, value, out error);

        private static bool TryWriteAcPowerSetting(
            Guid subgroupGuid,
            Guid settingGuid,
            uint value,
            out string? error)
        {
            return TryGetActivePowerScheme(out var schemeGuid, out error)
                && TryWriteTrackedAcPowerSetting(schemeGuid, schemeGuid, subgroupGuid, settingGuid, value, out error);
        }

        // Windows applies a value written to a plan or power mode when the active plan is set again.
        private static bool TryWriteTrackedAcPowerSetting(Guid schemeGuid, Guid activePlan, Guid subgroupGuid, Guid settingGuid, uint value, out string? error)
        {
            if (!TryReadAcPowerSetting(schemeGuid, subgroupGuid, settingGuid, out var current, out error))
            {
                return false;
            }

            if (current == value)
            {
                return true;
            }

            WindowsTweakHistory.RecordPowerSetting(schemeGuid, subgroupGuid, settingGuid, current, value);
            if (!TryWriteAcPowerSetting(schemeGuid, subgroupGuid, settingGuid, value, activePlan, out error)
                || !TryReadAcPowerSetting(schemeGuid, subgroupGuid, settingGuid, out current, out error) || current != value)
            {
                return false;
            }

            WindowsTweakHistory.ConfirmPowerSetting(schemeGuid, subgroupGuid, settingGuid, value);
            return true;
        }

        private static bool TryWriteAcPowerSetting(Guid schemeGuid, Guid subgroupGuid, Guid settingGuid, uint value, Guid? planToActivate, out string? error)
        {
            var writeResult = NativeMethods.PowerWriteAcValueIndex(
                IntPtr.Zero,
                ref schemeGuid,
                ref subgroupGuid,
                ref settingGuid,
                value);
            if (writeResult != 0)
            {
                error = new Win32Exception((int)writeResult).Message;
                return false;
            }

            var plan = planToActivate.GetValueOrDefault();
            var activateResult = planToActivate.HasValue ? NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref plan) : 0;
            if (activateResult != 0)
            {
                error = new Win32Exception((int)activateResult).Message;
                return false;
            }

            error = null;
            return true;
        }

        internal static bool RestorePowerSetting(Guid scheme, Guid subgroup, Guid setting, uint original, uint written, uint? previousWritten)
        {
            if (!TryReadAcPowerSetting(scheme, subgroup, setting, out var current, out var error))
            {
                throw new InvalidOperationException(error);
            }

            if (current == original)
            {
                return true;
            }

            if (current != written && current != previousWritten)
            {
                return false;
            }

            if (!TryGetActivePowerScheme(out var active, out error)
                || !TryWriteAcPowerSetting(scheme, subgroup, setting, original, active == scheme || GetActivePowerMode() == scheme ? active : null, out error)
                || !TryReadAcPowerSetting(scheme, subgroup, setting, out current, out error) || current != original)
            {
                throw new InvalidOperationException(error ?? "The previous power setting could not be verified.");
            }

            return true;
        }

        internal static bool TryGetActivePowerScheme(out Guid schemeGuid, out string? error)
        {
            schemeGuid = Guid.Empty;
            var result = NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out var schemePointer);
            if (result != 0 || schemePointer == IntPtr.Zero)
            {
                error = new Win32Exception((int)result).Message;
                return false;
            }

            try
            {
                schemeGuid = Marshal.PtrToStructure<Guid>(schemePointer);
                error = null;
                return true;
            }
            finally
            {
                _ = NativeMethods.LocalFree(schemePointer);
            }
        }

        private static async Task<ProcessResult> RunProcessAsync(string fileName, string arguments)
        {
            if (!IsAllowedExecutable(fileName))
            {
                return new ProcessResult(-1, string.Empty, $"Executable not allowed: {fileName}");
            }

            var processInfo = new ProcessStartInfo
            {
                FileName = Path.GetFullPath(fileName),
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };

            using var process = Process.Start(processInfo);
            if (process == null)
            {
                return new ProcessResult(-1, string.Empty, "Could not start process");
            }

            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            var exitTask = process.WaitForExitAsync();
            var completedTask = await Task.WhenAny(exitTask, Task.Delay(ExternalCommandTimeout));
            if (completedTask != exitTask)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Best-effort kill for stuck child processes.
                }

                return new ProcessResult(-1, await outputTask, $"Process timed out after {ExternalCommandTimeout.TotalSeconds} seconds");
            }

            await exitTask;

            return new ProcessResult(process.ExitCode, await outputTask, await errorTask);
        }

        private static bool IsAllowedExecutable(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName) || !Path.IsPathRooted(fileName))
            {
                return false;
            }

            var fullPath = Path.GetFullPath(fileName);
            return string.Equals(fullPath, Path.GetFullPath(ScExecutablePath), StringComparison.OrdinalIgnoreCase)
                && File.Exists(fullPath);
        }

        private static int? ReadRegistryIntValue(RegistryKey key, string valueName)
        {
            var raw = key.GetValue(valueName);
            return raw switch
            {
                int intValue => intValue,
                uint uintValue => unchecked((int)uintValue),
                long longValue when longValue >= int.MinValue && longValue <= int.MaxValue => (int)longValue,
                string stringValue when int.TryParse(stringValue, out var parsed) => parsed,
                _ => null,
            };
        }

        private readonly struct ProcessResult
        {
            public ProcessResult(int exitCode, string standardOutput, string standardError)
            {
                this.ExitCode = exitCode;
                this.StandardOutput = standardOutput;
                this.StandardError = standardError;
            }

            public int ExitCode { get; }

            public string StandardOutput { get; }

            public string StandardError { get; }
        }

        internal sealed record RegistryTarget(
            string Path,
            string ValueName,
            int Value,
            RegistryValueKind Kind)
        {
            public string BackupKey => $"{this.Path}|{this.ValueName}";
        }

        internal sealed record GpuMsiTarget(RegistryTarget Target, InterruptDevice Device);

        private sealed record RegistryValueBackup(int Value, RegistryValueKind Kind);

        public Task<TweakStatus> GetMenuShowDelayStatusAsync()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
                if (key == null)
                {
                    return Task.FromResult(new TweakStatus { IsAvailable = false, ErrorMessage = UiText.Text("Msg_SystemTweaks_DesktopRegistryKeyNotFound", "Desktop registry key not found") });
                }

                var rawDelay = key.GetValue("MenuShowDelay")?.ToString();
                var parsedDelay = 400;
                if (rawDelay != null && (!int.TryParse(rawDelay, out parsedDelay) || parsedDelay < 0))
                {
                    return Task.FromResult(new TweakStatus { IsAvailable = false, ErrorMessage = UiText.Text("Msg_SystemTweaks_MenushowdelayRegistryValueIsInvalid", "MenuShowDelay registry value is invalid") });
                }

                return Task.FromResult(new TweakStatus
                {
                    IsEnabled = parsedDelay > 0,
                    IsAvailable = true,
                });
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error getting Menu Show Delay status");
                return Task.FromResult(new TweakStatus { IsAvailable = false, ErrorMessage = ex.Message });
            }
        }

        public async Task<bool> SetMenuShowDelayAsync(bool enabled)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", true);
                if (key == null)
                {
                    this.logger.LogError("Desktop registry key not found");
                    return false;
                }

                // Set MenuShowDelay: 0 = no delay, 400 = default delay
                RegistryTweakHistory.Write(Registry.CurrentUser, @"Control Panel\Desktop", "MenuShowDelay", enabled ? "400" : "0", RegistryValueKind.String);

                var status = await this.GetMenuShowDelayStatusAsync();
                this.TweakStatusChanged?.Invoke(this, new TweakStatusChangedEventArgs("MenuShowDelay", status));

                var persisted = status.IsAvailable && status.IsEnabled == enabled;
                this.logger.LogInformation("Menu Show Delay {Status}; persisted={Persisted}", enabled ? "enabled" : "disabled", persisted);
                return persisted;
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error setting Menu Show Delay to {Enabled}", enabled);
                return false;
            }
        }

        public Task<TweakStatus> GetWindowedOptimizationsStatusAsync()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(DirectXUserGpuPreferencesPath);

                // shortcut: a missing pair shows as off although Windows decides the default; a toggle writes an explicit value.
                var settings = key?.GetValue(DirectXGlobalSettingsName) as string;
                return Task.FromResult(new TweakStatus
                {
                    IsEnabled = IsSwapEffectUpgradeEnabled(settings),
                    IsUnset = !HasSwapEffectUpgrade(settings),
                    IsAvailable = true,
                });
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error getting windowed game optimizations status");
                return Task.FromResult(new TweakStatus { IsAvailable = false, ErrorMessage = ex.Message });
            }
        }

        public Task<bool> SetWindowedOptimizationsAsync(bool enabled) => this.WriteSwapEffectUpgradeAsync(enabled);

        public Task<bool> ResetWindowedOptimizationsAsync() => this.WriteSwapEffectUpgradeAsync(null);

        private async Task<bool> WriteSwapEffectUpgradeAsync(bool? enabled)
        {
            try
            {
                string? settings;
                using (var key = Registry.CurrentUser.OpenSubKey(DirectXUserGpuPreferencesPath))
                {
                    settings = key?.GetValue(DirectXGlobalSettingsName) as string;
                }

                // Same edit as Windows Settings: only this pair changes, AutoHDREnable and the others stay.
                RegistryTweakHistory.Write(Registry.CurrentUser, DirectXUserGpuPreferencesPath, DirectXGlobalSettingsName,
                    WithSwapEffectUpgrade(settings, enabled), RegistryValueKind.String);

                var status = await this.GetWindowedOptimizationsStatusAsync();
                this.TweakStatusChanged?.Invoke(this, new TweakStatusChangedEventArgs("WindowedOptimizations", status));
                return status.IsAvailable && (enabled == null ? status.IsUnset : status.IsEnabled == enabled);
            }
            catch (Exception ex)
            {
                this.logger.LogError(ex, "Error setting windowed game optimizations to {Enabled}", enabled);
                return false;
            }
        }

        internal static bool IsSwapEffectUpgradeEnabled(string? settings) =>
            (settings ?? string.Empty).Split(';').Any(pair => pair.Trim() == SwapEffectUpgradeKey + "=1");

        internal static bool HasSwapEffectUpgrade(string? settings) =>
            (settings ?? string.Empty).Split(';').Any(IsSwapEffectUpgradePair);

        /// <summary>Null removes the pair; the result is null (delete the value) when nothing else is left.</summary>
        [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(enabled))]
        internal static string? WithSwapEffectUpgrade(string? settings, bool? enabled)
        {
            var pairs = (settings ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
            var index = pairs.FindIndex(IsSwapEffectUpgradePair);
            var value = $"{SwapEffectUpgradeKey}={(enabled == true ? 1 : 0)}";
            if (enabled == null)
            {
                pairs.RemoveAll(IsSwapEffectUpgradePair);
                if (pairs.Count == 0)
                {
                    return null;
                }
            }
            else if (index >= 0)
            {
                pairs[index] = value;
            }
            else
            {
                pairs.Insert(0, value);
            }

            return string.Join(";", pairs) + ";";
        }

        private static bool IsSwapEffectUpgradePair(string pair) =>
            pair.Trim().StartsWith(SwapEffectUpgradeKey + "=", StringComparison.Ordinal);

        private static class NativeMethods
        {
            internal const uint SpiGetMouse = 0x0003;
            internal const uint SpiSetMouse = 0x0004;
            internal const uint SpifUpdateIniFile = 0x0001;
            internal const uint SpifSendChange = 0x0002;

            [DllImport("user32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool SystemParametersInfo(uint action, uint parameter, [In, Out] int[] values, uint flags);

            [DllImport("PowrProf.dll", EntryPoint = "PowerGetActiveScheme")]
            internal static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

            [DllImport("PowrProf.dll")]
            internal static extern uint PowerGetEffectiveOverlayScheme(out Guid overlayGuid);

            [DllImport("PowrProf.dll", EntryPoint = "PowerReadACValueIndex")]
            internal static extern uint PowerReadAcValueIndex(
                IntPtr rootPowerKey,
                ref Guid schemeGuid,
                ref Guid subgroupGuid,
                ref Guid settingGuid,
                out uint acValueIndex);

            [DllImport("PowrProf.dll", EntryPoint = "PowerWriteACValueIndex")]
            internal static extern uint PowerWriteAcValueIndex(
                IntPtr rootPowerKey,
                ref Guid schemeGuid,
                ref Guid subgroupGuid,
                ref Guid settingGuid,
                uint acValueIndex);

            [DllImport("PowrProf.dll", EntryPoint = "PowerSetActiveScheme")]
            internal static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

            [DllImport("kernel32.dll")]
            internal static extern IntPtr LocalFree(IntPtr memory);
        }
    }
}

