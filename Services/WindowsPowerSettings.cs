namespace ThreadPilot.Services
{
    using System;
    using System.ComponentModel;
    using System.Runtime.InteropServices;
    using System.Text;

    /// <summary>Windows keeps two values of every power setting: one while plugged in (AC), one on battery (DC).</summary>
    internal enum PowerSource
    {
        PluggedIn,
        OnBattery,
    }

    /// <summary>One value of one setting, in a power plan or in a power mode ("Best performance" and the like).</summary>
    internal readonly record struct PowerSettingId(Guid Scheme, Guid Subgroup, Guid Setting, PowerSource Source);

    /// <summary>The power settings behind the System Tweaks switches, with the record of what they replaced; tests use a fake.</summary>
    internal interface IPowerSettings
    {
        /// <summary>Gets a value indicating whether the PC can run on battery. When Windows cannot tell, it is assumed to.</summary>
        bool HasBattery { get; }

        bool TryGetActivePlan(out Guid plan, out string? error);

        /// <summary>The Windows power mode used on a power source; the empty GUID is "Balanced", which leaves the plan in charge.</summary>
        Guid GetPowerMode(PowerSource source);

        bool TryRead(PowerSettingId id, out uint value, out string? error);

        bool TryWrite(PowerSettingId id, uint value, out string? error);

        /// <summary>Windows applies a value written to a plan or power mode when the active plan is set again.</summary>
        bool TryActivate(Guid plan, out string? error);

        uint? ReadOriginal(PowerSettingId id);

        void Record(PowerSettingId id, uint current, uint desired);

        void Confirm(PowerSettingId id, uint written);
    }

    internal sealed class WindowsPowerSettings : IPowerSettings
    {
        internal static readonly WindowsPowerSettings Instance = new();

        private WindowsPowerSettings()
        {
        }

        public bool HasBattery => !NativeMethods.GetSystemPowerStatus(out var status) || HasSystemBattery(status.BatteryFlag);

        // 128 = no system battery, 255 = unknown.
        internal static bool HasSystemBattery(byte batteryFlag) => batteryFlag == 255 || (batteryFlag & 128) == 0;

        public bool TryGetActivePlan(out Guid plan, out string? error)
        {
            plan = Guid.Empty;
            var result = NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out var pointer);
            if (!Succeeded(result, out error) || pointer == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                plan = Marshal.PtrToStructure<Guid>(pointer);
                return true;
            }
            finally
            {
                _ = NativeMethods.LocalFree(pointer);
            }
        }

        public Guid GetPowerMode(PowerSource source)
        {
            // The mode in effect now also covers what Energy saver puts in its place; the other power source has only
            // the mode chosen in Windows Settings.
            var onBattery = NativeMethods.GetSystemPowerStatus(out var status) && status.AcLineStatus == 0;
            return onBattery == (source == PowerSource.OnBattery) ? GetModeInEffect() : GetChosenPowerMode(source);
        }

        /// <summary>
        /// The mode set for a power source. Unlike the one in effect, it is right as soon as the charger is plugged in
        /// (Windows takes about half a second to switch) and it is not the one Energy saver puts in its place.
        /// </summary>
        internal static Guid GetChosenPowerMode(PowerSource source) => ChosenOr(
            () => (source == PowerSource.OnBattery
                ? NativeMethods.PowerGetUserConfiguredDCPowerMode(out var chosen)
                : NativeMethods.PowerGetUserConfiguredACPowerMode(out chosen), chosen),
            GetModeInEffect);

        private static Guid GetModeInEffect()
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

        internal static Guid ChosenOr(Func<(uint Result, Guid Mode)> chosen, Func<Guid> inEffect)
        {
            try
            {
                var (result, mode) = chosen();
                if (result == 0)
                {
                    return mode;
                }
            }
            catch (EntryPointNotFoundException)
            {
                // Older Windows builds: use the mode in effect for both power sources.
            }

            return inEffect();
        }

        public bool TryRead(PowerSettingId id, out uint value, out string? error)
        {
            var (scheme, subgroup, setting) = (id.Scheme, id.Subgroup, id.Setting);
            var result = id.Source == PowerSource.PluggedIn
                ? NativeMethods.PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out value)
                : NativeMethods.PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out value);
            return Succeeded(result, out error);
        }

        public bool TryWrite(PowerSettingId id, uint value, out string? error)
        {
            var (scheme, subgroup, setting) = (id.Scheme, id.Subgroup, id.Setting);
            var result = id.Source == PowerSource.PluggedIn
                ? NativeMethods.PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, value)
                : NativeMethods.PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, value);
            return Succeeded(result, out error);
        }

        public bool TryActivate(Guid plan, out string? error) =>
            Succeeded(NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref plan), out error);

        public uint? ReadOriginal(PowerSettingId id) => WindowsTweakHistory.ReadPowerSettingOriginal(id);

        public void Record(PowerSettingId id, uint current, uint desired) => WindowsTweakHistory.RecordPowerSetting(id, current, desired);

        public void Confirm(PowerSettingId id, uint written) => WindowsTweakHistory.ConfirmPowerSetting(id, written);

        /// <summary>The full plan name. powercfg prints it in the console code page, which turns some characters into "?".</summary>
        internal static string? ReadPlanName(string planGuid)
        {
            if (!Guid.TryParse(planGuid, out var plan))
            {
                return null;
            }

            uint size = 0;
            _ = NativeMethods.PowerReadFriendlyName(IntPtr.Zero, ref plan, IntPtr.Zero, IntPtr.Zero, null, ref size);
            if (size == 0)
            {
                return null;
            }

            var buffer = new byte[size];
            return NativeMethods.PowerReadFriendlyName(IntPtr.Zero, ref plan, IntPtr.Zero, IntPtr.Zero, buffer, ref size) == 0
                ? Encoding.Unicode.GetString(buffer).TrimEnd('\0')
                : null;
        }

        private static bool Succeeded(uint result, out string? error)
        {
            error = result == 0 ? null : new Win32Exception((int)result).Message;
            return result == 0;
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

            [DllImport("kernel32.dll")]
            internal static extern IntPtr LocalFree(IntPtr memory);

            [DllImport("powrprof.dll")]
            internal static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

            [DllImport("powrprof.dll")]
            internal static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

            [DllImport("powrprof.dll")]
            internal static extern uint PowerGetEffectiveOverlayScheme(out Guid overlayGuid);

            [DllImport("powrprof.dll")]
            internal static extern uint PowerGetUserConfiguredACPowerMode(out Guid powerModeGuid);

            [DllImport("powrprof.dll")]
            internal static extern uint PowerGetUserConfiguredDCPowerMode(out Guid powerModeGuid);

            [DllImport("powrprof.dll")]
            internal static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subgroupGuid, ref Guid settingGuid, out uint valueIndex);

            [DllImport("powrprof.dll")]
            internal static extern uint PowerReadDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subgroupGuid, ref Guid settingGuid, out uint valueIndex);

            [DllImport("powrprof.dll")]
            internal static extern uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subgroupGuid, ref Guid settingGuid, uint valueIndex);

            [DllImport("powrprof.dll")]
            internal static extern uint PowerWriteDCValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid, ref Guid subgroupGuid, ref Guid settingGuid, uint valueIndex);

            [DllImport("powrprof.dll")]
            internal static extern uint PowerReadFriendlyName(IntPtr rootPowerKey, ref Guid schemeGuid, IntPtr subgroupGuid, IntPtr settingGuid, byte[]? buffer, ref uint bufferSize);
        }
    }
}
