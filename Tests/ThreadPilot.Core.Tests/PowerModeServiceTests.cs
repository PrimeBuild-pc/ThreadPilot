/*
 * ThreadPilot - power mode service unit tests.
 */
namespace ThreadPilot.Core.Tests
{
    using Microsoft.Extensions.Logging.Abstractions;
    using ThreadPilot.Services;

    public sealed class PowerModeServiceTests
    {
        private static readonly Guid Balanced = PowerModeService.Balanced;
        private static readonly Guid Performance = PowerModeService.BestPerformance;
        private static readonly Guid Efficiency = PowerModeService.BestEfficiency;

        private readonly Dictionary<PowerSource, Guid> modes = new()
        {
            [PowerSource.PluggedIn] = Balanced,
            [PowerSource.OnBattery] = Efficiency,
        };

        private readonly Dictionary<PowerSource, PowerModeChange> saved = new();

        private PowerSource source = PowerSource.PluggedIn;

        [Fact]
        public void ApplyRule_PutsBackTheModeItReplaced()
        {
            var service = this.Create();

            service.ApplyRule(Performance);
            Assert.Equal(Performance, this.modes[PowerSource.PluggedIn]);

            service.ApplyRule(null);
            Assert.Equal(Balanced, this.modes[PowerSource.PluggedIn]);
        }

        [Fact]
        public void ApplyRule_KeepsAModeChosenByTheUserMeanwhile()
        {
            var service = this.Create();
            service.ApplyRule(Performance);
            this.modes[PowerSource.PluggedIn] = Efficiency;

            service.ApplyRule(null);

            Assert.Equal(Efficiency, this.modes[PowerSource.PluggedIn]);
        }

        [Fact]
        public void ApplyRule_RestoresEachPowerSourceWhileThePcRunsOnIt()
        {
            var service = this.Create();
            service.ApplyRule(Performance);
            this.source = PowerSource.OnBattery;

            service.ApplyRule(null);
            Assert.Equal(Performance, this.modes[PowerSource.PluggedIn]);
            Assert.Equal(Efficiency, this.modes[PowerSource.OnBattery]);

            this.source = PowerSource.PluggedIn;
            service.ApplyRule(null);
            Assert.Equal(Balanced, this.modes[PowerSource.PluggedIn]);
        }

        // Windows changes only the mode of the power source in use: the other one waits, also across a restart of the app.
        [Fact]
        public void ARestartedApp_PutsBackTheModeARuleLeftOnTheOtherPowerSource()
        {
            this.Create().ApplyRule(Performance);
            this.source = PowerSource.OnBattery;
            var restarted = this.Create();

            restarted.ApplyRule(null);
            Assert.Equal(Performance, this.modes[PowerSource.PluggedIn]);

            this.source = PowerSource.PluggedIn;
            restarted.ApplyRule(null);
            Assert.Equal(Balanced, this.modes[PowerSource.PluggedIn]);
            Assert.Empty(this.saved);
        }

        [Fact]
        public void ARestartedApp_KeepsTheModeTheUserChose()
        {
            var service = this.Create();
            service.ApplyRule(Performance);
            service.Select(Efficiency);

            this.Create().ApplyRule(null);

            Assert.Equal(Efficiency, this.modes[PowerSource.PluggedIn]);
            Assert.Empty(this.saved);
        }

        [Fact]
        public void ApplyRule_DoesNothingWithoutModernStandby()
        {
            var service = this.Create(supported: false);

            service.ApplyRule(Performance);

            Assert.Equal(Balanced, this.modes[PowerSource.PluggedIn]);
        }

        [Fact]
        public void GetStatus_ReportsBothModes_AndTheOneARuleReplacedOnThisSource()
        {
            var service = this.Create();
            Assert.Equal(new PowerModeStatus(true, false, Balanced, Efficiency, null), service.GetStatus());

            service.ApplyRule(Performance);
            Assert.Equal(new PowerModeStatus(true, false, Performance, Efficiency, Balanced), service.GetStatus());

            this.source = PowerSource.OnBattery;
            Assert.Equal(new PowerModeStatus(true, true, Performance, Efficiency, null), service.GetStatus());

            this.source = PowerSource.PluggedIn;
            this.modes[PowerSource.PluggedIn] = Efficiency;
            Assert.Equal(new PowerModeStatus(true, false, Efficiency, Efficiency, null), service.GetStatus());
        }

        /// <summary>Screen readers announce a list entry by its text: it must be the name, not the record's fields.</summary>
        [Fact]
        public void PowerModeOption_IsAnnouncedByItsName()
        {
            Assert.Equal("Balanced", new PowerModeOption(Balanced.ToString("D"), "Balanced").ToString());
        }

        // For about half a second after the charger is plugged in, the mode in effect is still the one of the battery.
        [Fact]
        public void TheChosenMode_WinsOverTheOneStillInEffect()
        {
            Assert.Equal(Balanced, WindowsPowerSettings.ChosenOr(() => (0, Balanced), () => Efficiency));
        }

        [Fact]
        public void TheModeInEffect_IsReadWhenWindowsCannotTellTheChosenOne()
        {
            Assert.Equal(Efficiency, WindowsPowerSettings.ChosenOr(() => (1, Performance), () => Efficiency));
            Assert.Equal(Efficiency, WindowsPowerSettings.ChosenOr(() => throw new EntryPointNotFoundException(), () => Efficiency));
        }

        private PowerModeService Create(bool supported = true) => new(NullLogger<PowerModeService>.Instance)
        {
            ReadIsSupported = () => supported,
            ReadSource = () => this.source,
            ReadHasBattery = () => true,
            ReadMode = power => this.modes[power],
            WriteMode = mode =>
            {
                this.modes[this.source] = mode;
                return 0;
            },
            Record = (_, _, _) => { },
            LoadReplaced = power => this.saved.GetValueOrDefault(power),
            SaveReplaced = (power, change) =>
            {
                if (change == null)
                {
                    this.saved.Remove(power);
                }
                else
                {
                    this.saved[power] = change;
                }
            },
        };
    }
}
