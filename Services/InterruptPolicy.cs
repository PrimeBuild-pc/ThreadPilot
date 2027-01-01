namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.RegularExpressions;
    using ThreadPilot.Models;

    /// <summary>
    /// Pure interrupt rules: write guards, suggested layout, game conflicts, RSS base and the hot-core verdict.
    /// No registry or Win32 access here, so every rule is unit tested with fake topologies.
    /// </summary>
    public static class InterruptPolicy
    {
        // Up to this many physical cores, network and audio share one core so the game keeps the rest.
        private const int SharedNetworkAudioMaxCores = 6;

        private const int MinimumLayoutCores = 3;

        // A fifth core for the USB controllers without the mouse only when at least one more stays free of interrupts.
        private const int SeparateUsbMinimumCores = 6;

        // Microsoft: "DPCs should not run longer than 100 microseconds and ISRs should not run longer than 25 microseconds".
        // https://learn.microsoft.com/windows-hardware/drivers/devtest/example-15--measuring-dpc-isr-time
        private const double DpcGuidanceMicroseconds = 100;
        private const double IsrGuidanceMicroseconds = 25;

        private const double HotCoreAverageFactor = 2.0;

        private const double HotCoreMinimumPercent = 1.0;

        // Differences up to these are noise. On an idle Ryzen 5800X3D two rounds differed on the same core by up to 185 µs/s
        // of fixed driver time and 8 µs of wake-up; 500 µs/s is 0.05% of a core.
        private const double FixedLoadNoiseFloor = 500;
        private const double WakeNoiseFloor = 20;

        // Not tied to a PCI device, but known to stay: the kernel itself and the port driver of storage controllers.
        private static readonly string[] FixedDrivers = ["ntoskrnl.exe", "storport.sys"];

        private const string DeviceTreeRoot = @"HTREE\ROOT\0";

        private const string AudioEndpointPrefix = @"SWD\MMDEVAPI\";

        private static readonly Guid KeyboardClass = new("4d36e96b-e325-11ce-bfc1-08002be10318");

        private static readonly Guid MouseClass = new("4d36e96f-e325-11ce-bfc1-08002be10318");

        // Devices built into the PC share this container, so it does not identify one physical device.
        private static readonly Guid BuiltInContainer = new("00000000-0000-0000-ffff-ffffffffffff");

        /// <summary>Whether one DPC or ISR of the driver ran longer than Microsoft recommends. On another core it would run as long.</summary>
        public static bool ExceedsDurationGuidance(DriverInterruptLoad driver)
        {
            ArgumentNullException.ThrowIfNull(driver);

            return driver.LongestDpcMicroseconds > DpcGuidanceMicroseconds || driver.LongestIsrMicroseconds > IsrGuidanceMicroseconds;
        }

        /// <summary>Whether a mask may be written for this device on this topology.</summary>
        public static InterruptGuardResult CheckAffinity(InterruptDevice device, ulong mask, CpuTopologySnapshot topology)
        {
            ArgumentNullException.ThrowIfNull(device);
            ArgumentNullException.ThrowIfNull(topology);

            if (IsStorage(device))
            {
                return InterruptGuardResult.StorageController;
            }

            if (device.Policy == InterruptDevice.SpreadMessagesPolicy)
            {
                return InterruptGuardResult.SpreadPolicyFromDriver;
            }

            if (!device.Working)
            {
                return InterruptGuardResult.DeviceNotWorking;
            }

            if (device.NetConnected == false)
            {
                return InterruptGuardResult.NetworkWithoutLink;
            }

            // Mask 0 removes the override: back to the driver default, valid on any topology.
            if (mask == 0)
            {
                return InterruptGuardResult.Allowed;
            }

            // AssignmentSetOverride is one KAFFINITY: it cannot name CPUs of other processor groups.
            if (topology.LogicalProcessors.Select(processor => processor.Group).Distinct().Count() > 1)
            {
                return InterruptGuardResult.MultipleProcessorGroups;
            }

            var valid = topology.LogicalProcessors
                .Where(processor => processor.Group == 0 && processor.LogicalProcessorNumber < 64)
                .Aggregate(0UL, (bits, processor) => bits | (1UL << processor.LogicalProcessorNumber));
            return (mask & ~valid) != 0 ? InterruptGuardResult.MaskOutsideProcessors : InterruptGuardResult.Allowed;
        }

        /// <summary>Whether MSI may be switched on or off for this device. Turning it off needs line-based interrupts to fall back to.</summary>
        public static InterruptGuardResult CheckMsi(InterruptDevice device, bool enable)
        {
            ArgumentNullException.ThrowIfNull(device);

            if (IsStorage(device))
            {
                return InterruptGuardResult.StorageController;
            }

            if (!device.MsiCapable)
            {
                return InterruptGuardResult.MsiNotExposedByDriver;
            }

            if (!device.Working)
            {
                return InterruptGuardResult.DeviceNotWorking;
            }

            // Unknown capability (null) leaves the decision to the registry key above.
            if (enable && device.HardwareSupport is { } support && (support & (InterruptSupport.Msi | InterruptSupport.MsiX)) == 0)
            {
                return InterruptGuardResult.MsiNotSupportedByHardware;
            }

            // MSI or MSI-X without line-based interrupts: with MSI off the device would have no interrupt at all.
            if (!enable && device.HardwareSupport is { } types && types != InterruptSupport.None && (types & InterruptSupport.LineBased) == 0)
            {
                return InterruptGuardResult.MsiOnlyHardware;
            }

            return enable && device.MsiOffByDriver ? InterruptGuardResult.MsiOffByDriver : InterruptGuardResult.Allowed;
        }

        public static InterruptRole? RoleOf(InterruptDevice device)
        {
            ArgumentNullException.ThrowIfNull(device);

            return device.IsHdAudio ? InterruptRole.Audio : device.DeviceClass switch
            {
                "Display" => InterruptRole.Gpu,
                "USB" => InterruptRole.Usb,
                "Net" => InterruptRole.Network,
                "MEDIA" => InterruptRole.Audio,
                _ => null,
            };
        }

        /// <summary>
        /// Suggested one-core-per-role layout, never CPU 0, outside gameMask, non-V-Cache CCD on asymmetric parts.
        /// With usb (see FindUsbControllerUse) the controllers with audio only get the audio core, and the one with the mouse
        /// does not share the USB core with the others when enough cores are left.
        /// A usable measurement (see BasisOf) only changes the order of the cores those rules leave. A role that is already on
        /// a core as good as the suggested one stays there.
        /// </summary>
        public static IReadOnlyList<InterruptLayoutRow> PlanLayout(
            CpuTopologySnapshot topology,
            IReadOnlyList<InterruptDevice> devices,
            ulong gameMask,
            UsbControllerUse? usb = null,
            CoreMeasurement? measurement = null)
        {
            ArgumentNullException.ThrowIfNull(topology);
            ArgumentNullException.ThrowIfNull(devices);

            var placed = new List<(InterruptDevice Device, InterruptRole Role, InterruptLayoutSkip? Skip, string? AudioNames)>();
            bool HasMouse(InterruptDevice device) => usb?.Mouse.Contains(device.InstanceId) == true;
            var mouseKnown = devices.Any(device => device.Working && HasMouse(device));
            foreach (var device in devices)
            {
                // A spread policy from the INF is kept (CheckAffinity refuses it), so it never enters the layout.
                if (RoleOf(device) is not { } role || device.Policy == InterruptDevice.SpreadMessagesPolicy)
                {
                    continue;
                }

                string? audioNames = null;
                if (role == InterruptRole.Usb && usb?.Audio.TryGetValue(device.InstanceId, out audioNames) == true)
                {
                    role = InterruptRole.Audio;
                }
                else if (role == InterruptRole.Usb && mouseKnown && !HasMouse(device))
                {
                    role = InterruptRole.UsbOther;
                }

                var skip = !device.Working ? InterruptLayoutSkip.Disabled
                    : role == InterruptRole.Network && device.NetConnected == false ? InterruptLayoutSkip.NetworkDisconnected
                    : role == InterruptRole.Audio && audioNames == null ? AudioSkip(device, devices)
                    : null;
                placed.Add((device, role, skip, audioNames));
            }

            var separateUsb = placed.Any(row => row.Role == InterruptRole.UsbOther && row.Skip == null)
                && LayoutCandidates(topology, gameMask).Count >= SeparateUsbMinimumCores;
            if (!separateUsb)
            {
                placed = placed.Select(row => row.Role == InterruptRole.UsbOther ? row with { Role = InterruptRole.Usb } : row).ToList();
            }

            // The mask a role is on now, when every device with a fixed core agrees.
            var current = placed
                .Where(row => row.Skip == null && row.Device.HasAffinity)
                .GroupBy(row => row.Role)
                .Where(group => group.Select(row => row.Device.AffinityMask).Distinct().Count() == 1)
                .ToDictionary(group => group.Key, group => group.First().Device.AffinityMask);
            if (PlanCores(topology, gameMask, measurement, current, separateUsb) is not { } cpuByRole)
            {
                return [];
            }

            return placed
                .Select(row => new InterruptLayoutRow(
                    row.Device,
                    row.Role,
                    cpuByRole[row.Role],
                    1UL << cpuByRole[row.Role],
                    row.Skip == null && row.Device.HasAffinity && row.Device.AffinityMask == 1UL << cpuByRole[row.Role],
                    row.Skip,
                    row.AudioNames,
                    usb?.MouseShared.GetValueOrDefault(row.Device.InstanceId)))
                .ToList();
        }

        /// <summary>Whether a measurement can order the cores: two rounds with a value for each one that rank them the same way.</summary>
        public static InterruptLayoutBasis BasisOf(CpuTopologySnapshot topology, ulong gameMask, CoreMeasurement? measurement)
        {
            var cpus = LayoutCandidates(topology, gameMask);
            if (measurement == null || measurement.Rounds.Count < 2 || measurement.Rounds.Any(round =>
                cpus.Any(cpu => !round.FixedMicrosecondsPerSecond.ContainsKey(cpu) || !round.WakeMicroseconds.ContainsKey(cpu))))
            {
                return InterruptLayoutBasis.Estimated;
            }

            var levels = measurement.Rounds.Select(round => MeasuredLevels(cpus, round)).ToList();
            return levels.All(round => cpus.All(cpu => round[cpu] == levels[0][cpu])) ? InterruptLayoutBasis.Measured : InterruptLayoutBasis.Unstable;
        }

        /// <summary>
        /// PCI controllers with a mouse, or with a default audio endpoint on a USB device below them. An endpoint and its USB device share the container ID. A keyboard in that container is the media
        /// keys of the headset, not input; a mouse is, because keyboards with a sound card declare one.
        /// Anything unreadable that could be an input device counts as one, and gives no result at all when its place is unknown.
        /// </summary>
        public static UsbControllerUse FindUsbControllerUse(
            IReadOnlyList<DeviceNode>? nodes,
            IReadOnlyList<string>? defaultAudioIds)
        {
            if (nodes == null)
            {
                return UsbControllerUse.None;
            }

            var byId = new Dictionary<string, DeviceNode>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in nodes)
            {
                byId.TryAdd(node.InstanceId, node);
            }

            var endpoints = (defaultAudioIds ?? [])
                .Select(id => byId.GetValueOrDefault(AudioEndpointPrefix + id))
                .OfType<DeviceNode>()
                .Where(endpoint => endpoint.ContainerId is { } container && container != Guid.Empty && container != BuiltInContainer)
                .ToList();

            var mice = new List<(string Controller, bool Boot, bool Separate)>();
            var withUnknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var withInput = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var audio = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in nodes)
            {
                var ofNode = endpoints.Where(endpoint => endpoint.ContainerId == node.ContainerId).ToList();
                var couldBeInput = node.ClassGuid is not { } value
                    || value == MouseClass
                    || (value == KeyboardClass && ofNode.Count == 0);
                var isUsbAudio = ofNode.Count > 0 && node.InstanceId.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase);
                if (!couldBeInput && !isUsbAudio)
                {
                    continue;
                }

                var (complete, controller) = FindPciAncestor(node, byId);
                if (couldBeInput && !complete)
                {
                    return UsbControllerUse.None;
                }

                if (controller == null)
                {
                    continue;
                }

                if (couldBeInput)
                {
                    withInput.Add(controller);
                    if (node.ClassGuid == null)
                    {
                        withUnknown.Add(controller);
                    }
                    else if (node.ClassGuid == MouseClass)
                    {
                        // The mouse part of the audio device itself (a keyboard with a sound card) cannot be plugged in elsewhere.
                        mice.Add((controller, node.ParentId is { } id && byId.GetValueOrDefault(id)?.BootMouse == true, ofNode.Count == 0));
                    }
                }

                if (isUsbAudio)
                {
                    if (!audio.TryGetValue(controller, out var names))
                    {
                        audio[controller] = names = [];
                    }

                    names.AddRange(ofNode.Select(endpoint => endpoint.Name).Except(names));
                }
            }

            Dictionary<string, string> AudioOn(Func<string, bool> controller) => audio
                .Where(entry => controller(entry.Key))
                .ToDictionary(entry => entry.Key, entry => string.Join(", ", entry.Value), StringComparer.OrdinalIgnoreCase);

            // Many gaming keyboards add a mouse function. Real mice normally declare the boot protocol, so with one of those the rest is ignored.
            if (mice.Exists(mouse => mouse.Boot))
            {
                mice.RemoveAll(mouse => !mouse.Boot);
            }

            var withMouse = mice.Select(mouse => mouse.Controller).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var withSeparateMouse = mice.Where(mouse => mouse.Separate).Select(mouse => mouse.Controller).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // With a mouse found, a controller with something unreadable is not moved away from it: it could be another mouse.
            if (withMouse.Count > 0)
            {
                withMouse.UnionWith(withUnknown);
            }

            return new UsbControllerUse(AudioOn(id => !withInput.Contains(id)), withMouse, AudioOn(withSeparateMouse.Contains));
        }

        /// <summary>Devices with a fixed interrupt affinity that overlaps the game's cores.</summary>
        public static IReadOnlyList<InterruptGameConflict> FindGameConflicts(IReadOnlyList<InterruptDevice> devices, ulong gameMask)
        {
            ArgumentNullException.ThrowIfNull(devices);

            return devices
                .Where(device => device.HasAffinity && (device.AffinityMask & gameMask) != 0)
                .Select(device => new InterruptGameConflict(device, device.AffinityMask & gameMask))
                .ToList();
        }

        /// <summary>
        /// Suggested RSS base processor: first physical core outside CPU 0 and gameMask within the driver's range, or null.
        /// Cores of the GPU, USB and audio roles, cores where devices already send their interrupts and the favoured cores come
        /// last. Only the base is chosen: with several queues the adapter also uses cores after it.
        /// </summary>
        public static int? SuggestRssBase(CpuTopologySnapshot topology, NetworkRssInfo adapter, ulong gameMask, IReadOnlyList<InterruptDevice>? devices = null)
        {
            ArgumentNullException.ThrowIfNull(topology);
            ArgumentNullException.ThrowIfNull(adapter);

            if (!adapter.Connected)
            {
                return null;
            }

            var roles = PlanCores(topology, gameMask);
            var otherRoles = roles?.Values.Where(cpu => cpu != roles[InterruptRole.Network]).ToHashSet() ?? [];

            // A measured layout can use other cores than the default one.
            var used = (devices ?? [])
                .Where(device => device.HasAffinity && RoleOf(device) is not (null or InterruptRole.Network))
                .Aggregate(0UL, (mask, device) => mask | device.AffinityMask);
            otherRoles.UnionWith(LayoutCandidates(topology, gameMask).Where(cpu => (used & (1UL << cpu)) != 0));
            var performance = HybridPerformanceClass(topology);
            bool IsPerformance(ProcessorRef processor) =>
                performance == null || (topology.TryGetEfficiencyClass(processor, out var value) && value == performance);

            var schedulingClass = SchedulingClasses(topology, topology.LogicalProcessors.Where(IsPerformance).ToList());
            var favoured = schedulingClass.Values.DefaultIfEmpty().Max();
            return FreeCores(topology, gameMask)?
                .Select(core => core.Head)
                .Where(head => (adapter.BaseProcessorMin is not { } min || head.GlobalIndex >= min)
                    && (adapter.BaseProcessorMax is not { } max || head.GlobalIndex <= max))
                .OrderByDescending(IsPerformance)
                .ThenBy(head => otherRoles.Contains(head.GlobalIndex))
                .ThenBy(head => schedulingClass.GetValueOrDefault(head) == favoured)
                .ThenBy(head => head.GlobalIndex)
                .Select(head => (int?)head.GlobalIndex)
                .FirstOrDefault();
        }

        /// <summary>The core whose interrupt + DPC share is above 2x the average and above 1%, or null.</summary>
        public static InterruptHotCore? FindHotCore(IReadOnlyList<CpuInterruptLoad> loads)
        {
            ArgumentNullException.ThrowIfNull(loads);

            if (loads.Count == 0)
            {
                return null;
            }

            var average = loads.Average(load => load.InterruptDpcPercent);
            var hottest = loads.MaxBy(load => load.InterruptDpcPercent)!;
            return hottest.InterruptDpcPercent > HotCoreAverageFactor * average && hottest.InterruptDpcPercent > HotCoreMinimumPercent
                ? new InterruptHotCore(hottest.Cpu, hottest.InterruptDpcPercent, average)
                : null;
        }

        internal static bool IsStorage(InterruptDevice device) =>
            device.DeviceClass.Equals("SCSIAdapter", StringComparison.OrdinalIgnoreCase)
            || device.DeviceClass.Equals("HDC", StringComparison.OrdinalIgnoreCase);

        /// <summary>The nearest PCI device at or above a node, or null outside PCI. Complete is false when a parent is missing.</summary>
        private static (bool Complete, string? InstanceId) FindPciAncestor(DeviceNode node, Dictionary<string, DeviceNode> byId)
        {
            // The tree is read node by node: the limit covers a snapshot that changed meanwhile and loops.
            var current = node;
            for (var depth = 0; depth < byId.Count; depth++)
            {
                if (current.InstanceId.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase))
                {
                    return (true, current.InstanceId);
                }

                if (current.InstanceId.Equals(DeviceTreeRoot, StringComparison.OrdinalIgnoreCase))
                {
                    return (true, null);
                }

                if (current.ParentId is not { } parentId || !byId.TryGetValue(parentId, out var parent))
                {
                    break;
                }

                current = parent;
            }

            return (false, null);
        }

        /// <summary>
        /// Interrupt and DPC time per core, in microseconds per second, of drivers that stay where they are: those serving only
        /// devices the layout does not touch (storage above all), the kernel and the storage port driver. A driver that cannot be
        /// tied to a device, or that is shared with a movable one (ndis, dxgkrnl, Wdf01000), is left out: if its load followed a
        /// moved device, counting it would push that device from core to core at every measurement.
        /// </summary>
        internal static IReadOnlyDictionary<int, double> FixedLoad(
            CpuTopologySnapshot topology,
            IReadOnlyList<int> cpus,
            IReadOnlyList<InterruptDevice> devices,
            DriverTraceResult trace)
        {
            var movable = devices
                .Where(device => RoleOf(device) != null && device.Policy != InterruptDevice.SpreadMessagesPolicy)
                .Select(device => device.InstanceId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var stays = trace.Drivers
                .Where(driver => driver.InstanceIds.Count > 0
                    ? !driver.InstanceIds.Any(movable.Contains)
                    : FixedDrivers.Contains(driver.Driver, StringComparer.OrdinalIgnoreCase))
                .ToList();
            var threads = CoreHeads(topology).ToDictionary(core => core.Head.GlobalIndex, core => core.Threads);
            return cpus.ToDictionary(
                cpu => cpu,
                cpu => stays.SelectMany(driver => driver.CpuMilliseconds ?? new Dictionary<int, double>())
                    .Where(entry => entry.Key < 64 && (threads[cpu] & (1UL << entry.Key)) != 0)
                    .Sum(entry => entry.Value) * 1000 / trace.Duration.TotalSeconds);
        }

        /// <summary>First logical CPU of each core the layout may use, in today's topology order. The measurement never adds one.</summary>
        internal static IReadOnlyList<int> LayoutCandidates(CpuTopologySnapshot topology, ulong gameMask) =>
            Candidates(topology, gameMask).Select(core => core.Cpu).ToList();

        private static List<(int Cpu, byte SchedulingClass)> Candidates(CpuTopologySnapshot topology, ulong gameMask)
        {
            var free = FreeCores(topology, gameMask);
            if (free == null)
            {
                return [];
            }

            var candidates = free.Select(core => core.Head).ToList();

            // Hybrid: interrupts on an E-core add latency to the very work they hand off.
            if (HybridPerformanceClass(topology) is { } performance)
            {
                candidates = candidates.Where(head => topology.TryGetEfficiencyClass(head, out var value) && value == performance).ToList();
            }
            else
            {
                // Not on hybrids: Core Ultra LP E-cores sit outside the L3 and would look like a second CCD.
                candidates = FilterCacheGroup(topology, candidates).ToList();
            }

            // Leave the cores Windows favours (highest class) to the game and other demanding threads.
            var schedulingClass = SchedulingClasses(topology, candidates);
            return candidates
                .OrderBy(head => schedulingClass[head])
                .ThenByDescending(head => head.GlobalIndex)
                .Select(head => (head.GlobalIndex, schedulingClass[head]))
                .ToList();
        }

        /// <summary>CPU per role, or null when fewer than three cores can take interrupts.</summary>
        private static Dictionary<InterruptRole, int>? PlanCores(
            CpuTopologySnapshot topology,
            ulong gameMask,
            CoreMeasurement? measurement = null,
            IReadOnlyDictionary<InterruptRole, ulong>? current = null,
            bool separateUsb = false)
        {
            var candidates = RankedCandidates(topology, gameMask, measurement);
            if (candidates.Count < MinimumLayoutCores)
            {
                return null;
            }

            var shared = CoreHeads(topology).Count <= SharedNetworkAudioMaxCores || candidates.Count < 4;
            InterruptRole[] roles = shared
                ? [InterruptRole.Gpu, InterruptRole.Usb, InterruptRole.Network]
                : [InterruptRole.Gpu, InterruptRole.Usb, InterruptRole.Network, InterruptRole.Audio];
            if (separateUsb)
            {
                roles = [.. roles, InterruptRole.UsbOther];
            }

            // First the roles that can stay: moving one to an equally good core would only follow the noise.
            var plan = new Dictionary<InterruptRole, int>();
            for (var slot = 0; slot < roles.Length; slot++)
            {
                if (current?.TryGetValue(roles[slot], out var mask) == true
                    && candidates.FindIndex(core => mask == 1UL << core.Cpu) is >= 0 and var index
                    && candidates[index].Rank == candidates[slot].Rank
                    && !plan.ContainsValue(candidates[index].Cpu))
                {
                    plan[roles[slot]] = candidates[index].Cpu;
                }
            }

            foreach (var role in roles.Where(role => !plan.ContainsKey(role)))
            {
                plan[role] = candidates.First(core => !plan.ContainsValue(core.Cpu)).Cpu;
            }

            if (shared)
            {
                plan[InterruptRole.Audio] = plan[InterruptRole.Network];
            }

            return plan;
        }

        /// <summary>
        /// The candidates, best first; equally good ones have the same rank. Measured: less fixed driver time, then the cores
        /// Windows does not favour, then the faster wake-up. When the rounds disagree every candidate has the same rank, so the
        /// topology order applies to roles without a valid core and nothing else moves.
        /// </summary>
        private static List<(int Cpu, int Rank)> RankedCandidates(CpuTopologySnapshot topology, ulong gameMask, CoreMeasurement? measurement)
        {
            var candidates = Candidates(topology, gameMask);
            var basis = BasisOf(topology, gameMask, measurement);
            var levels = basis == InterruptLayoutBasis.Measured
                ? MeasuredLevels(candidates.Select(core => core.Cpu).ToList(), measurement!.Rounds[0])
                : null;
            return candidates
                .GroupBy(core => (
                    Fixed: levels?[core.Cpu].Fixed ?? 0,
                    Class: basis == InterruptLayoutBasis.Unstable ? 0 : core.SchedulingClass,
                    Wake: levels?[core.Cpu].Wake ?? 0))
                .OrderBy(group => group.Key)
                .SelectMany((group, rank) => group.Select(core => (core.Cpu, rank)))
                .ToList();
        }

        private static Dictionary<int, (int Fixed, int Wake)> MeasuredLevels(IReadOnlyList<int> cpus, CoreRound round)
        {
            var load = Levels(cpus, round.FixedMicrosecondsPerSecond, FixedLoadNoiseFloor);
            var wake = Levels(cpus, round.WakeMicroseconds, WakeNoiseFloor);
            return cpus.ToDictionary(cpu => cpu, cpu => (load[cpu], wake[cpu]));
        }

        /// <summary>Level 0 holds the lowest value and everything within the noise floor of it, level 1 starts at the next value, and so on.</summary>
        private static Dictionary<int, int> Levels(IReadOnlyList<int> cpus, IReadOnlyDictionary<int, double> values, double noiseFloor)
        {
            var levels = new Dictionary<int, int>();
            var level = 0;
            double? start = null;
            foreach (var cpu in cpus.OrderBy(cpu => values[cpu]))
            {
                start ??= values[cpu];
                if (values[cpu] - start > noiseFloor)
                {
                    level++;
                    start = values[cpu];
                }

                levels[cpu] = level;
            }

            return levels;
        }

        /// <summary>The efficiency class of the P-cores on a hybrid CPU; null when every core has the same class or one is unknown.</summary>
        private static byte? HybridPerformanceClass(CpuTopologySnapshot topology)
        {
            var classes = topology.LogicalProcessors
                .Select(processor => topology.TryGetEfficiencyClass(processor, out var value) ? value : (byte?)null)
                .ToList();
            return classes.All(value => value != null) && classes.Distinct().Count() > 1 ? classes.Max() : null;
        }

        /// <summary>
        /// Scheduling class of each processor (higher = favoured, see CpuTopologySnapshot.TryGetSchedulingClass), or 0 for all
        /// of them when one is unreadable: a partial ranking would order the known cores against made-up values.
        /// </summary>
        private static Dictionary<ProcessorRef, byte> SchedulingClasses(CpuTopologySnapshot topology, List<ProcessorRef> processors)
        {
            var known = processors.All(processor => topology.TryGetSchedulingClass(processor, out _));
            return processors.ToDictionary(
                processor => processor,
                processor => known && topology.TryGetSchedulingClass(processor, out var value) ? value : (byte)0);
        }

        /// <summary>
        /// On multi-L3 parts keep one cache group: with V-Cache the smaller L3 (the game wants the big one),
        /// otherwise the groups without CPU 0. Unknown L3 data or a single L3 keeps every candidate.
        /// </summary>
        private static IEnumerable<ProcessorRef> FilterCacheGroup(CpuTopologySnapshot topology, List<ProcessorRef> candidates)
        {
            var l3 = new Dictionary<ProcessorRef, int>();
            foreach (var processor in topology.LogicalProcessors)
            {
                if (!topology.TryGetLastLevelCacheIndex(processor, out var index))
                {
                    return candidates;
                }

                l3[processor] = index;
            }

            var groups = l3.Values.Distinct().ToList();
            if (groups.Count < 2)
            {
                return candidates;
            }

            var sizes = groups.ToDictionary(group => group, group => topology.TryGetLastLevelCacheSize(group, out var size) ? size : 0UL);
            var largest = sizes.Values.Max();
            var asymmetric = sizes.Values.All(size => size > 0)
                && sizes.Values.Count(size => size == largest) == 1
                && sizes.Values.Where(size => size != largest).All(size => largest >= size * GameBoostPolicy.VCacheMinimumRatio);
            var cpuZeroGroup = l3.First(entry => entry.Key.GlobalIndex == 0).Value;
            return candidates.Where(head => asymmetric ? sizes[l3[head]] != largest : l3[head] != cpuZeroGroup);
        }

        /// <summary>Physical cores outside CPU 0's core and with no thread in gameMask; null without CPU 0 or on several groups.</summary>
        private static List<(ProcessorRef Head, ulong Threads)>? FreeCores(CpuTopologySnapshot topology, ulong gameMask)
        {
            var cores = CoreHeads(topology);
            if (topology.LogicalProcessors.Any(processor => processor.Group != 0 || processor.GlobalIndex >= 64))
            {
                return null;
            }

            var cpuZero = cores.FirstOrDefault(core => (core.Threads & 1UL) != 0);
            if (cpuZero.Threads == 0)
            {
                return null;
            }

            return cores.Where(core => core != cpuZero && (core.Threads & gameMask) == 0).ToList();
        }

        /// <summary>First SMT thread of every physical core and the mask of all its threads, by CPU number.</summary>
        private static List<(ProcessorRef Head, ulong Threads)> CoreHeads(CpuTopologySnapshot topology) =>
            topology.LogicalProcessors
                .GroupBy(processor => topology.TryGetCoreIndex(processor, out var core) ? core : -1 - processor.GlobalIndex)
                .Select(core => (
                    Head: core.MinBy(processor => processor.GlobalIndex),
                    Threads: core.Where(processor => processor.GlobalIndex < 64)
                        .Aggregate(0UL, (bits, processor) => bits | (1UL << processor.GlobalIndex))))
                .OrderBy(core => core.Head.GlobalIndex)
                .ToList();

        /// <summary>
        /// HDMI/DP audio of a graphics card (same bus, device number and vendor as a display device) is not the
        /// gaming audio; neither is a controller with no audio device in use.
        /// </summary>
        private static InterruptLayoutSkip? AudioSkip(InterruptDevice audio, IReadOnlyList<InterruptDevice> devices)
        {
            // PCI Address is (device << 16) | function.
            if (audio is { Bus: { } bus, Address: { } address }
                && devices.Any(other => other.DeviceClass == "Display"
                    && other.Bus == bus
                    && other.Address is { } otherAddress
                    && otherAddress >> 16 == address >> 16
                    && PciVendor(other.InstanceId) == PciVendor(audio.InstanceId)))
            {
                return InterruptLayoutSkip.GpuAudio;
            }

            return audio.AudioInUse ? null : InterruptLayoutSkip.AudioUnused;
        }

        private static string PciVendor(string instanceId) =>
            Regex.Match(instanceId, "VEN_([0-9A-F]{4})", RegexOptions.IgnoreCase).Groups[1].Value.ToUpperInvariant();
    }
}
