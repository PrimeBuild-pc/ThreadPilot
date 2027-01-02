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

        /// <summary>Only in a layout: USB controllers without the mouse, kept off the core of the one that has it.</summary>
        UsbOther,
    }

    /// <summary>Interrupt types a PCI function supports in hardware (DevProp_PciDevice_InterruptType_* in pciprop.h).</summary>
    [System.Flags]
    public enum InterruptSupport
    {
        None = 0,
        LineBased = 1,
        Msi = 2,
        MsiX = 4,
    }

    /// <summary>
    /// A present PCI device and its interrupt settings as read from the registry. MsiCapable means the driver declares the MSI
    /// key; HardwareSupport and HardwareMaxMessages are what the device itself reports, null when Windows does not say.
    /// MsiOffByDriver: MSISupported is 0 and ThreadPilot did not write it.
    /// </summary>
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
        bool AudioInUse = true,
        int ProblemCode = 0,
        string? Service = null,
        InterruptSupport? HardwareSupport = null,
        int? HardwareMaxMessages = null,
        bool MsiOffByDriver = false)
    {
        /// <summary>IrqPolicySpecifiedProcessors: interrupts go only to the CPUs in AssignmentSetOverride.</summary>
        public const int SpecifiedProcessorsPolicy = 4;

        /// <summary>CM_PROB_DISABLED: the device was disabled (Device Manager, pnputil or ThreadPilot).</summary>
        public const int DisabledProblemCode = 22;

        public bool IsDisabled => this.ProblemCode == DisabledProblemCode;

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

    /// <summary>
    /// A present device of the Windows device tree. ContainerId is shared by every function of one physical device.
    /// Null values could not be read, or Windows has none. BootMouse: a USB interface that declares itself a mouse.
    /// </summary>
    public sealed record DeviceNode(string InstanceId, string? ParentId, System.Guid? ClassGuid, System.Guid? ContainerId, string Name, bool BootMouse = false);

    /// <summary>
    /// What is plugged into the USB controllers, by PCI instance ID. Audio: a default playback or recording device and no mouse
    /// or keyboard, with the audio names. Mouse: the controllers with a mouse. MouseShared: those where the mouse and another
    /// device with default audio are together, with the audio names. Empty when anything needed cannot be read.
    /// </summary>
    public sealed record UsbControllerUse(
        IReadOnlyDictionary<string, string> Audio,
        IReadOnlySet<string> Mouse,
        IReadOnlyDictionary<string, string> MouseShared)
    {
        public static UsbControllerUse None { get; } =
            new(new Dictionary<string, string>(), new HashSet<string>(), new Dictionary<string, string>());
    }

    /// <summary>
    /// One device of a suggested layout and whether its affinity already matches. UsbAudio names the default audio devices
    /// that put a USB controller on the audio core, MouseSharedWith those that share the controller of the mouse.
    /// </summary>
    public sealed record InterruptLayoutRow(
        InterruptDevice Device,
        InterruptRole Role,
        int Cpu,
        ulong Mask,
        bool AlreadySet,
        InterruptLayoutSkip? Skip = null,
        string? UsbAudio = null,
        string? MouseSharedWith = null);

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
        MsiNotSupportedByHardware,
        MsiOffByDriver,
        MsiOnlyHardware,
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

    /// <summary>
    /// Interrupt and DPC work of one kernel driver over a trace. Driver is the module base name (e.g. "amdkmdag.sys");
    /// InstanceIds are the present PCI devices whose service is that driver (empty for non-PCI drivers such as ndis.sys).
    /// The longest times are single runs. CpuMilliseconds is the ISR + DPC time on each logical CPU where the driver ran.
    /// </summary>
    public sealed record DriverInterruptLoad(
        string Driver,
        IReadOnlyList<string> InstanceIds,
        long IsrCount,
        long DpcCount,
        double IsrMilliseconds,
        double DpcMilliseconds,
        double LongestIsrMicroseconds,
        double LongestDpcMicroseconds,
        int BusiestCpu,
        IReadOnlyDictionary<int, double>? CpuMilliseconds = null);

    /// <summary>Result of a driver trace: per-driver totals, or why the trace could not run (Drivers is then empty).</summary>
    public sealed record DriverTraceResult(TimeSpan Duration, IReadOnlyList<DriverInterruptLoad> Drivers, string? Error);

    /// <summary>
    /// One round of the core measurement, keyed by the first logical CPU of each physical core: interrupt and DPC time of
    /// drivers the layout cannot move, and how late a 1 ms timer wakes a thread there (median).
    /// </summary>
    public sealed record CoreRound(
        IReadOnlyDictionary<int, double> FixedMicrosecondsPerSecond,
        IReadOnlyDictionary<int, double> WakeMicroseconds);

    /// <summary>The rounds of a core measurement, or why it could not run (Rounds is then empty).</summary>
    public sealed record CoreMeasurement(IReadOnlyList<CoreRound> Rounds, string? Error);

    /// <summary>What the order of the cores in the suggested layout is based on.</summary>
    public enum InterruptLayoutBasis
    {
        /// <summary>No measurement: topology only.</summary>
        Estimated,

        /// <summary>The rounds contradict each other, so the measurement is not used.</summary>
        Unstable,

        Measured,
    }

    public enum InterruptUndoState
    {
        /// <summary>ThreadPilot has changed nothing, or the journal was reset.</summary>
        NoChanges,

        Ready,

        /// <summary>The script is missing or differs from the journal, or the journal cannot be read.</summary>
        OutOfSync,
    }

    public readonly record struct InterruptUndoStatus(InterruptUndoState State, string ScriptPath);

    public enum DeviceControlAction
    {
        Enable,
        Disable,
        Restart,
    }

    /// <summary>Why a device control action is refused; Allowed when it may proceed.</summary>
    public enum DeviceControlGuard
    {
        Allowed,
        StorageController,
        SystemDevice,
        AlreadyInState,
    }

    /// <summary>RestartRequired: Windows applied the change only after a reboot (pnputil exit code 3010).</summary>
    public sealed record DeviceControlResult(bool Success, bool RestartRequired, string? Error)
    {
        public static DeviceControlResult Ok { get; } = new(true, false, null);

        /// <summary>Gets the devices that could not restart live and wait for Windows.</summary>
        public IReadOnlyList<string> PendingInstanceIds { get; init; } = [];
    }
}
