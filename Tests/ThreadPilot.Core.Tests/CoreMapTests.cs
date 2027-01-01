namespace ThreadPilot.Core.Tests
{
    using ThreadPilot.Models;

    public sealed class CoreMapTests
    {
        [Theory]
        [InlineData(4)]
        [InlineData(8)]
        [InlineData(24)]
        [InlineData(64)]
        [InlineData(128)]
        public void From_KeepsEveryLogicalProcessorExactlyOnce(int threads)
        {
            var map = CoreMap.From(TopologyFixtures.Amd(threads > 32 ? [threads / 4, threads / 4] : [threads / 2], null));

            Assert.Equal(threads, map.LogicalCount);
            Assert.Equal(Enumerable.Range(0, threads), map.Groups.SelectMany(group => group.Indexes));
        }

        [Fact]
        public void From_NamesPAndECoresOnAHybridCpu()
        {
            var map = CoreMap.From(TopologyFixtures.IntelHybrid(8, 8));

            Assert.Equal(["P-core", "E-core"], map.Groups.Select(group => group.Name));
            Assert.Equal([CoreTier.Performance, CoreTier.Efficiency], map.Groups.Select(group => group.Tier));
            Assert.Equal(8, map.Groups[0].PhysicalCores.Count);
            Assert.Equal([0, 1], map.Groups[0].PhysicalCores[0]);
            Assert.Equal([16], map.Groups[1].PhysicalCores[0]);
        }

        [Fact]
        public void From_OrdersInterleavedHybridCoresSoThatCpu0IsOnTheLeft()
        {
            // Arrow Lake numbers P, E, E, P: the groups are not contiguous.
            var processors = Enumerable.Range(0, 4).Select(i => new ProcessorRef(0, (byte)i, i)).ToList();
            var classes = processors.ToDictionary(p => p, p => (byte)(p.GlobalIndex is 0 or 3 ? 1 : 0));

            var map = CoreMap.From(CpuTopologySnapshot.Create(processors, efficiencyClasses: classes));

            Assert.Equal(["P-core", "E-core"], map.Groups.Select(group => group.Name));
            Assert.Equal([0, 3], map.Groups[0].Indexes);
            Assert.Equal([1, 2], map.Groups[1].Indexes);
        }

        [Fact]
        public void From_NamesCcdsWhenThereIsMoreThanOneLastLevelCache()
        {
            var map = CoreMap.From(TopologyFixtures.Amd([8, 8], null));

            Assert.Equal(["CCD 0", "CCD 1"], map.Groups.Select(group => group.Name));
            Assert.All(map.Groups, group => Assert.Equal(CoreTier.Standard, group.Tier));
            Assert.Equal(16, map.Groups[1].Indexes[0]);
        }

        [Fact]
        public void From_MakesOneGroupOtherwise()
        {
            var map = CoreMap.From(TopologyFixtures.Amd([8], null));

            var group = Assert.Single(map.Groups);
            Assert.Equal("Core", group.Name);
        }

        [Fact]
        public void Presets_ListTheGroupsThenWithoutCore0ThenAll()
        {
            var map = CoreMap.From(TopologyFixtures.IntelHybrid(2, 2));

            Assert.Equal(["P-core", "E-core", "Without core 0", "All"], map.Presets.Select(preset => preset.Name));
            Assert.Equal([2, 3, 4, 5], map.Presets[2].Cores);
            Assert.Equal([0, 1, 2, 3, 4, 5], map.Presets[3].Cores);
        }

        [Fact]
        public void Presets_LeaveTheSingleGroupOut()
        {
            var map = CoreMap.From(TopologyFixtures.Amd([4], null));

            Assert.Equal(["Without core 0", "All"], map.Presets.Select(preset => preset.Name));
        }

        [Fact]
        public void Describe_SaysWhatIsChosen()
        {
            var map = CoreMap.From(TopologyFixtures.IntelHybrid(8, 8));

            Assert.Equal("Not touched", map.Describe(null));
            Assert.Equal("No core chosen", map.Describe([]));
            Assert.Equal("E-core", map.Describe([23, 22, 21, 20, 19, 18, 17, 16]));
            Assert.Equal("Cores 0–3, 8", map.Describe([8, 3, 2, 1, 0]));
        }

        [Theory]
        [InlineData(new int[0], "")]
        [InlineData(new[] { 5 }, "5")]
        [InlineData(new[] { 3, 2 }, "2–3")]
        [InlineData(new[] { 0, 2, 3, 4, 7, 7 }, "0, 2–4, 7")]
        public void Ranges_JoinsConsecutiveCores(int[] cores, string expected) => Assert.Equal(expected, CoreMap.Ranges(cores));
    }
}
