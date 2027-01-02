namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Management;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Logging.Abstractions;
    using Microsoft.Win32;
    using ThreadPilot.Models;
    using ThreadPilot.Services.Abstractions;
    using ThreadPilot.Helpers;

    /// <summary>Current Configuration Manager problem code of a device, behind a seam so the service is tested without touching devices.</summary>
    internal interface IDeviceStateReader
    {
        /// <summary>The device's ConfigManagerErrorCode (22 = disabled), or null when the device is not present.</summary>
        int? GetProblemCode(string instanceId);
    }

    internal sealed class WmiDeviceStateReader : IDeviceStateReader
    {
        public int? GetProblemCode(string instanceId)
        {
            var escaped = instanceId.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("'", @"\'", StringComparison.Ordinal);
            using var searcher = new ManagementObjectSearcher($"SELECT ConfigManagerErrorCode FROM Win32_PnPEntity WHERE DeviceID = '{escaped}'");
            using var results = searcher.Get();
            foreach (ManagementBaseObject device in results)
            {
                using (device)
                {
                    using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{instanceId}");
                    return EffectiveProblemCode(
                        (int)Convert.ToUInt32(device["ConfigManagerErrorCode"] ?? 0u, CultureInfo.InvariantCulture),
                        key?.GetValue("ConfigFlags"));
                }
            }

            return null;
        }

        /// <summary>A disable that waits for a restart does not report code 22 yet, but CONFIGFLAG_DISABLED (bit 0) is already set.</summary>
        internal static int EffectiveProblemCode(int problemCode, object? configFlags) =>
            configFlags is int flags && (flags & 1) != 0 ? InterruptDevice.DisabledProblemCode : problemCode;
    }

    /// <summary>Enables, disables and restarts devices through pnputil and remembers which ones ThreadPilot disabled.</summary>
    public sealed class DeviceControlService : IDeviceControlService
    {
        internal const int RebootRequiredExitCode = 3010;

        // Restarting a GPU or a USB controller with many children can take several seconds; pnputil waits for it.
        internal static readonly TimeSpan PnpUtilTimeout = TimeSpan.FromSeconds(60);

        internal static readonly string PnpUtilPath = Path.Combine(Environment.SystemDirectory, "pnputil.exe");

        private const int MaxOutputLength = 400;

        private readonly ILogger<DeviceControlService> logger;
        private readonly Func<bool> isAdministrator;
        private readonly IProcessRunner processRunner;
        private readonly IDeviceStateReader stateReader;
        private readonly string statePath;
        private readonly SemaphoreSlim gate = new(1, 1);

        public DeviceControlService(ILogger<DeviceControlService> logger, IElevationService elevationService, IProcessRunner processRunner)
            : this(logger, elevationService.IsRunningAsAdministrator, processRunner, new WmiDeviceStateReader(), DefaultStatePath)
        {
        }

        internal DeviceControlService(
            ILogger<DeviceControlService> logger,
            Func<bool> isAdministrator,
            IProcessRunner processRunner,
            IDeviceStateReader stateReader,
            string statePath)
        {
            this.logger = logger;
            this.isAdministrator = isAdministrator;
            this.processRunner = processRunner;
            this.stateReader = stateReader;
            this.statePath = statePath;
        }

        internal static string DefaultStatePath => Path.Combine(StoragePaths.AppDataRoot, "disabled_devices.json");

        public DeviceControlGuard Check(InterruptDevice device, DeviceControlAction action)
        {
            // The boot disk may sit behind any storage controller.
            if (device.DeviceClass.Equals("SCSIAdapter", StringComparison.OrdinalIgnoreCase)
                || device.DeviceClass.Equals("HDC", StringComparison.OrdinalIgnoreCase))
            {
                return DeviceControlGuard.StorageController;
            }

            if (device.DeviceClass.Equals("System", StringComparison.OrdinalIgnoreCase))
            {
                return DeviceControlGuard.SystemDevice;
            }

            return action switch
            {
                DeviceControlAction.Disable when device.IsDisabled => DeviceControlGuard.AlreadyInState,
                DeviceControlAction.Enable when !device.IsDisabled => DeviceControlGuard.AlreadyInState,

                // shortcut: a non-working device is reported as AlreadyInState, the contract has no NotWorking guard.
                DeviceControlAction.Restart when device.IsDisabled || !device.Working => DeviceControlGuard.AlreadyInState,
                _ => DeviceControlGuard.Allowed,
            };
        }

        public async Task<DeviceControlResult> SetEnabledAsync(InterruptDevice device, bool enabled)
        {
            if (!this.isAdministrator())
            {
                return NotAdministrator();
            }

            var action = enabled ? DeviceControlAction.Enable : DeviceControlAction.Disable;
            var guard = this.Check(device, action);
            if (guard != DeviceControlGuard.Allowed)
            {
                return Refused(device, action, guard);
            }

            await this.gate.WaitAsync().ConfigureAwait(false);
            try
            {
                // Remembered before pnputil runs: a crash or a timeout after the device went off must not lose it.
                var remembered = this.LoadState();
                if (!enabled && remembered.Add(device.InstanceId))
                {
                    this.SaveState(remembered);
                }

                var result = await this.RunAsync(enabled ? "/enable-device" : "/disable-device", device.InstanceId, device.Name).ConfigureAwait(false);
                if (enabled && result.Success && remembered.Remove(device.InstanceId))
                {
                    this.SaveState(remembered);
                }
                else if (!enabled && !result.Success)
                {
                    this.StillDisabled(); // forgets the device if it is still enabled
                }

                return result;
            }
            finally
            {
                this.gate.Release();
            }
        }

        public async Task<DeviceControlResult> RestartAsync(IReadOnlyList<InterruptDevice> devices)
        {
            if (!this.isAdministrator())
            {
                return NotAdministrator();
            }

            await this.gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var restarted = new List<string>();
                var pending = new List<string>();
                var restartRequired = false;
                foreach (var device in devices)
                {
                    var guard = this.Check(device, DeviceControlAction.Restart);
                    var result = guard == DeviceControlGuard.Allowed
                        ? await this.RunAsync("/restart-device", device.InstanceId, device.Name).ConfigureAwait(false)
                        : Refused(device, DeviceControlAction.Restart, guard);
                    if (!result.Success)
                    {
                        var done = restarted.Count == 0 ? UiText.Text("Msg_DeviceControl_NoDeviceWasRestarted", "No device was restarted.") : UiText.Text("Msg_DeviceControl_Restarted", "Restarted: {0}.", string.Join(", ", restarted));
                        return new DeviceControlResult(false, restartRequired, $"{done} Stopped at {device.Name}: {result.Error}") { PendingInstanceIds = pending };
                    }

                    restartRequired |= result.RestartRequired;
                    if (result.RestartRequired)
                    {
                        pending.Add(device.InstanceId);
                    }

                    restarted.Add(device.Name);
                }

                return new DeviceControlResult(true, restartRequired, null) { PendingInstanceIds = pending };
            }
            finally
            {
                this.gate.Release();
            }
        }

        /// <summary>Instance IDs ThreadPilot disabled that are still disabled (reads WMI synchronously).</summary>
        internal IReadOnlyCollection<string> GetDisabledByThreadPilot()
        {
            this.gate.Wait();
            try
            {
                return this.StillDisabled();
            }
            finally
            {
                this.gate.Release();
            }
        }

        public async Task<DeviceControlResult> EnableAllDisabledByThreadPilotAsync()
        {
            if (!this.isAdministrator())
            {
                return NotAdministrator();
            }

            await this.gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var failures = new List<string>();
                var restartRequired = false;
                var stillDisabled = this.StillDisabled();
                var remembered = this.LoadState();
                foreach (var id in stillDisabled)
                {
                    var result = await this.RunAsync("/enable-device", id, id).ConfigureAwait(false);
                    if (result.Success)
                    {
                        remembered.Remove(id);
                        restartRequired |= result.RestartRequired;
                    }
                    else
                    {
                        failures.Add(result.Error!);
                    }
                }

                this.SaveState(remembered);
                return failures.Count == 0
                    ? new DeviceControlResult(true, restartRequired, null)
                    : new DeviceControlResult(false, restartRequired, string.Join(Environment.NewLine, failures));
            }
            finally
            {
                this.gate.Release();
            }
        }

        /// <summary>Uninstall path: enables again what ThreadPilot disabled; a failure keeps the list and is reported as a residual.</summary>
        internal static void EnableAllForUninstall(List<string> failures)
        {
            if (!File.Exists(DefaultStatePath))
            {
                return;
            }

            // The uninstaller restores registry changes in HKLM, so it already runs elevated; pnputil reports access denied otherwise.
            var service = new DeviceControlService(
                NullLogger<DeviceControlService>.Instance, () => true, new SystemProcessRunner(), new WmiDeviceStateReader(), DefaultStatePath);
            var result = Task.Run(service.EnableAllDisabledByThreadPilotAsync).GetAwaiter().GetResult();
            if (!result.Success)
            {
                failures.Add(UiText.Text("Msg_DeviceControl_DevicesDisabledByThreadpilot", "Devices disabled by ThreadPilot: {0}", result.Error));
            }
        }

        internal static DeviceControlResult MapExitCode(ProcessRunResult run, string action, string deviceName) => run.ExitCode switch
        {
            0 => DeviceControlResult.Ok,
            RebootRequiredExitCode => new DeviceControlResult(true, true, null),
            _ => new DeviceControlResult(false, false, $"pnputil {action} failed for {deviceName} (exit code {run.ExitCode}): {Trim(run)}"),
        };

        private static string Trim(ProcessRunResult run)
        {
            var text = string.Join(" ", (run.StandardOutput + "\n" + run.StandardError)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            return text.Length <= MaxOutputLength ? text : text[..MaxOutputLength] + "...";
        }

        private static DeviceControlResult NotAdministrator() =>
            new(false, false, UiText.Text("Msg_DeviceControl_ThreadpilotMustRunAsAdministrator", "ThreadPilot must run as administrator to enable, disable or restart devices."));

        private static DeviceControlResult Refused(InterruptDevice device, DeviceControlAction action, DeviceControlGuard guard) =>
            new(false, false, guard switch
            {
                DeviceControlGuard.StorageController => UiText.Text("Msg_DeviceControl_IsAStorageControllerThe", "{0} is a storage controller: the system disk may depend on it.", device.Name),
                DeviceControlGuard.SystemDevice => UiText.Text("Msg_DeviceControl_IsASystemDeviceBridge", "{0} is a system device (bridge, root port or bus controller).", device.Name),
                _ when action == DeviceControlAction.Restart => UiText.Text("Msg_DeviceControl_CanBeRestartedOnlyWhile", "{0} can be restarted only while it is enabled and working.", device.Name),
                _ => UiText.Text("Msg_DeviceControl_IsAlready", "{0} is already {1}.", device.Name, (action == DeviceControlAction.Enable ? "enabled" : "disabled")),
            });

        private async Task<DeviceControlResult> RunAsync(string action, string instanceId, string deviceName)
        {
            this.logger.LogInformation("pnputil {Action} {InstanceId}", action, instanceId);
            var run = await this.processRunner.RunAsync(PnpUtilPath, [action, instanceId], PnpUtilTimeout).ConfigureAwait(false);
            var result = MapExitCode(run, action, deviceName);
            if (!result.Success)
            {
                this.logger.LogWarning("{Error}", result.Error);
            }

            return result;
        }

        /// <summary>Remembered devices still disabled; entries enabled since (by anyone) are forgotten, absent devices are kept.</summary>
        private IReadOnlyCollection<string> StillDisabled()
        {
            var remembered = this.LoadState();
            var stillDisabled = new List<string>();
            var forgotten = false;
            foreach (var id in remembered.ToList())
            {
                int? problem;
                try
                {
                    problem = this.stateReader.GetProblemCode(id);
                }
                catch (Exception ex)
                {
                    this.logger.LogWarning(ex, "Could not read the state of {InstanceId}", id);
                    continue;
                }

                if (problem == InterruptDevice.DisabledProblemCode)
                {
                    stillDisabled.Add(id);
                }
                else if (problem != null)
                {
                    forgotten |= remembered.Remove(id);
                }
            }

            if (forgotten)
            {
                this.SaveState(remembered);
            }

            return stillDisabled;
        }

        private HashSet<string> LoadState()
        {
            try
            {
                if (File.Exists(this.statePath))
                {
                    var ids = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(this.statePath));
                    return new HashSet<string>(ids ?? [], StringComparer.OrdinalIgnoreCase);
                }
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Could not read the list of devices disabled by ThreadPilot");
            }

            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        private void SaveState(HashSet<string> ids)
        {
            try
            {
                if (ids.Count == 0)
                {
                    File.Delete(this.statePath);
                    return;
                }

                var json = JsonSerializer.Serialize(ids.OrderBy(id => id, StringComparer.OrdinalIgnoreCase));
                Task.Run(() => AtomicFileWriter.WriteAllTextAsync(this.statePath, json)).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                // The device change goes on; only "Restore all" loses track of it.
                this.logger.LogWarning(ex, "Could not save the list of devices disabled by ThreadPilot");
            }
        }
    }
}
