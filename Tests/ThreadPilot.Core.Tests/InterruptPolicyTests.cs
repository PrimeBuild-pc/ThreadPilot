namespace ThreadPilot.Core.Tests
{
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class InterruptPolicyTests
    {
        private const ulong MB = 1024UL * 1024UL;

        private static readonly CpuTopologySnapshot Ryzen5800X3D = TopologyFixtures.Amd([8], [96 * MB]);

        private static InterruptDevice Device(
            string deviceClass,
            int policy = 0,
            ulong mask = 0,
            bool working = true,
            bool msiCapable = true,
            bool? netConnected = null,
            bool hdAudio = false,
            string? id = null,
            int? bus = null,
            int? address = null,
            bool audioInUse = true) =>
            new(id ?? $@"PCI\{deviceClass}", deviceClass, deviceClass, working, msiCapable, false, null, policy, mask, hdAudio, bus, address, netConnected, audioInUse);

        private static Dictionary<InterruptRole, int> Cores(CpuTopologySnapshot topology, ulong gameMask = 0) =>
            InterruptPolicy.PlanLayout(topology, [Device("Display"), Device("USB"), Device("Net"), Device("MEDIA")], gameMask)
                .ToDictionary(row => row.Role, row => row.Cpu);

        private static ulong Mask(int from, int count) => Enumerable.Range(from, count).Aggregate(0UL, (mask, cpu) => mask | (1UL << cpu));

        [Fact]
        public void Ryzen5800X3D_OneCorePerRole_HighestFirst_NeverCoreZero()
        {
            var cores = Cores(Ryzen5800X3D);

            Assert.Equal(14, cores[InterruptRole.Gpu]);
            Assert.Equal(12, cores[InterruptRole.Usb]);
            Assert.Equal(10, cores[InterruptRole.Network]);
            Assert.Equal(8, cores[InterruptRole.Audio]);
        }

        [Fact]
        public void Ryzen7950X3D_UsesTheSmallerCacheCcd()
        {
            Assert.All(Cores(TopologyFixtures.Amd([8, 8], [96 * MB, 32 * MB])).Values, cpu => Assert.InRange(cpu, 16, 31));
            Assert.Equal(30, Cores(TopologyFixtures.Amd([8, 8], [96 * MB, 32 * MB]))[InterruptRole.Gpu]);

            // V-Cache on the second CCD: the first one, still never core 0.
            Assert.All(Cores(TopologyFixtures.Amd([8, 8], [32 * MB, 96 * MB])).Values, cpu => Assert.InRange(cpu, 2, 15));
        }

        [Fact]
        public void Ryzen7950X_EqualCcds_UsesTheCcdWithoutCpuZero()
        {
            Assert.All(Cores(TopologyFixtures.Amd([8, 8], [32 * MB, 32 * MB])).Values, cpu => Assert.InRange(cpu, 16, 31));
        }

        [Fact]
        public void IntelHybrid12900K_UsesOnlyPerformanceCores()
        {
            // 8 P-cores with HT are CPUs 0-15, E-cores 16-23.
            var cores = Cores(TopologyFixtures.IntelHybrid(8, 8));

            Assert.Equal([14, 12, 10, 8], [cores[InterruptRole.Gpu], cores[InterruptRole.Usb], cores[InterruptRole.Network], cores[InterruptRole.Audio]]);
        }

        [Theory]
        [InlineData(4, 0, 4)] // Core Ultra 7 258V, read from the real CPU: the LP E-cores have no L3 and report their own cache index.
        [InlineData(6, 8, 2)] // Core Ultra 7 155H layout (synthetic): P and E share the L3, the LP E-cores are outside it.
        public void CoreUltra_LowPowerECoresOutsideTheL3_StillUsesPerformanceCores(int performanceCores, int efficiencyCores, int lowPowerCores)
        {
            var sharingL3 = performanceCores + efficiencyCores;
            var processors = Enumerable.Range(0, sharingL3 + lowPowerCores).Select(cpu => new ProcessorRef(0, (byte)cpu, cpu)).ToList();
            var topology = CpuTopologySnapshot.Create(
                processors,
                efficiencyClasses: processors.ToDictionary(p => p, p => (byte)(p.GlobalIndex < performanceCores ? 2 : p.GlobalIndex < sharingL3 ? 1 : 0)),
                coreIndexes: processors.ToDictionary(p => p, p => p.GlobalIndex),
                lastLevelCacheIndexes: processors.ToDictionary(p => p, p => p.GlobalIndex < sharingL3 ? 0 : sharingL3),
                lastLevelCacheSizes: new Dictionary<int, ulong> { [0] = 12 * MB });

            var cores = Cores(topology);

            Assert.Equal(4, cores.Count);
            Assert.All(cores.Values, cpu => Assert.InRange(cpu, 1, performanceCores - 1));
        }

        [Fact]
        public void SixCoresOrFewer_ShareNetworkAndAudio()
        {
            var cores = Cores(TopologyFixtures.Amd([6], [32 * MB]));

            Assert.Equal(cores[InterruptRole.Network], cores[InterruptRole.Audio]);
            Assert.Equal(3, cores.Values.Distinct().Count());
        }

        [Fact]
        public void FourCores_ShareACoreWhenThreeAreFree_EmptyWhenFewer()
        {
            var fourCores = TopologyFixtures.Amd([4], [16 * MB]);

            Assert.Equal([6, 4, 2], Cores(fourCores).Values.Distinct().OrderDescending());

            // The game holds core 3: only two cores are left, no layout at all.
            Assert.Empty(InterruptPolicy.PlanLayout(fourCores, [Device("Display")], Mask(6, 2)));
            Assert.Empty(InterruptPolicy.PlanLayout(TopologyFixtures.Amd([3], [16 * MB]), [Device("Display")], 0));
        }

        [Fact]
        public void GameMask_ExcludesEveryCoreWithAGameThread()
        {
            // The game has CPUs 9-15 (half of core 4 and cores 5-7).
            var cores = Cores(Ryzen5800X3D, Mask(9, 7));

            Assert.Equal([6, 4, 2], cores.Values.Distinct().OrderDescending());
        }

        [Fact]
        public void Rows_SkipStorage_MarkAlreadySet_AndSkipUnusableDevices()
        {
            var rows = InterruptPolicy.PlanLayout(
                Ryzen5800X3D,
                [
                    Device("Display", policy: InterruptDevice.SpecifiedProcessorsPolicy, mask: 1UL << 14),
                    Device("SCSIAdapter"),
                    Device("HDC"),
                    Device("USB", working: false),
                    Device("Net", netConnected: false),
                    Device("Net", netConnected: true, id: @"PCI\ETH"),
                    Device("Net", policy: InterruptDevice.SpreadMessagesPolicy, netConnected: true, id: @"PCI\SPREAD"),
                    Device("System"),
                ],
                0);

            Assert.Equal([InterruptRole.Gpu, InterruptRole.Usb, InterruptRole.Network, InterruptRole.Network], rows.Select(row => row.Role));
            Assert.True(rows[0].AlreadySet);
            Assert.Equal([null, InterruptLayoutSkip.Disabled, InterruptLayoutSkip.NetworkDisconnected, null], rows.Select(row => row.Skip));
            Assert.False(rows[3].AlreadySet);
            Assert.Equal(1UL << 10, rows[3].Mask);
        }

        [Fact]
        public void Rows_GpuHdmiAudioAndUnusedAudioAreSkipped()
        {
            var gpu = Device("Display", id: @"PCI\VEN_1002&DEV_73A5\1", bus: 48, address: 0);
            InterruptLayoutSkip? Skip(InterruptDevice audio) => InterruptPolicy.PlanLayout(Ryzen5800X3D, [gpu, audio], 0)[1].Skip;

            // Radeon HDMI/DP audio: function 1 of the GPU slot, same vendor.
            Assert.Equal(InterruptLayoutSkip.GpuAudio, Skip(Device("System", hdAudio: true, id: @"PCI\VEN_1002&DEV_AB28\2", bus: 48, address: 1)));

            // APU onboard audio on the same slot but another vendor is the real audio.
            Assert.Null(Skip(Device("System", hdAudio: true, id: @"PCI\VEN_1022&DEV_15E3\3", bus: 48, address: 6)));

            // Same vendor, another device number on the bus.
            Assert.Null(Skip(Device("System", hdAudio: true, id: @"PCI\VEN_1002&DEV_AB28\4", bus: 48, address: 0x10001)));

            Assert.Equal(InterruptLayoutSkip.AudioUnused, Skip(Device("MEDIA", id: @"PCI\VEN_10EC\5", audioInUse: false)));
        }

        [Fact]
        public void RoleOf_MapsClassesAndHdAudio()
        {
            Assert.Equal(InterruptRole.Gpu, InterruptPolicy.RoleOf(Device("Display")));
            Assert.Equal(InterruptRole.Usb, InterruptPolicy.RoleOf(Device("USB")));
            Assert.Equal(InterruptRole.Network, InterruptPolicy.RoleOf(Device("Net")));
            Assert.Equal(InterruptRole.Audio, InterruptPolicy.RoleOf(Device("MEDIA")));
            Assert.Equal(InterruptRole.Audio, InterruptPolicy.RoleOf(Device("System", hdAudio: true)));
            Assert.Null(InterruptPolicy.RoleOf(Device("System")));
            Assert.Null(InterruptPolicy.RoleOf(Device("SCSIAdapter")));
        }

        [Fact]
        public void CheckAffinity_EveryGuard()
        {
            var topology = Ryzen5800X3D;

            Assert.Equal(InterruptGuardResult.StorageController, InterruptPolicy.CheckAffinity(Device("SCSIAdapter"), 1UL << 2, topology));
            Assert.Equal(InterruptGuardResult.StorageController, InterruptPolicy.CheckAffinity(Device("HDC"), 0, topology));
            Assert.Equal(InterruptGuardResult.SpreadPolicyFromDriver, InterruptPolicy.CheckAffinity(Device("USB", policy: InterruptDevice.SpreadMessagesPolicy), 1UL << 2, topology));
            Assert.Equal(InterruptGuardResult.DeviceNotWorking, InterruptPolicy.CheckAffinity(Device("USB", working: false), 1UL << 2, topology));
            Assert.Equal(InterruptGuardResult.NetworkWithoutLink, InterruptPolicy.CheckAffinity(Device("Net", netConnected: false), 1UL << 2, topology));
            Assert.Equal(InterruptGuardResult.Allowed, InterruptPolicy.CheckAffinity(Device("Net", netConnected: true), 1UL << 2, topology));
            Assert.Equal(InterruptGuardResult.Allowed, InterruptPolicy.CheckAffinity(Device("USB"), 0, topology));
            Assert.Equal(InterruptGuardResult.Allowed, InterruptPolicy.CheckAffinity(Device("USB"), Mask(0, 16), topology));
            Assert.Equal(InterruptGuardResult.MaskOutsideProcessors, InterruptPolicy.CheckAffinity(Device("USB"), 1UL << 16, topology));

            var twoGroups = CpuTopologySnapshot.Create([new ProcessorRef(0, 0, 0), new ProcessorRef(0, 1, 1), new ProcessorRef(1, 0, 2)]);
            Assert.Equal(InterruptGuardResult.MultipleProcessorGroups, InterruptPolicy.CheckAffinity(Device("USB"), 1UL << 1, twoGroups));
            Assert.Equal(InterruptGuardResult.Allowed, InterruptPolicy.CheckAffinity(Device("USB"), 0, twoGroups));
            Assert.Empty(InterruptPolicy.PlanLayout(twoGroups, [Device("Display")], 0));
        }

        [Fact]
        public void CheckMsi_EveryGuard()
        {
            foreach (var enable in new[] { true, false })
            {
                Assert.Equal(InterruptGuardResult.StorageController, InterruptPolicy.CheckMsi(Device("SCSIAdapter"), enable));
                Assert.Equal(InterruptGuardResult.MsiNotExposedByDriver, InterruptPolicy.CheckMsi(Device("Display", msiCapable: false), enable));
                Assert.Equal(InterruptGuardResult.DeviceNotWorking, InterruptPolicy.CheckMsi(Device("Display", working: false), enable));

                // Hardware capability unreadable: the registry decides, as before.
                Assert.Equal(InterruptGuardResult.Allowed, InterruptPolicy.CheckMsi(Device("Display"), enable));
            }
        }

        [Theory]
        [InlineData(InterruptSupport.None, false)]
        [InlineData(InterruptSupport.LineBased, false)]
        [InlineData(InterruptSupport.Msi, true)]
        [InlineData(InterruptSupport.MsiX, true)]
        [InlineData(InterruptSupport.LineBased | InterruptSupport.Msi | InterruptSupport.MsiX, true)]
        public void CheckMsi_EnablesOnlyWhatTheHardwareSupports(InterruptSupport support, bool allowed)
        {
            var device = Device("Display") with { HardwareSupport = support };

            Assert.Equal(allowed ? InterruptGuardResult.Allowed : InterruptGuardResult.MsiNotSupportedByHardware, InterruptPolicy.CheckMsi(device, enable: true));
        }

        [Theory]
        [InlineData(InterruptSupport.None, true)] // the way out of a wrong value on hardware without MSI
        [InlineData(InterruptSupport.LineBased, true)]
        [InlineData(InterruptSupport.LineBased | InterruptSupport.Msi, true)]
        [InlineData(InterruptSupport.LineBased | InterruptSupport.MsiX, true)]
        [InlineData(InterruptSupport.Msi, false)]
        [InlineData(InterruptSupport.MsiX, false)]
        [InlineData(InterruptSupport.Msi | InterruptSupport.MsiX, false)]
        public void CheckMsi_TurnsOffOnlyWithLineBasedInterruptsToFallBackTo(InterruptSupport support, bool allowed)
        {
            var device = Device("Display") with { HardwareSupport = support };

            Assert.Equal(allowed ? InterruptGuardResult.Allowed : InterruptGuardResult.MsiOnlyHardware, InterruptPolicy.CheckMsi(device, enable: false));
        }

        [Fact]
        public void CheckMsi_DoesNotForceMsiTheDriverTurnedOff()
        {
            var device = Device("Display") with { HardwareSupport = InterruptSupport.LineBased | InterruptSupport.Msi, MsiOffByDriver = true };

            Assert.Equal(InterruptGuardResult.MsiOffByDriver, InterruptPolicy.CheckMsi(device, enable: true));
        }

        [Fact]
        public void FavouredCoresAtHighIndexes_AreUsedLast()
        {
            // Eight cores, the favoured ones are 6 and 7 (CPUs 12-15), which today's order takes first.
            var topology = TopologyFixtures.Amd([8], [32 * MB], schedulingClassByCore: [1, 1, 1, 1, 1, 1, 3, 2]);

            var cores = Cores(topology);

            Assert.Equal([10, 8, 6, 4], [cores[InterruptRole.Gpu], cores[InterruptRole.Usb], cores[InterruptRole.Network], cores[InterruptRole.Audio]]);
        }

        [Fact]
        public void DistinctRanks_TakeTheLowestFirst_AndNeverCoreZero()
        {
            // Core 0 has the lowest rank of all and still stays out.
            var cores = Cores(TopologyFixtures.Amd([8], [32 * MB], schedulingClassByCore: [0, 7, 4, 2, 6, 1, 3, 5]));

            Assert.Equal([10, 6, 12, 4], [cores[InterruptRole.Gpu], cores[InterruptRole.Usb], cores[InterruptRole.Network], cores[InterruptRole.Audio]]);
        }

        [Fact]
        public void DualCcdX3D_RanksOnlyInsideTheCcdWithoutVCache()
        {
            // Every V-Cache core ranks below every frequency core, yet none of them is taken.
            byte[] ranks = [1, 1, 1, 1, 1, 1, 1, 1, 5, 5, 5, 5, 5, 5, 9, 9];

            var cores = Cores(TopologyFixtures.Amd([8, 8], [96 * MB, 32 * MB], schedulingClassByCore: ranks));

            Assert.Equal([26, 24, 22, 20], [cores[InterruptRole.Gpu], cores[InterruptRole.Usb], cores[InterruptRole.Network], cores[InterruptRole.Audio]]);
        }

        [Fact]
        public void IntelHybrid_RanksOnlyPerformanceCores()
        {
            // Turbo Boost Max favours P-cores 4 and 5; the E-cores have the lowest class and stay out.
            byte[] ranks = [1, 1, 1, 1, 2, 2, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0];

            var cores = Cores(TopologyFixtures.IntelHybrid(8, 8, schedulingClassByCore: ranks));

            Assert.Equal([14, 12, 6, 4], [cores[InterruptRole.Gpu], cores[InterruptRole.Usb], cores[InterruptRole.Network], cores[InterruptRole.Audio]]);
        }

        [Fact]
        public void EqualOrIncompleteRanks_KeepTheHighestIndexFirst()
        {
            var equal = TopologyFixtures.Amd([8], [32 * MB], schedulingClassByCore: [4, 4, 4, 4, 4, 4, 4, 4]);
            var processors = Ryzen5800X3D.LogicalProcessors;
            var incomplete = CpuTopologySnapshot.Create(
                processors,
                coreIndexes: processors.ToDictionary(p => p, p => p.GlobalIndex / 2),
                schedulingClasses: processors.Where(p => p.GlobalIndex < 14).ToDictionary(p => p, p => (byte)p.GlobalIndex));

            Assert.Equal(Cores(Ryzen5800X3D), Cores(equal));
            Assert.Equal(Cores(Ryzen5800X3D), Cores(incomplete));
        }

        [Fact]
        public void GameMask_WinsOverTheRanks()
        {
            // The game has the four lowest-ranked cores (CPUs 8-15).
            var cores = Cores(TopologyFixtures.Amd([8], [32 * MB], schedulingClassByCore: [9, 9, 8, 7, 1, 1, 1, 1]), Mask(8, 8));

            Assert.Equal([6, 4, 2], [cores[InterruptRole.Gpu], cores[InterruptRole.Usb], cores[InterruptRole.Network]]);
        }

        [Fact]
        public void FindGameConflicts_OnlyFixedAffinitiesOverlappingTheGame()
        {
            var pinned = Device("Display", policy: InterruptDevice.SpecifiedProcessorsPolicy, mask: Mask(2, 2));
            var outside = Device("USB", policy: InterruptDevice.SpecifiedProcessorsPolicy, mask: 1UL << 14);
            var spread = Device("SCSIAdapter", policy: InterruptDevice.SpreadMessagesPolicy, mask: Mask(0, 16));
            var devices = new[] { pinned, outside, spread };

            var conflict = Assert.Single(InterruptPolicy.FindGameConflicts(devices, Mask(0, 4)));
            Assert.Same(pinned, conflict.Device);
            Assert.Equal(Mask(2, 2), conflict.OverlapMask);
            Assert.Empty(InterruptPolicy.FindGameConflicts(devices, 0));
        }

        [Fact]
        public void SuggestRssBase_FirstFreeCoreInsideTheDriverRange()
        {
            static NetworkRssInfo Adapter(bool connected = true, int? min = null, int? max = null) =>
                new(@"PCI\ETH", "Ethernet", @"Class\0001", connected, true, 0, 4, min, max);

            Assert.Equal(2, InterruptPolicy.SuggestRssBase(Ryzen5800X3D, Adapter(), 0));
            Assert.Equal(6, InterruptPolicy.SuggestRssBase(Ryzen5800X3D, Adapter(), Mask(0, 6)));
            Assert.Equal(4, InterruptPolicy.SuggestRssBase(Ryzen5800X3D, Adapter(min: 3), 0));
            Assert.Null(InterruptPolicy.SuggestRssBase(Ryzen5800X3D, Adapter(max: 1), 0));
            Assert.Null(InterruptPolicy.SuggestRssBase(Ryzen5800X3D, Adapter(connected: false), 0));
            Assert.Null(InterruptPolicy.SuggestRssBase(Ryzen5800X3D, Adapter(), Mask(2, 14)));
        }

        [Fact]
        public void SuggestRssBase_AvoidsFavouredCoresAndCoresOfOtherRoles()
        {
            static NetworkRssInfo Adapter(int? min = null, int? max = null) =>
                new(@"PCI\ETH", "Ethernet", @"Class\0001", true, true, 0, 4, min, max);

            // The low cores rank lowest, so the roles take CPUs 8, 6, 4 and 2: network has 4.
            var lowCoresFree = TopologyFixtures.Amd([8], [32 * MB], schedulingClassByCore: [1, 1, 1, 1, 1, 2, 2, 3]);
            Assert.Equal(4, InterruptPolicy.SuggestRssBase(lowCoresFree, Adapter(), 0));

            // Core 1 is the favoured one: the next free core is suggested.
            var favouredCoreOne = TopologyFixtures.Amd([8], [32 * MB], schedulingClassByCore: [1, 3, 1, 1, 1, 1, 1, 1]);
            Assert.Equal(4, InterruptPolicy.SuggestRssBase(favouredCoreOne, Adapter(), 0));

            Assert.Null(InterruptPolicy.SuggestRssBase(CpuTopologySnapshot.Create([]), Adapter(), 0));

            // The driver range still wins, even when only the favoured core is inside it.
            Assert.Equal(2, InterruptPolicy.SuggestRssBase(favouredCoreOne, Adapter(max: 3), 0));
            Assert.Null(InterruptPolicy.SuggestRssBase(favouredCoreOne, Adapter(max: 1), 0));

            // Equal ranks: the first free core, as without ranks.
            Assert.Equal(2, InterruptPolicy.SuggestRssBase(TopologyFixtures.Amd([8], [32 * MB], schedulingClassByCore: [4, 4, 4, 4, 4, 4, 4, 4]), Adapter(), 0));

            // Hybrid: a P-core, although the E-cores have the lowest class.
            var hybrid = TopologyFixtures.IntelHybrid(8, 8, schedulingClassByCore: [1, 2, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0]);
            Assert.Equal(4, InterruptPolicy.SuggestRssBase(hybrid, Adapter(), 0));
        }

        [Fact]
        public void FindHotCore_NeedsTwiceTheAverageAndOnePercent()
        {
            static CpuInterruptLoad Load(int cpu, double share) => new(cpu, 10, share, 1000);

            var hot = InterruptPolicy.FindHotCore([Load(0, 6.0), Load(1, 1.0), Load(2, 1.0), Load(3, 0.0)]);
            Assert.NotNull(hot);
            Assert.Equal(0, hot!.Cpu);
            Assert.Equal(2.0, hot.AverageInterruptDpcPercent, 6);

            // Clear outlier but below 1%: noise, not a verdict.
            Assert.Null(InterruptPolicy.FindHotCore([Load(0, 0.9), Load(1, 0.1), Load(2, 0.1), Load(3, 0.1)]));

            // Exactly 2x the average is not above it.
            Assert.Null(InterruptPolicy.FindHotCore([Load(0, 4.0), Load(1, 0.0)]));
            Assert.Null(InterruptPolicy.FindHotCore([Load(0, 3.0), Load(1, 3.0)]));
            Assert.Null(InterruptPolicy.FindHotCore([]));
        }
    }
}
