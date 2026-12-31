namespace ThreadPilot.Services
{
    using System;
    using System.Threading.Tasks;

    public interface ISystemTweaksService
    {
        event EventHandler<TweakStatusChangedEventArgs>? TweakStatusChanged;

        Task<TweakStatus> GetGameModeStatusAsync();

        Task<bool> SetGameModeAsync(bool enabled);

        Task<TweakStatus> GetCoreParkingStatusAsync();

        Task<bool> SetCoreParkingAsync(bool enabled);

        Task<TweakStatus> GetCStatesStatusAsync();

        Task<bool> SetCStatesAsync(bool enabled);

        Task<TweakStatus> GetSysMainStatusAsync();

        Task<bool> SetSysMainAsync(bool enabled);

        Task<TweakStatus> GetPrefetchStatusAsync();

        Task<bool> SetPrefetchAsync(bool enabled);

        Task<TweakStatus> GetPowerThrottlingStatusAsync();

        Task<bool> SetPowerThrottlingAsync(bool enabled);

        Task<TweakStatus> GetHighSchedulingCategoryStatusAsync();

        Task<bool> SetHighSchedulingCategoryAsync(bool enabled);

        Task<TweakStatus> GetMenuShowDelayStatusAsync();

        Task<bool> SetMenuShowDelayAsync(bool enabled);

        Task<TweakStatus> GetWindowedOptimizationsStatusAsync();

        Task<bool> SetWindowedOptimizationsAsync(bool enabled);

        /// <summary>Removes the pair, so Windows decides the default again.</summary>
        Task<bool> ResetWindowedOptimizationsAsync();

        Task<TweakStatus> GetUsbSelectiveSuspendStatusAsync();

        Task<bool> SetUsbSelectiveSuspendAsync(bool enabled);

        Task<TweakStatus> GetPointerPrecisionStatusAsync();

        Task<bool> SetPointerPrecisionAsync(bool enabled);

        /// <summary>Whether pressing Shift five times and the like can still open an accessibility popup.</summary>
        Task<TweakStatus> GetAccessibilityShortcutsStatusAsync();

        /// <summary>Allows or blocks the Sticky, Toggle and Filter keys shortcuts; a feature in use is left alone.</summary>
        Task<bool> SetAccessibilityShortcutsAsync(bool enabled);

        Task<TweakStatus> GetEthernetPowerSavingStatusAsync();

        Task<bool> SetEthernetPowerSavingAsync(bool enabled);

        Task<TweakStatus> GetInterruptModerationStatusAsync();

        Task<bool> SetInterruptModerationAsync(bool enabled);

        Task<TweakStatus> GetGpuMsiModeStatusAsync();

        Task<bool> SetGpuMsiModeAsync(bool enabled);

        Task<TweakStatus> GetMemoryIntegrityStatusAsync();

        Task<TweakStatus> GetBackgroundRecordingStatusAsync();

        bool IsHagsSupported();

        Task<TweakStatus> GetHagsStatusAsync();

        Task<bool> SetHagsAsync(bool enabled);

        Task<bool> OpenSettingsAsync(SystemTweak tweak);
    }

    public class TweakStatus
    {
        public bool IsEnabled { get; set; }

        public bool IsAvailable { get; set; }

        /// <summary>Nothing is stored: IsEnabled is not a value the user or Windows wrote.</summary>
        public bool IsUnset { get; set; }

        public string? ErrorMessage { get; set; }

        /// <summary>This PC does not have the setting: ErrorMessage says why, but nothing failed.</summary>
        public bool IsUnsupported { get; set; }

        public string? StatusText { get; set; }

        /// <summary>The state per power source, set only when plugged in and on battery differ.</summary>
        public (bool PluggedIn, bool OnBattery)? PowerSources { get; set; }
    }

    public class TweakStatusChangedEventArgs : EventArgs
    {
        public string TweakName { get; }

        public TweakStatus Status { get; }

        public DateTime ChangeTime { get; }

        public TweakStatusChangedEventArgs(string tweakName, TweakStatus status)
        {
            this.TweakName = tweakName;
            this.Status = status;
            this.ChangeTime = DateTime.UtcNow;
        }
    }

    public enum SystemTweak
    {
        GameMode,
        CoreParking,
        CStates,
        MemoryIntegrity,
        Hags,
        WindowedOptimizations,
        UsbSelectiveSuspend,
        PointerPrecision,
        EthernetPowerSaving,
        InterruptModeration,
        GpuMsiMode,
        SysMain,
        Prefetch,
        PowerThrottling,
        HighSchedulingCategory,
        MenuShowDelay,
        BackgroundRecording,
        AccessibilityShortcuts,
    }
}

