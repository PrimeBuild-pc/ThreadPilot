/*
 * ThreadPilot - which setter changes each system tweak, shared by System Tweaks and tp tweak set.
 */
namespace ThreadPilot.Services
{
    using ThreadPilot.Models;

    public static class SystemTweakActions
    {
        /// <summary>Tweaks changed in Windows Settings rather than by ThreadPilot: the card opens the page instead.</summary>
        public static bool IsGuided(SystemTweak tweak) =>
            tweak is SystemTweak.MemoryIntegrity or SystemTweak.BackgroundRecording
            // The Store package virtualizes the WindowedOptimizations HKCU key, so a write there would not reach Windows;
            // HAGS lives in HKLM and needs a restart, so the Store build keeps opening Windows Settings.
            || (tweak is SystemTweak.Hags or SystemTweak.WindowedOptimizations && StoreDistribution.IsStoreBuild);

        /// <summary>
        /// The state ThreadPilot suggests for gaming, or null when no state is right for every computer
        /// (hardware-dependent, power or personal trade-off, security, or changed in Windows Settings).
        /// </summary>
        public static bool? Suggested(SystemTweak tweak) => IsGuided(tweak) ? null : tweak switch
        {
            SystemTweak.GameMode => true,
            SystemTweak.PointerPrecision => false,
            SystemTweak.AccessibilityShortcuts => false,
            SystemTweak.WindowedOptimizations => true,
            SystemTweak.Prefetch => true,
            _ => null,
        };

        /// <summary>Whether a change to a suggested tweak only takes effect after a restart.</summary>
        public static bool NeedsRestart(SystemTweak tweak) => tweak == SystemTweak.Prefetch;

        /// <summary>Turns a tweak on or off; false for a guided tweak or when the change failed.</summary>
        public static Task<bool> SetAsync(this ISystemTweaksService service, SystemTweak tweak, bool enabled) =>
            IsGuided(tweak) ? Task.FromResult(false) : tweak switch
            {
                SystemTweak.GameMode => service.SetGameModeAsync(enabled),
                SystemTweak.CoreParking => service.SetCoreParkingAsync(enabled),
                SystemTweak.CStates => service.SetCStatesAsync(enabled),
                SystemTweak.UsbSelectiveSuspend => service.SetUsbSelectiveSuspendAsync(enabled),
                SystemTweak.PointerPrecision => service.SetPointerPrecisionAsync(enabled),
                SystemTweak.AccessibilityShortcuts => service.SetAccessibilityShortcutsAsync(enabled),
                SystemTweak.EthernetPowerSaving => service.SetEthernetPowerSavingAsync(enabled),
                SystemTweak.InterruptModeration => service.SetInterruptModerationAsync(enabled),
                SystemTweak.GpuMsiMode => service.SetGpuMsiModeAsync(enabled),
                SystemTweak.SysMain => service.SetSysMainAsync(enabled),
                SystemTweak.Prefetch => service.SetPrefetchAsync(enabled),
                SystemTweak.PowerThrottling => service.SetPowerThrottlingAsync(enabled),
                SystemTweak.HighSchedulingCategory => service.SetHighSchedulingCategoryAsync(enabled),
                SystemTweak.MenuShowDelay => service.SetMenuShowDelayAsync(enabled),
                SystemTweak.WindowedOptimizations => service.SetWindowedOptimizationsAsync(enabled),
                SystemTweak.Hags => service.SetHagsAsync(enabled),
                _ => Task.FromResult(false),
            };
    }
}
