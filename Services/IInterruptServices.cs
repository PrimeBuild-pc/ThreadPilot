namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using ThreadPilot.Models;

    /// <summary>Read side of the Interrupts and latency page: per-CPU driver load, PCI devices, RSS.</summary>
    public interface IInterruptDiagnosticsService
    {
        Task<IReadOnlyList<CpuInterruptLoad>> SampleLoadAsync(TimeSpan duration, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<InterruptDevice>> GetDevicesAsync(CancellationToken cancellationToken = default);

        Task<IReadOnlyList<NetworkRssInfo>> GetNetworkRssAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Which USB controllers carry the mouse and the default playback and recording devices.
        /// Empty when anything needed cannot be read.
        /// </summary>
        Task<UsbControllerUse> GetUsbControllerUseAsync(CancellationToken cancellationToken = default);
    }

    /// <summary>Write side: every value goes through RegistryTweakHistory, so it can be restored.</summary>
    public interface IInterruptTweakService
    {
        /// <summary>Gets a value indicating whether ThreadPilot wrote interrupt values since the last Windows start.</summary>
        bool RestartPending { get; }

        Task<InterruptWriteResult> ApplyAsync(IReadOnlyList<InterruptChange> changes);

        Task<InterruptWriteResult> ApplyRssAsync(IReadOnlyList<RssChange> changes);

        /// <summary>Puts back the original interrupt values of the given devices; their RSS values stay.</summary>
        Task<InterruptWriteResult> RestoreAsync(IReadOnlyCollection<string> instanceIds);

        /// <summary>Puts back the original RSS values of the given network adapters; their interrupt values stay.</summary>
        Task<InterruptWriteResult> RestoreRssAsync(IReadOnlyCollection<string> instanceIds);

        Task<InterruptWriteResult> RestoreAllAsync();

        /// <summary>Instance IDs with interrupt values written by ThreadPilot and still in place.</summary>
        IReadOnlyCollection<string> GetManagedInstanceIds();

        /// <summary>Instance IDs of network adapters with RSS values written by ThreadPilot and still in place.</summary>
        IReadOnlyCollection<string> GetManagedRssInstanceIds();

        /// <summary>Instance IDs with at least one ThreadPilot value that is no longer in the registry, whoever changed it.</summary>
        IReadOnlyCollection<string> GetResetInstanceIds();

        /// <summary>
        /// Devices whose written values are not in the registry any more, with the likely cause. Also records the driver
        /// of the devices that are still as written. Reads the registry only; does not need the Interrupts page.
        /// </summary>
        IReadOnlyList<InterruptDrift> CheckDrift();

        /// <summary>
        /// Remembers the answer about these drifts: no further notification, and with hidden no banner either, for
        /// period (null: until the values change again). Changes nothing in Windows.
        /// </summary>
        void SetDriftDecision(IReadOnlyList<InterruptDrift> drifts, bool hidden, TimeSpan? period);

        /// <summary>
        /// Writes again the affinity, MSI and RSS values ThreadPilot had written and that were changed since. The originals
        /// stay as recorded. What is no longer valid on this PC is left alone and listed in Failures; Success tells whether
        /// anything was written.
        /// </summary>
        Task<InterruptWriteResult> ReapplyAsync(IReadOnlyList<InterruptDevice> devices, IReadOnlyList<NetworkRssInfo> adapters);

        /// <summary>
        /// Whether the standalone undo script matches the journal of original values. Creates both when an earlier version
        /// of ThreadPilot made changes and they do not exist yet.
        /// </summary>
        InterruptUndoStatus GetUndoStatus();

        /// <summary>Writes the undo script again from the journal.</summary>
        Task<InterruptWriteResult> RegenerateUndoScriptAsync();

        /// <summary>Forgets the recorded originals: the values in place at the next change become the originals.</summary>
        Task<InterruptWriteResult> ResetUndoJournalAsync();
    }

    /// <summary>
    /// Kernel ETW trace of ISR and DPC events over a short window, attributed to drivers (what LatencyMon shows).
    /// Runs only when the user asks for a measurement; needs administrator rights.
    /// </summary>
    public interface IDriverInterruptTracer
    {
        Task<DriverTraceResult> TraceAsync(TimeSpan duration, CancellationToken cancellationToken = default);
    }

    /// <summary>Enable, disable and restart PCI devices; devices disabled by ThreadPilot are remembered for Restore all.</summary>
    public interface IDeviceControlService
    {
        DeviceControlGuard Check(InterruptDevice device, DeviceControlAction action);

        Task<DeviceControlResult> SetEnabledAsync(InterruptDevice device, bool enabled);

        /// <summary>Restarts the devices so new interrupt settings apply without rebooting Windows.</summary>
        Task<DeviceControlResult> RestartAsync(IReadOnlyList<InterruptDevice> devices);

        /// <summary>Enables again every device ThreadPilot disabled.</summary>
        Task<DeviceControlResult> EnableAllDisabledByThreadPilotAsync();
    }

    public interface ICoreLatencyMeter
    {
        /// <summary>Two rounds over the cores the suggested layout can use, about 25 seconds on 8 cores. Changes no PC setting.</summary>
        Task<CoreMeasurement> MeasureAsync(CpuTopologySnapshot topology, ulong gameMask, CancellationToken cancellationToken = default);
    }
}
