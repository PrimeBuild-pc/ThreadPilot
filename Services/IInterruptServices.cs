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
        /// USB controllers (by PCI instance ID) that carry a default playback or recording device and no mouse or keyboard,
        /// with the names of those audio devices. Empty when anything needed cannot be read.
        /// </summary>
        Task<IReadOnlyDictionary<string, string>> GetUsbAudioControllersAsync(CancellationToken cancellationToken = default);
    }

    /// <summary>Write side: every value goes through RegistryTweakHistory, so it can be restored.</summary>
    public interface IInterruptTweakService
    {
        /// <summary>Gets a value indicating whether ThreadPilot wrote interrupt values since the last Windows start.</summary>
        bool RestartPending { get; }

        Task<InterruptWriteResult> ApplyAsync(IReadOnlyList<InterruptChange> changes);

        Task<InterruptWriteResult> ApplyRssAsync(IReadOnlyList<RssChange> changes);

        /// <summary>Puts back the original values of the given devices (PCI instance IDs or RSS adapter instance IDs).</summary>
        Task<InterruptWriteResult> RestoreAsync(IReadOnlyCollection<string> instanceIds);

        Task<InterruptWriteResult> RestoreAllAsync();

        /// <summary>Instance IDs with interrupt or RSS values written by ThreadPilot and still in place.</summary>
        IReadOnlyCollection<string> GetManagedInstanceIds();

        /// <summary>Instance IDs with at least one ThreadPilot value that is no longer in the registry, whoever changed it.</summary>
        IReadOnlyCollection<string> GetResetInstanceIds();

        /// <summary>
        /// Writes again the affinity, MSI and RSS values ThreadPilot had written and that were changed since. The originals
        /// stay as recorded. What is no longer valid on this PC is left alone and listed in Failures; Success tells whether
        /// anything was written.
        /// </summary>
        Task<InterruptWriteResult> ReapplyAsync(IReadOnlyList<InterruptDevice> devices, IReadOnlyList<NetworkRssInfo> adapters);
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
