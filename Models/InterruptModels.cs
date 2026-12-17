namespace ThreadPilot.Models
{
    using System.Collections.Generic;

    /// <summary>Load of one logical CPU over a short sample: busy share, interrupt + DPC share, interrupts per second.</summary>
    public sealed record CpuInterruptLoad(int Cpu, double BusyPercent, double InterruptDpcPercent, double InterruptsPerSecond);

    /// <summary>The core that carries most of the driver work, when one stands out.</summary>
    public sealed record InterruptHotCore(int Cpu, double InterruptDpcPercent, double AverageInterruptDpcPercent);

    public enum InterruptRole
    {
        Gpu,
        Usb,
        Network,
        Audio,
    }

    /// <summary>A present PCI device and its interrupt settings as read from the registry.</summary>
    public sealed record InterruptDevice(
        string InstanceId,
        string Name,
        string DeviceClass,
        bool Working,
        bool MsiCapable,
        bool MsiEnabled,
        int? MessageLimit,
        int Policy,
        ulong AffinityMask,
        bool IsHdAudio = false,
        int? Bus = null,
        int? Address = null,
        bool? NetConnected = null,
        bool AudioInUse = true)
    {
        /// <summary>IrqPolicySpecifiedProcessors: interrupts go only to the CPUs in AssignmentSetOverride.</summary>
        public const int SpecifiedProcessorsPolicy = 4;

        /// <summary>IrqPolicySpreadMessagesAcrossAllProcessors, set by storage INFs; never overridden.</summary>
        public const int SpreadMessagesPolicy = 5;

        public bool HasAffinity => this.Policy == SpecifiedProcessorsPolicy && this.AffinityMask != 0;
    }

    /// <summary>RSS standard keywords of a network adapter, from its class key (null = keyword not exposed by the driver).</summary>
    public sealed record NetworkRssInfo(
        string InstanceId,
        string AdapterName,
        string ClassKeyPath,
        bool Connected,
        bool? Enabled,
        int? BaseProcessor,
        int? MaxProcessors,
        int? BaseProcessorMin,
        int? BaseProcessorMax);

    public enum InterruptLayoutSkip
    {
        Disabled,
        NetworkDisconnected,
        GpuAudio,
        AudioUnused,
    }

    /// <summary>One device of a suggested layout and whether its affinity already matches.</summary>
    public sealed record InterruptLayoutRow(
        InterruptDevice Device,
        InterruptRole Role,
        int Cpu,
        ulong Mask,
        bool AlreadySet,
        InterruptLayoutSkip? Skip = null);

    /// <summary>Why a write is refused; Allowed when it may proceed.</summary>
    public enum InterruptGuardResult
    {
        Allowed,
        StorageController,
        SpreadPolicyFromDriver,
        EmptyMask,
        MaskOutsideProcessors,
        MultipleProcessorGroups,
        DeviceNotWorking,
        NetworkWithoutLink,
        MsiNotExposedByDriver,
    }

    /// <summary>A device whose interrupt cores overlap the cores given to the running game.</summary>
    public sealed record InterruptGameConflict(InterruptDevice Device, ulong OverlapMask);

    /// <summary>A requested change for one device. AffinityMask 0 resets the affinity to the driver default.</summary>
    public sealed record InterruptChange(InterruptDevice Device, ulong? AffinityMask, bool? EnableMsi);

    /// <summary>A requested RSS change for one adapter.</summary>
    public sealed record RssChange(NetworkRssInfo Adapter, int BaseProcessor, int? MaxProcessors);

    public sealed record InterruptWriteResult(bool Success, IReadOnlyList<string> Failures)
    {
        public static InterruptWriteResult Ok { get; } = new(true, []);
    }
}
