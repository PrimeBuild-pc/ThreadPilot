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

        private const double HotCoreAverageFactor = 2.0;

        private const double HotCoreMinimumPercent = 1.0;

        private const string DeviceTreeRoot = @"HTREE\ROOT\0";

        private const string AudioEndpointPrefix = @"SWD\MMDEVAPI\";

        private static readonly Guid KeyboardClass = new("4d36e96b-e325-11ce-bfc1-08002be10318");

        private static readonly Guid MouseClass = new("4d36e96f-e325-11ce-bfc1-08002be10318");

        // Devices built into the PC share this container, so it does not identify one physical device.
        private static readonly Guid BuiltInContainer = new("00000000-0000-0000-ffff-ffffffffffff");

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
        /// The controllers in usbAudio (see FindUsbAudioControllers) get the audio core instead of the USB core.
        /// </summary>
        public static IReadOnlyList<InterruptLayoutRow> PlanLayout(
            CpuTopologySnapshot topology,
            IReadOnlyList<InterruptDevice> devices,
            ulong gameMask,
            IReadOnlyDictionary<string, string>? usbAudio = null)
        {
            ArgumentNullException.ThrowIfNull(topology);
            ArgumentNullException.ThrowIfNull(devices);

            var cpuByRole = PlanCores(topology, gameMask);
            if (cpuByRole == null)
            {
                return [];
            }

            var rows = new List<InterruptLayoutRow>();
            foreach (var device in devices)
            {
                // A spread policy from the INF is kept (CheckAffinity refuses it), so it never enters the layout.
                if (RoleOf(device) is not { } role || device.Policy == InterruptDevice.SpreadMessagesPolicy)
                {
                    continue;
                }

                string? audioNames = null;
                if (role == InterruptRole.Usb && usbAudio?.TryGetValue(device.InstanceId, out audioNames) == true)
                {
                    role = InterruptRole.Audio;
                }

                var cpu = cpuByRole[role];
                var mask = 1UL << cpu;
                var skip = !device.Working ? InterruptLayoutSkip.Disabled
                    : role == InterruptRole.Network && device.NetConnected == false ? InterruptLayoutSkip.NetworkDisconnected
                    : role == InterruptRole.Audio && audioNames == null ? AudioSkip(device, devices)
                    : null;
                rows.Add(new InterruptLayoutRow(
                    device,
                    role,
                    cpu,
                    mask,
                    skip == null && device.HasAffinity && device.AffinityMask == mask,
                    skip,
                    audioNames));
            }

            return rows;
        }

        /// <summary>
        /// PCI controllers with a default audio endpoint on a USB device below them and no mouse or keyboard, with the
        /// endpoint names. An endpoint and its USB device share the container ID. A keyboard in that container is the media
        /// keys of the headset, not input; a mouse is, because keyboards with a sound card declare one.
        /// Anything unreadable that could be an input device rules its controller out, or all of them when its place is unknown.
        /// </summary>
        public static IReadOnlyDictionary<string, string> FindUsbAudioControllers(
            IReadOnlyList<DeviceNode>? nodes,
            IReadOnlyList<string>? defaultAudioIds)
        {
            var none = new Dictionary<string, string>();
            if (nodes == null || defaultAudioIds == null)
            {
                return none;
            }

            var byId = new Dictionary<string, DeviceNode>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in nodes)
            {
                byId.TryAdd(node.InstanceId, node);
            }

            var endpoints = defaultAudioIds
                .Select(id => byId.GetValueOrDefault(AudioEndpointPrefix + id))
                .OfType<DeviceNode>()
                .Where(endpoint => endpoint.ContainerId is { } container && container != Guid.Empty && container != BuiltInContainer)
                .ToList();
            if (endpoints.Count == 0)
            {
                return none;
            }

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
                    return none;
                }

                if (controller == null)
                {
                    continue;
                }

                if (couldBeInput)
                {
                    withInput.Add(controller);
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

            return audio
                .Where(entry => !withInput.Contains(entry.Key))
                .ToDictionary(entry => entry.Key, entry => string.Join(", ", entry.Value), StringComparer.OrdinalIgnoreCase);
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
        /// Cores of the GPU, USB and audio roles and the favoured cores come last. Only the base is chosen: with several
        /// queues the adapter also uses cores after it.
        /// </summary>
        public static int? SuggestRssBase(CpuTopologySnapshot topology, NetworkRssInfo adapter, ulong gameMask)
        {
            ArgumentNullException.ThrowIfNull(topology);
            ArgumentNullException.ThrowIfNull(adapter);

            if (!adapter.Connected)
            {
                return null;
            }

            var roles = PlanCores(topology, gameMask);
            var otherRoles = roles?.Values.Where(cpu => cpu != roles[InterruptRole.Network]).ToHashSet() ?? [];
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

        /// <summary>CPU per role, or null when fewer than three cores can take interrupts.</summary>
        private static Dictionary<InterruptRole, int>? PlanCores(CpuTopologySnapshot topology, ulong gameMask)
        {
            var free = FreeCores(topology, gameMask);
            if (free == null)
            {
                return null;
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
            candidates = candidates
                .OrderBy(head => schedulingClass[head])
                .ThenByDescending(head => head.GlobalIndex)
                .ToList();
            if (candidates.Count < MinimumLayoutCores)
            {
                return null;
            }

            var shared = CoreHeads(topology).Count <= SharedNetworkAudioMaxCores || candidates.Count < 4;
            return new Dictionary<InterruptRole, int>
            {
                [InterruptRole.Gpu] = candidates[0].GlobalIndex,
                [InterruptRole.Usb] = candidates[1].GlobalIndex,
                [InterruptRole.Network] = candidates[2].GlobalIndex,
                [InterruptRole.Audio] = candidates[shared ? 2 : 3].GlobalIndex,
            };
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
