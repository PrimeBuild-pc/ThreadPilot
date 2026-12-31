namespace ThreadPilot.Core.Tests
{
    using Microsoft.Win32;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using GpuMsiTarget = ThreadPilot.Services.SystemTweaksService.GpuMsiTarget;

    /// <summary>The GPU MSI Mode switch: which GPUs it may write and what state it shows.</summary>
    public sealed class SystemTweaksGpuMsiTests
    {
        private const InterruptSupport LineAndMsi = InterruptSupport.LineBased | InterruptSupport.Msi;

        [Theory]
        [InlineData(LineAndMsi, true, true)]
        [InlineData(InterruptSupport.Msi, true, false)]
        [InlineData(InterruptSupport.LineBased, false, true)] // off is the way out of a wrong value
        [InlineData(null, true, true)] // unreadable: the registry decides, as before
        public void Select_FollowsWhatTheHardwareSupports(InterruptSupport? support, bool turnsOn, bool turnsOff)
        {
            GpuMsiTarget[] gpus = [Gpu("a", 0, support)];

            Assert.Equal(turnsOn ? 1 : 0, SystemTweaksService.SelectGpuMsiTargets(gpus, enable: true).Count);
            Assert.Equal(turnsOff ? 1 : 0, SystemTweaksService.SelectGpuMsiTargets(gpus, enable: false).Count);
        }

        [Fact]
        public void Select_LeavesOutAGpuThatIsNotWorking()
        {
            GpuMsiTarget[] gpus = [Gpu("a", 0, LineAndMsi, working: false), Gpu("b", 0, LineAndMsi)];

            Assert.Equal("b", Assert.Single(SystemTweaksService.SelectGpuMsiTargets(gpus, enable: true)).Path);
        }

        [Fact]
        public void Status_GpuThatStartsAtZeroCanBeTurnedOn()
        {
            var status = SystemTweaksService.GetGpuMsiStatus([Gpu("a", 0, LineAndMsi)]);

            Assert.True(status.IsAvailable);
            Assert.False(status.IsEnabled);
            Assert.Null(status.ErrorMessage);
        }

        [Fact]
        public void Status_MsiOnlyGpuIsLockedOnWithAReason()
        {
            var status = SystemTweaksService.GetGpuMsiStatus([Gpu("a", 1, InterruptSupport.Msi)]);

            Assert.False(status.IsAvailable);
            Assert.True(status.IsEnabled);
            Assert.False(string.IsNullOrEmpty(status.ErrorMessage));
        }

        [Fact]
        public void Status_LockedOnGivesTheMsiOnlyReasonEvenNextToADisabledGpu()
        {
            var alone = SystemTweaksService.GetGpuMsiStatus([Gpu("a", 1, InterruptSupport.Msi)]);
            var both = SystemTweaksService.GetGpuMsiStatus([Gpu("off", 0, LineAndMsi, working: false), Gpu("a", 1, InterruptSupport.Msi)]);

            Assert.Equal(alone.ErrorMessage, both.ErrorMessage);
        }

        [Fact]
        public void Status_MsiOnlyGpuThatIsOffCanStillBeTurnedBackOn()
        {
            var status = SystemTweaksService.GetGpuMsiStatus([Gpu("a", 0, InterruptSupport.Msi)]);

            Assert.True(status.IsAvailable);
            Assert.False(status.IsEnabled);
        }

        [Fact]
        public void Status_WithoutAUsableGpuSaysWhy()
        {
            var noHardware = SystemTweaksService.GetGpuMsiStatus([Gpu("a", 0, InterruptSupport.LineBased)]);
            var none = SystemTweaksService.GetGpuMsiStatus([]);

            Assert.False(noHardware.IsAvailable);
            Assert.False(none.IsAvailable);
            Assert.False(string.IsNullOrEmpty(none.ErrorMessage));
            Assert.False(string.IsNullOrEmpty(noHardware.ErrorMessage));
            Assert.NotEqual(none.ErrorMessage, noHardware.ErrorMessage);
        }

        [Fact]
        public void Status_IgnoresAGpuWithoutMsiHardware()
        {
            var status = SystemTweaksService.GetGpuMsiStatus([Gpu("a", 0, InterruptSupport.LineBased), Gpu("b", 1, LineAndMsi)]);

            Assert.True(status.IsAvailable);
            Assert.True(status.IsEnabled);
        }

        [Fact]
        public void MixedGpus_TurnOffOnlyTheOneWithAFallback()
        {
            GpuMsiTarget[] gpus = [Gpu("integrated", 1, InterruptSupport.Msi), Gpu("discrete", 1, LineAndMsi)];

            Assert.True(SystemTweaksService.GetGpuMsiStatus(gpus).IsAvailable);
            Assert.Equal("discrete", Assert.Single(SystemTweaksService.SelectGpuMsiTargets(gpus, enable: false)).Path);
        }

        [Fact]
        public void Status_HardwareLimitsAreNotFaults()
        {
            Assert.True(SystemTweaksService.GetGpuMsiStatus([]).IsUnsupported);
            Assert.True(SystemTweaksService.GetGpuMsiStatus([Gpu("a", 0, InterruptSupport.LineBased)]).IsUnsupported);
            Assert.True(SystemTweaksService.GetGpuMsiStatus([Gpu("a", 1, InterruptSupport.Msi)]).IsUnsupported);
            Assert.False(SystemTweaksService.GetGpuMsiStatus([Gpu("a", 0, LineAndMsi)]).IsUnsupported);
        }

        [Fact]
        public void Status_AGpuThatIsNotWorkingStaysAFault()
        {
            var status = SystemTweaksService.GetGpuMsiStatus([Gpu("a", 0, LineAndMsi, working: false)]);

            Assert.False(status.IsAvailable);
            Assert.False(status.IsUnsupported);
            Assert.False(string.IsNullOrEmpty(status.ErrorMessage));
        }

        [Theory]
        [InlineData(true, true, true, true)]
        [InlineData(true, false, true, true)] // turned back on and now locked on: a success, not a rollback
        [InlineData(true, true, false, false)]
        [InlineData(false, true, false, true)]
        [InlineData(false, false, false, false)] // the driver value disappeared
        [InlineData(false, true, true, false)]
        public void ConfirmsState_ComparesWithTheRequest(bool requested, bool available, bool enabled, bool expected)
        {
            var status = new TweakStatus { IsAvailable = available, IsEnabled = enabled };

            Assert.Equal(expected, SystemTweaksService.ConfirmsState(status, requested));
        }

        private static GpuMsiTarget Gpu(string path, int value, InterruptSupport? support, bool working = true) =>
            new(
                new SystemTweaksService.RegistryTarget(path, "MSISupported", value, RegistryValueKind.DWord),
                new InterruptDevice(path, path, "Display", working, MsiCapable: true, MsiEnabled: value == 1, MessageLimit: null, Policy: 0, AffinityMask: 0, HardwareSupport: support));
    }
}
