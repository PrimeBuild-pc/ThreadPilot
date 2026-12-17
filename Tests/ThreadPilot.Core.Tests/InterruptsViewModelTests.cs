namespace ThreadPilot.Core.Tests
{
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;

    public sealed class InterruptsViewModelTests
    {
        [Fact]
        public void Verdict_NamesTheHotCoreAndSaysMovingProcessesDoesNotHelp()
        {
            var text = new Harness().CreateViewModel().DescribeVerdict(new InterruptHotCore(3, 4.2, 0.8));

            Assert.StartsWith("CPU 3 carries most driver work", text);
            Assert.Contains("Moving processes does not change this", text);
        }

        [Fact]
        public void Verdict_SaysNoCoreStandsOutWithoutAHotCore()
            => Assert.StartsWith("No core stands out", new Harness().CreateViewModel().DescribeVerdict(null));

        [Fact]
        public void StorageRow_IsReadOnlyAndSaysWhy()
        {
            var row = new Harness().CreateViewModel().CreateDeviceRow(
                Device("NVMe", deviceClass: "SCSIAdapter"),
                null,
                InterruptGuardResult.StorageController,
                InterruptGuardResult.StorageController,
                managed: false,
                logicalProcessorCount: 8);

            Assert.True(row.IsReadOnly);
            Assert.False(row.CanSetAffinity);
            Assert.False(row.CanToggleMsi);
            Assert.StartsWith("Storage controller", row.AffinityBlockedReason);
        }

        [Fact]
        public void MsiRefusal_DisablesOnlyTheMsiToggleAndSaysWhy()
        {
            var row = new Harness().CreateViewModel().CreateDeviceRow(
                Device("Audio", msiCapable: false),
                InterruptRole.Audio,
                InterruptGuardResult.Allowed,
                InterruptGuardResult.MsiNotExposedByDriver,
                managed: false,
                logicalProcessorCount: 8);

            Assert.False(row.IsReadOnly);
            Assert.True(row.CanSetAffinity);
            Assert.False(row.CanToggleMsi);
            Assert.Equal("The driver does not expose MSI, so it cannot be switched.", row.MsiBlockedReason);
            Assert.Equal("Not exposed", row.ModeText);
            Assert.Equal("Audio", row.RoleText);
        }

        [Fact]
        public void NotWorkingDevice_DisablesTheCoreChoiceAndSaysWhy()
        {
            var row = new Harness().CreateViewModel().CreateDeviceRow(
                Device("USB", working: false),
                InterruptRole.Usb,
                InterruptGuardResult.DeviceNotWorking,
                InterruptGuardResult.DeviceNotWorking,
                managed: false,
                logicalProcessorCount: 8);

            Assert.False(row.CanSetAffinity);
            Assert.Equal("The device is disabled or not working.", row.AffinityBlockedReason);
        }

        [Fact]
        public void DeviceRow_ShowsCurrentAffinityAndOffersDriverDefaultPlusEveryCore()
        {
            var row = new Harness().CreateViewModel().CreateDeviceRow(
                Device("GPU", policy: InterruptDevice.SpecifiedProcessorsPolicy, mask: 1UL << 5),
                InterruptRole.Gpu,
                InterruptGuardResult.Allowed,
                InterruptGuardResult.Allowed,
                managed: true,
                logicalProcessorCount: 8);

            Assert.Equal("CPU 5", row.AffinityText);
            Assert.Equal(5, row.SelectedCpu?.Cpu);
            Assert.Equal(9, row.CpuChoices.Count);
            Assert.Equal("Driver default", row.CpuChoices[0].Label);
            Assert.True(row.IsManaged);
            Assert.Equal("MSI", row.ModeText);
        }

        [Fact]
        public async Task ApplyLayout_AsksFirstAndWritesNothingWhenDeclined()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();
            string? prompt = null;
            viewModel.ConfirmPrompt = (message, _) =>
            {
                prompt = message;
                return false;
            };
            viewModel.SetLayoutPlan(Plan());

            await viewModel.ApplyLayoutAsync();

            Assert.NotNull(prompt);
            Assert.Contains("restart", prompt, StringComparison.OrdinalIgnoreCase);
            harness.Tweaks.Verify(service => service.ApplyAsync(It.IsAny<IReadOnlyList<InterruptChange>>()), Times.Never);
        }

        [Fact]
        public async Task ApplyLayout_AsksAgainBeforeReplacingAnotherToolsAffinity()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();
            var prompts = new List<string>();
            viewModel.ConfirmPrompt = (message, _) =>
            {
                prompts.Add(message);
                return prompts.Count == 1; // yes to the layout, no to replacing the other tool's value
            };
            viewModel.SetLayoutPlan([new(Device("GPU", policy: InterruptDevice.SpecifiedProcessorsPolicy, mask: 1UL << 5), InterruptRole.Gpu, 3, 1UL << 3, AlreadySet: false)]);

            await viewModel.ApplyLayoutAsync();

            Assert.Equal(2, prompts.Count);
            Assert.Contains("GPU", prompts[1]);
            harness.Tweaks.Verify(service => service.ApplyAsync(It.IsAny<IReadOnlyList<InterruptChange>>()), Times.Never);
        }

        [Fact]
        public async Task ApplyLayout_AfterConfirmationWritesOnlyTheRowsThatChange()
        {
            var harness = new Harness();
            IReadOnlyList<InterruptChange>? written = null;
            harness.Tweaks.Setup(service => service.ApplyAsync(It.IsAny<IReadOnlyList<InterruptChange>>()))
                .Callback<IReadOnlyList<InterruptChange>>(changes => written = changes)
                .ReturnsAsync(InterruptWriteResult.Ok);
            var viewModel = harness.CreateViewModel();
            viewModel.ConfirmPrompt = (_, _) => true;
            viewModel.SetLayoutPlan(Plan());

            Assert.Equal(3, viewModel.LayoutRows.Count);
            Assert.Equal(["Will be set", "Already set", "Skipped: device disabled"], viewModel.LayoutRows.Select(row => row.StatusText));

            await viewModel.ApplyLayoutAsync();

            var change = Assert.Single(written!);
            Assert.Equal("GPU", change.Device.Name);
            Assert.Equal(1UL << 3, change.AffinityMask);
            Assert.Null(change.EnableMsi);
            Assert.False(viewModel.HasLayoutPreview);
            Assert.False(viewModel.HasError);
        }

        [Fact]
        public async Task RestoreAll_CallsTheServiceAfterConfirmation()
        {
            var harness = new Harness();
            harness.Tweaks.Setup(service => service.RestoreAllAsync()).ReturnsAsync(InterruptWriteResult.Ok);
            var viewModel = harness.CreateViewModel();
            viewModel.ConfirmPrompt = (_, _) => true;

            await viewModel.RestoreAllAsync();

            harness.Tweaks.Verify(service => service.RestoreAllAsync(), Times.Once);
        }

        [Fact]
        public async Task RestoreAll_DoesNothingWhenDeclined()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();
            viewModel.ConfirmPrompt = (_, _) => false;

            await viewModel.RestoreAllAsync();

            harness.Tweaks.Verify(service => service.RestoreAllAsync(), Times.Never);
        }

        [Fact]
        public async Task FailedWrite_ShowsTheServiceFailure()
        {
            var harness = new Harness();
            harness.Tweaks.Setup(service => service.RestoreAllAsync()).ReturnsAsync(new InterruptWriteResult(false, ["Access denied"]));
            var viewModel = harness.CreateViewModel();
            viewModel.ConfirmPrompt = (_, _) => true;

            await viewModel.RestoreAllAsync();

            Assert.True(viewModel.HasError);
            Assert.Contains("Access denied", viewModel.ErrorMessage);
        }

        [Fact]
        public async Task Load_ShowsRestartAndDriverResetBanners_AndNoGameConflictWithoutAGame()
        {
            var harness = new Harness();
            harness.Tweaks.SetupGet(service => service.RestartPending).Returns(true);
            harness.Tweaks.Setup(service => service.GetResetByDriverInstanceIds()).Returns(["PCI\\VEN_10DE", "PCI\\REMOVED"]);
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Device("VEN_10DE")]);
            var viewModel = harness.CreateViewModel();

            await viewModel.LoadAsync();

            Assert.True(viewModel.RestartPending);
            Assert.Contains("VEN_10DE", viewModel.ResetByDriverText);
            Assert.DoesNotContain("REMOVED", viewModel.ResetByDriverText);
            Assert.Equal(string.Empty, viewModel.GameConflictText);
            harness.Diagnostics.Verify(service => service.SampleLoadAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Load_WithoutResetOrPendingRestart_HidesTheBanners()
        {
            var viewModel = new Harness().CreateViewModel();

            await viewModel.LoadAsync();

            Assert.False(viewModel.RestartPending);
            Assert.Equal(string.Empty, viewModel.ResetByDriverText);
        }

        [Fact]
        public async Task Load_HidesBridgesAndRootPortsButKeepsRealDevices()
        {
            var harness = new Harness();
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync([Device("GPU"), Device("Bridge", "System", msiCapable: false), Device("SMBus", "System")]);
            var viewModel = harness.CreateViewModel();

            await viewModel.LoadAsync();

            Assert.Equal(["GPU", "SMBus"], viewModel.DeviceRows.Select(row => row.Name));
        }

        private static InterruptDevice Device(
            string name,
            string deviceClass = "Display",
            bool working = true,
            bool msiCapable = true,
            int policy = 0,
            ulong mask = 0) =>
            new($"PCI\\{name}", name, deviceClass, working, msiCapable, msiCapable, 1, policy, mask);

        private static List<InterruptLayoutRow> Plan() =>
        [
            new(Device("GPU"), InterruptRole.Gpu, 3, 1UL << 3, AlreadySet: false),
            new(Device("USB"), InterruptRole.Usb, 4, 1UL << 4, AlreadySet: true),
            new(Device("NIC", working: false), InterruptRole.Network, 5, 1UL << 5, AlreadySet: false, InterruptLayoutSkip.Disabled),
        ];

        private sealed class Harness
        {
            public Mock<IInterruptDiagnosticsService> Diagnostics { get; } = new(MockBehavior.Loose);

            public Mock<IInterruptTweakService> Tweaks { get; } = new(MockBehavior.Loose);

            public Mock<ICpuTopologyProvider> Topology { get; } = new(MockBehavior.Loose);

            public Mock<ILocalizationService> Localization { get; } = new(MockBehavior.Loose);

            public Harness()
            {
                // Empty device and load lists keep these tests on the page logic, not on InterruptPolicy.
                this.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
                this.Diagnostics.Setup(service => service.GetNetworkRssAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
                this.Diagnostics.Setup(service => service.SampleLoadAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
                this.Tweaks.Setup(service => service.GetManagedInstanceIds()).Returns([]);
                this.Tweaks.Setup(service => service.GetResetByDriverInstanceIds()).Returns([]);
                this.Topology.Setup(provider => provider.GetTopologySnapshotAsync(It.IsAny<CancellationToken>()))
                    .ReturnsAsync(CpuTopologySnapshot.Create(Enumerable.Range(0, 8).Select(index => new ProcessorRef(0, (byte)index, index))));
            }

            public InterruptsViewModel CreateViewModel()
            {
                return new InterruptsViewModel(
                    this.Diagnostics.Object,
                    this.Tweaks.Object,
                    this.Topology.Object,
                    this.Localization.Object,
                    NullLogger<InterruptsViewModel>.Instance);
            }
        }
    }
}
