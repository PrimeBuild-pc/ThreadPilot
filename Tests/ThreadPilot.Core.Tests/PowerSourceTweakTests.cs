namespace ThreadPilot.Core.Tests
{
    using Microsoft.Extensions.Logging.Abstractions;
    using Microsoft.Win32;
    using Moq;
    using ThreadPilot.Services;

    /// <summary>
    /// Core parking, C-States and USB Selective Suspend: Windows keeps one value while plugged in and one on battery, and a
    /// power mode per source that replaces the core parking of the plan.
    /// </summary>
    public sealed class PowerSourceTweakTests
    {
        private static readonly Guid Plan = new("fb5220ff-7e1a-47aa-9a42-50ffbf45c673");
        private static readonly Guid OtherPlan = new("381b4222-f694-41f0-9685-ff5bb260df2e");
        private static readonly Guid BestPerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");
        private static readonly Guid Efficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");

        private static readonly Guid Processor = new("54533251-82be-4824-96c1-47b60b740d00");
        private static readonly Guid MinCores = new("0cc5b647-c1df-4637-891a-dec35c318583");
        private static readonly Guid IdleDisable = new("5d76a2ca-e8c0-402f-a133-2158492d58ad");
        private static readonly Guid Usb = new("2a737441-1930-4402-8d77-b2bebba308a3");
        private static readonly Guid UsbSuspend = new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");

        [Fact]
        public async Task CoreParking_On_IsWrittenForBothPowerSources_InThePlanAndTheModeOfEach()
        {
            var power = new FakePower { Modes = { [PowerSource.PluggedIn] = BestPerformance, [PowerSource.OnBattery] = Efficiency } };
            power.Values[Id(Plan, MinCores, PowerSource.PluggedIn)] = 10;
            power.Values[Id(Plan, MinCores, PowerSource.OnBattery)] = 5;
            power.Values[Id(BestPerformance, MinCores, PowerSource.PluggedIn)] = 50;
            power.Values[Id(BestPerformance, MinCores, PowerSource.OnBattery)] = 50;
            power.Values[Id(Efficiency, MinCores, PowerSource.PluggedIn)] = 25;
            power.Values[Id(Efficiency, MinCores, PowerSource.OnBattery)] = 25;
            var service = Service(power);

            Assert.True(await service.SetCoreParkingAsync(true));

            Assert.Equal(100u, power.Values[Id(Plan, MinCores, PowerSource.PluggedIn)]);
            Assert.Equal(100u, power.Values[Id(Plan, MinCores, PowerSource.OnBattery)]);
            Assert.Equal(100u, power.Values[Id(BestPerformance, MinCores, PowerSource.PluggedIn)]);
            Assert.Equal(100u, power.Values[Id(Efficiency, MinCores, PowerSource.OnBattery)]);
            Assert.Equal(50u, power.Values[Id(BestPerformance, MinCores, PowerSource.OnBattery)]); // not the mode of that source
            Assert.Equal(25u, power.Values[Id(Efficiency, MinCores, PowerSource.PluggedIn)]);
            Assert.Equal([Plan], power.Activated);
            var status = await service.GetCoreParkingStatusAsync();
            Assert.True(status is { IsAvailable: true, IsEnabled: true, PowerSources: null });

            Assert.True(await service.SetCoreParkingAsync(false));

            Assert.Equal(10u, power.Values[Id(Plan, MinCores, PowerSource.PluggedIn)]);
            Assert.Equal(5u, power.Values[Id(Plan, MinCores, PowerSource.OnBattery)]);
            Assert.Equal(50u, power.Values[Id(BestPerformance, MinCores, PowerSource.PluggedIn)]);
            Assert.Equal(25u, power.Values[Id(Efficiency, MinCores, PowerSource.OnBattery)]);
            Assert.False((await service.GetCoreParkingStatusAsync()).IsEnabled);
        }

        [Fact]
        public async Task CoreParking_AppliedOnlyWhilePluggedIn_IsNotShownAsApplied()
        {
            var power = new FakePower();
            power.Values[Id(Plan, MinCores, PowerSource.PluggedIn)] = 100;
            power.Values[Id(Plan, MinCores, PowerSource.OnBattery)] = 25;

            var status = await Service(power).GetCoreParkingStatusAsync();

            Assert.False(status.IsEnabled);
            Assert.Equal((true, false), status.PowerSources);
        }

        [Fact]
        public async Task CoreParking_StatusReadsTheModeOfEachPowerSource()
        {
            var power = new FakePower { Modes = { [PowerSource.OnBattery] = Efficiency } };
            power.Values[Id(Plan, MinCores, PowerSource.PluggedIn)] = 100;
            power.Values[Id(Plan, MinCores, PowerSource.OnBattery)] = 100;
            power.Values[Id(Efficiency, MinCores, PowerSource.PluggedIn)] = 25;
            power.Values[Id(Efficiency, MinCores, PowerSource.OnBattery)] = 25;

            Assert.Equal((true, false), (await Service(power).GetCoreParkingStatusAsync()).PowerSources);
        }

        [Fact]
        public async Task CStates_Off_IsWrittenForBothPowerSources_AndHalfOfItStillCountsAsOn()
        {
            var power = new FakePower();
            power.Values[Id(Plan, IdleDisable, PowerSource.PluggedIn)] = 1;
            power.Values[Id(Plan, IdleDisable, PowerSource.OnBattery)] = 0;
            var service = Service(power);

            var before = await service.GetCStatesStatusAsync();
            Assert.True(before.IsEnabled);
            Assert.Equal((false, true), before.PowerSources);

            Assert.True(await service.SetCStatesAsync(false));

            Assert.Equal(1u, power.Values[Id(Plan, IdleDisable, PowerSource.OnBattery)]);
            Assert.Equal([Plan], power.Activated);
            Assert.True(await service.GetCStatesStatusAsync() is { IsEnabled: false, PowerSources: null });
        }

        [Fact]
        public async Task UsbSelectiveSuspend_Off_IsWrittenForBothPowerSources()
        {
            var power = new FakePower();
            power.Values[new(Plan, Usb, UsbSuspend, PowerSource.PluggedIn)] = 1;
            power.Values[new(Plan, Usb, UsbSuspend, PowerSource.OnBattery)] = 1;
            var service = Service(power);

            Assert.True(await service.SetUsbSelectiveSuspendAsync(false));

            Assert.All(power.Values.Values, value => Assert.Equal(0u, value));
            Assert.True(await service.GetUsbSelectiveSuspendStatusAsync() is { IsEnabled: false, PowerSources: null });
        }

        [Fact]
        public async Task WithoutABattery_TheBatteryValueIsLeftAloneAndDoesNotCount()
        {
            var power = new FakePower { HasBattery = false };
            power.Values[Id(Plan, MinCores, PowerSource.PluggedIn)] = 10;
            power.Values[Id(Plan, MinCores, PowerSource.OnBattery)] = 10;
            var service = Service(power);

            Assert.True(await service.SetCoreParkingAsync(true));

            Assert.Equal(10u, power.Values[Id(Plan, MinCores, PowerSource.OnBattery)]);
            Assert.True(await service.GetCoreParkingStatusAsync() is { IsEnabled: true, PowerSources: null });
        }

        [Fact]
        public async Task AFailedBatteryWrite_IsAFailure_ButTheValueAlreadyWrittenIsApplied()
        {
            var power = new FakePower { ReadOnly = PowerSource.OnBattery };
            power.Values[Id(Plan, MinCores, PowerSource.PluggedIn)] = 10;
            power.Values[Id(Plan, MinCores, PowerSource.OnBattery)] = 10;
            var service = Service(power);

            Assert.False(await service.SetCoreParkingAsync(true));

            Assert.Equal([Plan], power.Activated);
            Assert.Equal((true, false), (await service.GetCoreParkingStatusAsync()).PowerSources);
        }

        [Fact]
        public async Task ValuesAlreadyRight_AreNotRecordedOrWrittenAgain()
        {
            var power = new FakePower();
            power.Values[Id(Plan, IdleDisable, PowerSource.PluggedIn)] = 0;
            power.Values[Id(Plan, IdleDisable, PowerSource.OnBattery)] = 0;

            Assert.True(await Service(power).SetCStatesAsync(true));

            Assert.Empty(power.Originals);
            Assert.Empty(power.Activated);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void RestorePowerSetting_PutsBackTheValueOfThatPowerSourceOnly(bool onBattery)
        {
            var source = onBattery ? PowerSource.OnBattery : PowerSource.PluggedIn;
            var power = new FakePower();
            power.Values[Id(Plan, IdleDisable, PowerSource.PluggedIn)] = 1;
            power.Values[Id(Plan, IdleDisable, PowerSource.OnBattery)] = 1;

            Assert.True(SystemTweaksService.RestorePowerSetting(power, Id(Plan, IdleDisable, source), 0, 1, null));

            var other = onBattery ? PowerSource.PluggedIn : PowerSource.OnBattery;
            Assert.Equal((0u, 1u), (power.Values[Id(Plan, IdleDisable, source)], power.Values[Id(Plan, IdleDisable, other)]));
            Assert.Equal([Plan], power.Activated);
        }

        [Fact]
        public void RestorePowerSetting_LeavesAValueSomethingElseChangedSince_AndDoesNotReapplyAnotherPlan()
        {
            var power = new FakePower();
            power.Values[Id(OtherPlan, MinCores, PowerSource.OnBattery)] = 40;
            power.Values[Id(OtherPlan, MinCores, PowerSource.PluggedIn)] = 100;

            Assert.False(SystemTweaksService.RestorePowerSetting(power, Id(OtherPlan, MinCores, PowerSource.OnBattery), 10, 100, null));
            Assert.Equal(40u, power.Values[Id(OtherPlan, MinCores, PowerSource.OnBattery)]);

            Assert.True(SystemTweaksService.RestorePowerSetting(power, Id(OtherPlan, MinCores, PowerSource.PluggedIn), 10, 100, null));
            Assert.Equal(10u, power.Values[Id(OtherPlan, MinCores, PowerSource.PluggedIn)]);
            Assert.Empty(power.Activated);
        }

        [Theory]
        [InlineData(0, true)]
        [InlineData(1, true)]
        [InlineData(8 | 1, true)] // charging
        [InlineData(128, false)]
        [InlineData(255, true)] // unknown: writing a battery value a PC never uses is harmless, missing one is not
        public void HasSystemBattery_ReadsTheNoBatteryFlag(byte flag, bool expected) =>
            Assert.Equal(expected, WindowsPowerSettings.HasSystemBattery(flag));

        [Fact]
        public void RecordedNames_KeepTheOldFormForPluggedInValues_AndRoundTrip()
        {
            var pluggedIn = Id(Plan, MinCores, PowerSource.PluggedIn);
            var onBattery = pluggedIn with { Source = PowerSource.OnBattery };

            Assert.Equal($"{Plan:D}/{Processor:D}/{MinCores:D}", WindowsTweakHistory.PowerSettingName(pluggedIn));
            Assert.Equal(pluggedIn, WindowsTweakHistory.ParsePowerSettingName(WindowsTweakHistory.PowerSettingName(pluggedIn)));
            Assert.Equal(onBattery, WindowsTweakHistory.ParsePowerSettingName(WindowsTweakHistory.PowerSettingName(onBattery)));
            Assert.Null(WindowsTweakHistory.ParsePowerSettingName("/battery"));
            Assert.Null(WindowsTweakHistory.ParsePowerSettingName($"{Plan:D}/{Processor:D}"));
        }

        [Fact]
        public void ForgetPlan_RemovesOnlyThatPlan_AndLeavesNoEmptyKeys()
        {
            var path = $@"Software\ThreadPilot.Tests.{Guid.NewGuid():N}";
            using var root = Registry.CurrentUser.CreateSubKey(path);
            try
            {
                using (var plans = root.CreateSubKey(@"ImportedPlans\S-1"))
                using (var settings = root.CreateSubKey(@"PowerSettings\S-1"))
                {
                    plans.SetValue(Plan.ToString("D"), "{}");
                    settings.SetValue(WindowsTweakHistory.PowerSettingName(Id(Plan, MinCores, PowerSource.PluggedIn)), "{}");
                    settings.SetValue(WindowsTweakHistory.PowerSettingName(Id(Plan, MinCores, PowerSource.OnBattery)), "{}");
                    settings.SetValue(WindowsTweakHistory.PowerSettingName(Id(OtherPlan, MinCores, PowerSource.PluggedIn)), "{}");
                }

                WindowsTweakHistory.ForgetPlan(root, "S-1", Plan.ToString("D").ToUpperInvariant());

                Assert.Equal(["PowerSettings"], root.GetSubKeyNames());
                using (var settings = root.OpenSubKey(@"PowerSettings\S-1"))
                {
                    Assert.Equal([WindowsTweakHistory.PowerSettingName(Id(OtherPlan, MinCores, PowerSource.PluggedIn))], settings!.GetValueNames());
                }

                WindowsTweakHistory.ForgetPlan(root, "S-1", OtherPlan.ToString("D"));
                Assert.Empty(root.GetSubKeyNames());
                WindowsTweakHistory.ForgetPlan(root, "S-1", OtherPlan.ToString("D")); // nothing recorded: no error
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(path);
            }
        }

        private static PowerSettingId Id(Guid scheme, Guid setting, PowerSource source) => new(scheme, Processor, setting, source);

        private static SystemTweaksService Service(FakePower power) =>
            new(NullLogger<SystemTweaksService>.Instance, Mock.Of<IElevationService>(service => service.IsRunningAsAdministrator()), new Mock<IGameModeService>().Object)
            {
                PowerSettings = power,
            };

        private sealed class FakePower : IPowerSettings
        {
            public Dictionary<PowerSettingId, uint> Values { get; } = [];

            public Dictionary<PowerSource, Guid> Modes { get; } = [];

            public Dictionary<PowerSettingId, uint> Originals { get; } = [];

            public List<Guid> Activated { get; } = [];

            public PowerSource? ReadOnly { get; init; }

            public bool HasBattery { get; init; } = true;

            public bool TryGetActivePlan(out Guid plan, out string? error)
            {
                (plan, error) = (Plan, null);
                return true;
            }

            public Guid GetPowerMode(PowerSource source) => this.Modes.GetValueOrDefault(source);

            public bool TryRead(PowerSettingId id, out uint value, out string? error)
            {
                var found = this.Values.TryGetValue(id, out value);
                error = found ? null : "not found";
                return found;
            }

            public bool TryWrite(PowerSettingId id, uint value, out string? error)
            {
                error = id.Source == this.ReadOnly ? "denied" : null;
                if (error == null)
                {
                    this.Values[id] = value;
                }

                return error == null;
            }

            public bool TryActivate(Guid plan, out string? error)
            {
                error = null;
                this.Activated.Add(plan);
                return true;
            }

            public uint? ReadOriginal(PowerSettingId id) => this.Originals.TryGetValue(id, out var value) ? value : null;

            public void Record(PowerSettingId id, uint current, uint desired) => this.Originals.TryAdd(id, current);

            public void Confirm(PowerSettingId id, uint written)
            {
            }
        }
    }
}
