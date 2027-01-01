/*
 * ThreadPilot - power modes of Modern Standby PCs.
 */
namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.InteropServices;
    using Microsoft.Extensions.Logging;
    using ThreadPilot.Helpers;
    using ThreadPilot.Models;

    /// <summary>A power mode as listed in a selector. A null <see cref="Guid"/> means "leave the mode as it is".</summary>
    public sealed record PowerModeOption(string? Guid, string Name)
    {
        /// <summary>What screen readers announce for the entry.</summary>
        public override string ToString() => this.Name;
    }

    /// <summary>
    /// The power modes of both power sources. <see cref="OwnReplacedByRule"/> is the user's choice a rule has replaced on
    /// the source in use, null when no rule imposes a mode.
    /// </summary>
    public sealed record PowerModeStatus(bool HasBattery, bool OnBattery, Guid PluggedIn, Guid Battery, Guid? OwnReplacedByRule);

    /// <summary>
    /// The Windows power mode. On Modern Standby PCs it replaces the choice between power plans, and Windows keeps one for
    /// AC and one for battery: only the one in use can be changed.
    /// </summary>
    public interface IPowerModeService
    {
        /// <summary>Gets a value indicating whether this is a Modern Standby PC.</summary>
        bool IsSupported { get; }

        Guid GetCurrent();

        /// <summary>Reads only.</summary>
        PowerModeStatus GetStatus();

        /// <summary>The user's own choice: it also ends what a rule was going to put back on this power source.</summary>
        bool Select(Guid mode);

        /// <summary>Sets the mode of the rule in charge; with null, puts back the one an earlier rule replaced.</summary>
        void ApplyRule(Guid? mode);
    }

    internal sealed record PowerModeChange(Guid Original, Guid Written);

    public sealed class PowerModeService : IPowerModeService
    {
        /// <summary>The empty GUID is "Balanced".</summary>
        public static readonly Guid Balanced = Guid.Empty;

        public static readonly Guid BestEfficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");

        public static readonly Guid BestPerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");

        /// <summary>The three modes of Windows Settings, with their localized names.</summary>
        internal static List<PowerModeOption> Options() => new()
        {
            new PowerModeOption(BestEfficiency.ToString("D"), UiText.Text("PowerMode_Efficiency", "Best power efficiency")),
            new PowerModeOption(Balanced.ToString("D"), UiText.Text("PowerMode_Balanced", "Balanced")),
            new PowerModeOption(BestPerformance.ToString("D"), UiText.Text("PowerMode_Performance", "Best performance")),
        };

        private readonly object gate = new();
        private readonly Lazy<Dictionary<PowerSource, PowerModeChange>> replaced;
        private readonly ILogger<PowerModeService> logger;
        private readonly IEnhancedLoggingService? enhancedLogger;
        private readonly Lazy<bool> isSupported;

        public PowerModeService(ILogger<PowerModeService> logger, IEnhancedLoggingService? enhancedLogger = null)
        {
            this.logger = logger;
            this.enhancedLogger = enhancedLogger;
            this.isSupported = new Lazy<bool>(() => this.ReadIsSupported());
            this.replaced = new Lazy<Dictionary<PowerSource, PowerModeChange>>(this.LoadAllReplaced);
        }

        internal Func<bool> ReadIsSupported { get; init; } = IsModernStandby;

        internal Func<PowerSource> ReadSource { get; init; } = () =>
            NativeMethods.GetSystemPowerStatus(out var status) && status.AcLineStatus == 0 ? PowerSource.OnBattery : PowerSource.PluggedIn;

        internal Func<PowerSource, Guid> ReadMode { get; init; } = WindowsPowerSettings.GetChosenPowerMode;

        internal Func<bool> ReadHasBattery { get; init; } = () => WindowsPowerSettings.Instance.HasBattery;

        internal Func<Guid, uint> WriteMode { get; init; } = NativeMethods.PowerSetActiveOverlayScheme;

        internal Action<PowerSource, Guid, Guid> Record { get; init; } = WindowsTweakHistory.RecordPowerMode;

        internal Func<PowerSource, PowerModeChange?> LoadReplaced { get; init; } = WindowsTweakHistory.ReadRulePowerMode;

        internal Action<PowerSource, PowerModeChange?> SaveReplaced { get; init; } = WindowsTweakHistory.StoreRulePowerMode;

        public bool IsSupported => this.isSupported.Value;

        public Guid GetCurrent() => this.ReadMode(this.ReadSource());

        public PowerModeStatus GetStatus()
        {
            lock (this.gate)
            {
                var source = this.ReadSource();
                var pluggedIn = this.ReadMode(PowerSource.PluggedIn);
                var battery = this.ReadMode(PowerSource.OnBattery);
                var current = source == PowerSource.PluggedIn ? pluggedIn : battery;
                Guid? own = this.replaced.Value.TryGetValue(source, out var entry) && entry.Written == current ? entry.Original : null;
                return new PowerModeStatus(this.ReadHasBattery(), source == PowerSource.OnBattery, pluggedIn, battery, own);
            }
        }

        public bool Select(Guid mode)
        {
            lock (this.gate)
            {
                var source = this.ReadSource();
                var current = this.ReadMode(source);
                if (current != mode && !this.TryWrite(source, current, mode))
                {
                    return false;
                }

                this.Remember(source, null);
                return true;
            }
        }

        public void ApplyRule(Guid? mode)
        {
            lock (this.gate)
            {
                if (!this.IsSupported || (mode == null && this.replaced.Value.Count == 0))
                {
                    return;
                }

                var source = this.ReadSource();
                var current = this.ReadMode(source);
                var held = this.replaced.Value.TryGetValue(source, out var entry);

                // A mode that is no longer the one a rule wrote was chosen by someone else: it stays.
                var ours = entry?.Written == current;
                if (mode is { } desired)
                {
                    if (current != desired && this.TryWrite(source, current, desired))
                    {
                        this.Remember(source, new PowerModeChange(ours ? entry!.Original : current, desired));
                    }
                }
                else if (held && (!ours || this.TryWrite(source, current, entry!.Original)))
                {
                    this.Remember(source, null);
                }
            }
        }

        // Saved as well: Windows changes only the mode of the power source in use, so the other one can outlive the app.
        private void Remember(PowerSource source, PowerModeChange? change)
        {
            if (change == null ? !this.replaced.Value.Remove(source) : this.replaced.Value.GetValueOrDefault(source) == change)
            {
                return;
            }

            if (change != null)
            {
                this.replaced.Value[source] = change;
            }

            try
            {
                this.SaveReplaced(source, change);
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "The power mode to put back on {Source} was not saved", source);
            }
        }

        private Dictionary<PowerSource, PowerModeChange> LoadAllReplaced()
        {
            var loaded = new Dictionary<PowerSource, PowerModeChange>();
            foreach (var source in Enum.GetValues<PowerSource>())
            {
                try
                {
                    if (this.LoadReplaced(source) is { } change)
                    {
                        loaded[source] = change;
                    }
                }
                catch (Exception ex)
                {
                    this.logger.LogWarning(ex, "The power mode to put back on {Source} could not be read", source);
                }
            }

            return loaded;
        }

        private bool TryWrite(PowerSource source, Guid current, Guid desired)
        {
            try
            {
                this.Record(source, current, desired);
                var result = this.WriteMode(desired);
                if (result == 0)
                {
                    return true;
                }

                this.Report($"Windows refused the power mode {desired:D} (error {result})");
            }
            catch (Exception ex)
            {
                this.Report($"Failed to set the power mode {desired:D}: {ex.Message}");
            }

            return false;
        }

        private void Report(string message)
        {
            this.logger.LogWarning("{Message}", message);
            if (this.enhancedLogger != null)
            {
                TaskSafety.FireAndForget(
                    this.enhancedLogger.LogSystemEventAsync(LogEventTypes.PowerPlan.ChangeFailed, message, LogLevel.Warning),
                    ex => this.logger.LogDebug(ex, "Power mode failure not logged"));
            }
        }

        /// <summary>SYSTEM_POWER_CAPABILITIES.AoAc ("always on, always connected"), the byte at offset 20.</summary>
        private static bool IsModernStandby()
        {
            var capabilities = new byte[256];
            return NativeMethods.GetPwrCapabilities(capabilities) && capabilities[20] != 0;
        }

        private static class NativeMethods
        {
            [StructLayout(LayoutKind.Sequential)]
            internal struct SystemPowerStatus
            {
                internal byte AcLineStatus;
                internal byte BatteryFlag;
                internal byte BatteryLifePercent;
                internal byte SystemStatusFlag;
                internal uint BatteryLifeTime;
                internal uint BatteryFullLifeTime;
            }

            [DllImport("kernel32.dll")]
            [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

            [DllImport("powrprof.dll")]
            [return: MarshalAs(UnmanagedType.U1)]
            internal static extern bool GetPwrCapabilities([Out] byte[] capabilities);

            [DllImport("powrprof.dll")]
            internal static extern uint PowerSetActiveOverlayScheme(Guid overlayGuid);
        }
    }
}
