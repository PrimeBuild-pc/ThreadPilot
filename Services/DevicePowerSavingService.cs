namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Management;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using Microsoft.Win32;

    /// <summary>Devices that still allow Windows to turn them off, and how many ThreadPilot turned off and can restore.</summary>
    public sealed record DevicePowerState(int Allowed, int Restorable);

    /// <summary>Devices changed, devices that refused and, on restore, devices not connected (their record is kept).</summary>
    public sealed record DevicePowerResult(int Changed, int Failed, int Missing = 0);

    /// <summary>
    /// "Allow the computer to turn off this device to save power" in Device Manager. It is a setting of each device, not of a
    /// power plan: it stays until it is restored.
    /// </summary>
    public interface IDevicePowerSavingService
    {
        Task<DevicePowerState> GetStateAsync();

        /// <summary>Clears the box on every device that has it ticked, and records which ones.</summary>
        Task<DevicePowerResult> DisableAsync();

        /// <summary>Ticks the box again on the recorded devices only.</summary>
        Task<DevicePowerResult> RestoreAsync();
    }

    public sealed class DevicePowerSavingService : IDevicePowerSavingService
    {
        internal const string HistorySection = "DevicePower";

        private readonly ILogger<DevicePowerSavingService> logger;

        public DevicePowerSavingService(ILogger<DevicePowerSavingService> logger) => this.logger = logger;

        /// <summary>Gets the reader of every device with the setting: instance name and whether it is ticked. Tests replace it.</summary>
        internal Func<IReadOnlyDictionary<string, bool>> Read { get; init; } = ReadDevices;

        /// <summary>Gets the writer of one device; tests replace it.</summary>
        internal Action<string, bool> Write { get; init; } = WriteDevice;

        /// <summary>Gets the recorded devices; tests replace the three journal members.</summary>
        internal Func<IReadOnlyList<string>> Recorded { get; init; } = () =>
        {
            using var history = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\ThreadPilot\{HistorySection}\{RegistryTweakHistory.CurrentUserSid}");
            return history?.GetValueNames() ?? [];
        };

        internal Action<string> Record { get; init; } = device =>
        {
            using var history = WindowsTweakHistory.Open(HistorySection);
            history.SetValue(device, 1);
            history.Flush();
        };

        internal Action<string> Forget { get; init; } = device =>
        {
            using var history = WindowsTweakHistory.Open(HistorySection);
            history.DeleteValue(device, throwOnMissingValue: false);
        };

        public Task<DevicePowerState> GetStateAsync() => Task.Run(() =>
            new DevicePowerState(this.Read().Count(device => device.Value), this.Recorded().Count));

        public Task<DevicePowerResult> DisableAsync() => Task.Run(() =>
        {
            var changed = 0;
            var failed = 0;
            foreach (var device in this.Read().Where(device => device.Value).Select(device => device.Key).ToList())
            {
                // Recorded before the change, so a crash in between cannot lose the previous state.
                this.Record(device);
                if (this.TryWrite(device, false))
                {
                    changed++;
                }
                else
                {
                    this.Forget(device);
                    failed++;
                }
            }

            return new DevicePowerResult(changed, failed);
        });

        public Task<DevicePowerResult> RestoreAsync() => Task.Run(() =>
        {
            var changed = 0;
            var failed = 0;
            var missing = 0;
            var devices = new Dictionary<string, bool>(this.Read(), StringComparer.OrdinalIgnoreCase);
            foreach (var device in this.Recorded())
            {
                if (!devices.TryGetValue(device, out var allowed))
                {
                    missing++;
                }
                else if (allowed || this.TryWrite(device, true))
                {
                    this.Forget(device);
                    changed++;
                }
                else
                {
                    failed++;
                }
            }

            return new DevicePowerResult(changed, failed, missing);
        });

        /// <summary>Uninstall: restores one recorded device. False when it is not connected, so nothing could be restored.</summary>
        internal static bool RestoreDevice(string device)
        {
            var devices = new Dictionary<string, bool>(ReadDevices(), StringComparer.OrdinalIgnoreCase);
            if (!devices.TryGetValue(device, out var allowed))
            {
                return false;
            }

            if (!allowed)
            {
                WriteDevice(device, true);
            }

            return true;
        }

        private static ManagementObjectSearcher Searcher() => new(@"root\wmi", "SELECT * FROM MSPower_DeviceEnable");

        private static IReadOnlyDictionary<string, bool> ReadDevices()
        {
            var devices = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            using var searcher = Searcher();
            using var results = searcher.Get();
            foreach (ManagementObject device in results)
            {
                using (device)
                {
                    devices[(string)device["InstanceName"]] = (bool)device["Enable"];
                }
            }

            return devices;
        }

        private static void WriteDevice(string instance, bool allowed)
        {
            using var searcher = Searcher();
            using var results = searcher.Get();
            foreach (ManagementObject device in results)
            {
                using (device)
                {
                    if (!string.Equals((string)device["InstanceName"], instance, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    device["Enable"] = allowed;
                    device.Put();
                    // Asked again with a new query: some network drivers accept the write and keep the old value, and
                    // the written object does not show it.
                    if (ReadDevices()[instance] != allowed)
                    {
                        throw new InvalidOperationException($"Windows kept the previous power setting of {instance}.");
                    }

                    return;
                }
            }

            throw new InvalidOperationException($"Device {instance} is not connected.");
        }

        private bool TryWrite(string device, bool allowed)
        {
            try
            {
                this.Write(device, allowed);
                return true;
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Could not change the power saving of device {Device}", device);
                return false;
            }
        }
    }
}
