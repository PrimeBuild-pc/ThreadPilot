/*
 * ThreadPilot - Anti-stutter power plan preset tests (issue #217).
 */
namespace ThreadPilot.Core.Tests
{
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.Services.Abstractions;
    using ThreadPilot.ViewModels;

    public sealed class AntiStutterPresetTests
    {
        private const string ActivePlan = "381b4222-f694-41f0-9685-ff5bb260df2e";

        private const string AmdBrand = "AMD Ryzen 7 5800X3D 8-Core Processor";
        private const string IntelBrand = "Intel(R) Core(TM) Ultra 7 258V";

        private static readonly CpuTopologySnapshot Amd = TopologyFixtures.Amd([8], null);
        private static readonly CpuTopologySnapshot Hybrid = TopologyFixtures.IntelHybrid(4, 4);

        [Theory]
        [InlineData(false, 0u)]
        [InlineData(true, 1u)]
        public void Values_OnAmd_AddBoostAndOnlyIdleDisableDiffers(bool cStatesOff, uint idleDisable)
        {
            var values = AntiStutterPreset.Values(Amd, AmdBrand, cStatesOff).ToDictionary(v => v.Setting, v => v.Value);

            Assert.Equal(idleDisable, values[AntiStutterPreset.IdleDisable]);
            Assert.Equal(100u, values[AntiStutterPreset.MinProcessorState]);
            Assert.Equal(100u, values[AntiStutterPreset.MaxProcessorState]);
            Assert.Equal(100u, values[AntiStutterPreset.MinCores]);
            Assert.Equal(100u, values[AntiStutterPreset.MaxCores]);
            Assert.Equal(1u, values[AntiStutterPreset.CoolingPolicy]);
            Assert.Equal(2u, values[AntiStutterPreset.BoostMode]);
            Assert.False(values.ContainsKey(AntiStutterPreset.MinCoresClass1));
        }

        [Fact]
        public void Values_OnHybridIntel_ParkBothCoreClassesAndLeaveAmdSettingsAlone()
        {
            var settings = AntiStutterPreset.Values(Hybrid, IntelBrand, cStatesOff: false).Select(v => v.Setting).ToList();

            Assert.Contains(AntiStutterPreset.MinCoresClass1, settings);
            Assert.Contains(AntiStutterPreset.EnergyPerformanceClass1, settings);
            Assert.DoesNotContain(AntiStutterPreset.BoostMode, settings);
        }

        // Measured on one Core Ultra 7 258V (two classes) under a light load: P-core clock 66-71 % of nominal with the preset and
        // 91-94 % with the class 1 minimum at 100 too on battery; 67-76 % and 94-102 % on mains.
        [Theory]
        [InlineData("893dee8e-2bef-41e0-89c6-b55d0929964d")] // PROCTHROTTLEMIN1
        [InlineData("bc5038f7-23e0-4960-96da-33abaf5935ed")] // PROCTHROTTLEMAX1
        public void Values_OnHybridIntel_AlsoHoldThePerformanceCoresAtFullState(string setting)
        {
            Assert.Contains(AntiStutterPreset.Values(Hybrid, IntelBrand, cStatesOff: false), v => v.Setting == new Guid(setting) && v.Value == 100u);
            Assert.DoesNotContain(new Guid(setting), AntiStutterPreset.Values(Amd, AmdBrand, cStatesOff: false).Select(v => v.Setting));
            Assert.DoesNotContain(new Guid(setting), AntiStutterPreset.Values(Amd, IntelBrand, cStatesOff: false).Select(v => v.Setting)); // one core type
        }

        [Fact]
        public void Values_WithThreeIntelCoreTypes_AlsoHoldClass2()
        {
            var threeTypes = CpuTopologySnapshot.Create(
                Hybrid.LogicalProcessors,
                efficiencyClasses: Hybrid.LogicalProcessors.ToDictionary(p => p, p => (byte)(p.GlobalIndex % 3)));
            var class2 = new[] { AntiStutterPreset.MinProcessorStateClass2, AntiStutterPreset.MaxProcessorStateClass2 };
            List<Guid> Class2(CpuTopologySnapshot topology) => AntiStutterPreset
                .Values(topology, IntelBrand, cStatesOff: false).Where(v => v.Value == 100).Select(v => v.Setting).Intersect(class2).ToList();

            Assert.Equal(class2, Class2(threeTypes));
            Assert.Empty(Class2(Hybrid));
            Assert.All(class2, setting => Assert.False(AntiStutterPreset.IsRequired(setting))); // older Windows lacks them: skipped
        }

        [Theory]
        [InlineData("48e6b7a6-50f5-4782-a5d4-53bb8f07e226")] // USB selective suspend
        [InlineData("d4e98f31-5ffe-4ce1-be31-1b38b384c009")] // USB 3 link power management
        [InlineData("ee12f906-d277-404b-b6da-e5fa1a576df5")] // PCI Express link state power management
        [InlineData("12bbebe6-58d6-4636-95bb-3217ef867c1a")] // wireless adapter power saving
        [InlineData("6738e2c4-e8a5-4a42-b16a-e040e769756e")] // turn off hard disk
        [InlineData("29f6c1db-86da-48c5-9fdb-f2b67b1f44da")] // sleep after
        [InlineData("9d7815a6-7ee4-497e-8888-515a05f02364")] // hibernate after
        public void Values_InBothVariants_TurnOffThePlanPowerSaving(string setting)
        {
            foreach (var cStatesOff in new[] { false, true })
            {
                Assert.Contains(AntiStutterPreset.Values(Hybrid, IntelBrand, cStatesOff), v => v.Setting == new Guid(setting) && v.Value == 0u);
            }
        }

        [Fact]
        public async Task Create_WhenThePcDoesNotHaveASetting_SkipsItAndKeepsThePlan()
        {
            var runner = new FakePowerCfg { MissingSetting = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226" };

            var result = await Service(runner, []).CreateAntiStutterPlanAsync(false, Amd);

            Assert.True(result.Success);
            Assert.Equal(1, result.SkippedSettings);
            Assert.DoesNotContain(runner.Commands, c => c.StartsWith("/delete", StringComparison.Ordinal));
        }

        [Theory]
        [InlineData("48e6b7a6-50f5-4782-a5d4-53bb8f07e226", false)] // present on this PC but refuses the value
        [InlineData("893dee8e-2bef-41e0-89c6-b55d0929964c", true)] // minimum processor state is required, even when missing
        public async Task Create_WhenAPresentOrRequiredSettingFails_DeletesTheNewCopy(string setting, bool missing)
        {
            var runner = missing ? new FakePowerCfg { MissingSetting = setting } : new FakePowerCfg { RejectedSetting = setting };

            var result = await Service(runner, []).CreateAntiStutterPlanAsync(false, Amd);

            Assert.False(result.Success);
            Assert.Contains($"/delete {AntiStutterPreset.GuidFor(false)}", runner.Commands);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Create_CopiesTheActivePlanAndWritesAcAndDcWithoutActivating(bool cStatesOff)
        {
            var runner = new FakePowerCfg();
            var tracked = new List<string>();
            var guid = AntiStutterPreset.GuidFor(cStatesOff);

            var result = await Service(runner, tracked).CreateAntiStutterPlanAsync(cStatesOff, Amd);

            Assert.True(result.Success);
            Assert.False(result.AlreadyExisted);
            Assert.Contains($"/duplicatescheme {ActivePlan} {guid}", runner.Commands);
            foreach (var (subgroup, setting, value) in AntiStutterPreset.Values(Amd, AmdBrand, cStatesOff))
            {
                var tail = $"{guid} {subgroup} {setting} {value}";
                Assert.Contains($"/setacvalueindex {tail}", runner.Commands);
                Assert.Contains($"/setdcvalueindex {tail}", runner.Commands);
            }

            Assert.DoesNotContain(runner.Commands, c => c.StartsWith("/setactive", StringComparison.Ordinal));
            Assert.DoesNotContain(runner.Commands, c => c.StartsWith("/set", StringComparison.Ordinal) && c.Contains(ActivePlan, StringComparison.Ordinal));
            Assert.Equal([guid], tracked);
        }

        [Fact]
        public async Task Create_WhenThePlanExists_RewritesItInsteadOfAddingACopy()
        {
            var guid = AntiStutterPreset.GuidFor(false);
            var runner = new FakePowerCfg { ExtraPlan = guid };

            var result = await Service(runner, []).CreateAntiStutterPlanAsync(false, Amd);

            Assert.True(result.Success);
            Assert.True(result.AlreadyExisted);
            Assert.DoesNotContain(runner.Commands, c => c.StartsWith("/duplicatescheme", StringComparison.Ordinal));
            Assert.Contains(runner.Commands, c => c.StartsWith("/setacvalueindex " + guid, StringComparison.Ordinal));
        }

        [Fact]
        public async Task Create_WhenAValueCannotBeWritten_DeletesTheNewCopy()
        {
            var runner = new FakePowerCfg { FailingVerb = "/setdcvalueindex" };
            var tracked = new List<string>();

            var result = await Service(runner, tracked).CreateAntiStutterPlanAsync(false, Amd);

            Assert.False(result.Success);
            Assert.Contains("/setdcvalueindex", result.Error, StringComparison.Ordinal); // shown to the user
            Assert.Contains($"/delete {AntiStutterPreset.GuidFor(false)}", runner.Commands);
            Assert.Empty(tracked);
        }

        [Fact]
        public async Task CreateCommand_AsksWithTheWarningsAndDoesNothingWhenDeclined()
        {
            var plans = new Mock<IPowerPlanService>();
            var topology = new Mock<ICpuTopologyProvider>();
            topology.Setup(t => t.GetTopologySnapshotAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Amd);
            string? asked = null;
            var viewModel = new PowerPlanViewModel(NullLogger<PowerPlanViewModel>.Instance, plans.Object, cpuTopologyProvider: topology.Object)
            {
                CpuBrand = () => AmdBrand,
                Confirm = (message, _) =>
                {
                    asked = message;
                    return false;
                },
            };

            await viewModel.CreateCStatesOffPlanCommand.ExecuteAsync(null);

            Assert.Contains("C-States", asked, StringComparison.Ordinal);
            Assert.Contains("Global C-State Control", asked, StringComparison.Ordinal);
            plans.Verify(p => p.CreateAntiStutterPlanAsync(It.IsAny<bool>(), It.IsAny<CpuTopologySnapshot>()), Times.Never);
        }

        [Fact]
        public async Task Create_ForgetsRecordsOfAnEarlierCopy_ButKeepsThoseOfAnExistingPreset()
        {
            var guid = AntiStutterPreset.GuidFor(false);
            var forgotten = new List<string>();

            Assert.True((await Service(new FakePowerCfg { ExtraPlan = guid }, [], forgotten).CreateAntiStutterPlanAsync(false, Amd)).Success);
            Assert.Empty(forgotten);

            Assert.True((await Service(new FakePowerCfg(), [], forgotten).CreateAntiStutterPlanAsync(false, Amd)).Success);
            Assert.Equal([guid], forgotten);
        }

        // Windows keeps running the old values of the active plan until it is set active again.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Create_WhenThePresetIsActive_AppliesTheNewValues(bool active)
        {
            var guid = AntiStutterPreset.GuidFor(false);
            var runner = new FakePowerCfg { ExtraPlan = guid, ExtraPlanIsActive = active };

            Assert.True((await Service(runner, []).CreateAntiStutterPlanAsync(false, Amd)).Success);

            Assert.Equal(active, runner.Commands[^1] == $"/setactive {guid}");
            Assert.Equal(active ? 1 : 0, runner.Commands.Count(command => command.StartsWith("/setactive", StringComparison.Ordinal)));
        }

        private static PowerPlanService Service(IProcessRunner runner, List<string> tracked, List<string>? forgotten = null) =>
            new(NullLogger<PowerPlanService>.Instance, new Mock<IEnhancedLoggingService>().Object, runner)
            {
                CpuBrand = () => AmdBrand,
                ReadPlanName = _ => null,
                ForgetPlan = id => forgotten?.Add(id),
                TrackCreatedPlanAsync = (id, _, _) =>
                {
                    tracked.Add(id);
                    return Task.CompletedTask;
                },
            };

        private sealed class FakePowerCfg : IProcessRunner
        {
            public List<string> Commands { get; } = [];

            public string? ExtraPlan { get; init; }

            public bool ExtraPlanIsActive { get; init; }

            public string? FailingVerb { get; init; }

            /// <summary>Gets a setting this PC does not have: writing and querying it both fail.</summary>
            public string? MissingSetting { get; init; }

            /// <summary>Gets a setting that exists but refuses the value.</summary>
            public string? RejectedSetting { get; init; }

            public Task<ProcessRunResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout)
            {
                this.Commands.Add(string.Join(' ', arguments));
                var output = string.Empty;
                if (arguments[0] == "/list")
                {
                    output = $"Power Scheme GUID: {ActivePlan}  (Balanced){(this.ExtraPlanIsActive ? string.Empty : " *")}";
                    if (this.ExtraPlan != null)
                    {
                        output += $"\nPower Scheme GUID: {this.ExtraPlan}  (ThreadPilot Anti-stutter){(this.ExtraPlanIsActive ? " *" : string.Empty)}";
                    }
                }

                var fails = arguments[0] == this.FailingVerb
                    || (this.MissingSetting != null && arguments.Contains(this.MissingSetting))
                    || (this.RejectedSetting != null && arguments[0].EndsWith("valueindex", StringComparison.Ordinal) && arguments.Contains(this.RejectedSetting));
                return Task.FromResult(new ProcessRunResult(fails ? 1 : 0, output, string.Empty));
            }
        }
    }
}
