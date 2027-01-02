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

        [Theory]
        [InlineData(InterruptSupport.LineBased | InterruptSupport.Msi | InterruptSupport.MsiX, 16, "Hardware: Line-based, MSI, MSI-X · up to 16 messages")]
        [InlineData(InterruptSupport.LineBased, null, "Hardware: Line-based")]
        [InlineData(null, 16, "")]
        [InlineData(InterruptSupport.None, null, "")]
        public void DeviceRow_ShowsWhatTheHardwareSupports(InterruptSupport? support, int? maxMessages, string expected)
        {
            var row = new Harness().CreateViewModel().CreateDeviceRow(
                Device("GPU") with { HardwareSupport = support, HardwareMaxMessages = maxMessages },
                InterruptRole.Gpu,
                InterruptGuardResult.Allowed,
                InterruptGuardResult.Allowed,
                managed: false,
                logicalProcessorCount: 8);

            Assert.Equal(expected, row.HardwareText);
        }

        [Fact]
        public void EveryMsiRefusal_HasItsOwnExplanation()
        {
            var viewModel = new Harness().CreateViewModel();
            InterruptGuardResult[] refusals = [InterruptGuardResult.MsiNotExposedByDriver, InterruptGuardResult.MsiNotSupportedByHardware, InterruptGuardResult.MsiOffByDriver, InterruptGuardResult.MsiOnlyHardware];

            var texts = refusals.Select(viewModel.DescribeGuard).ToList();

            Assert.Equal(refusals.Length, texts.Distinct().Count());
            Assert.All(refusals.Zip(texts), pair => Assert.NotEqual(pair.First.ToString(), pair.Second));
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
        public async Task ShowLayout_CancelledDialogWritesNothing()
        {
            var harness = new Harness();
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Device("GPU")]);
            var viewModel = harness.CreateViewModel();
            await viewModel.LoadAsync();
            IReadOnlyList<InterruptLayoutPreviewRow>? shown = null;
            viewModel.ShowLayoutDialog = rows =>
            {
                shown = rows;
                return null;
            };

            await viewModel.ShowLayoutAsync();

            var row = Assert.Single(shown!);
            Assert.Equal("GPU", row.DeviceName);
            Assert.Equal("Driver default", row.FromText);
            Assert.True(row.WillChange);
            harness.Tweaks.Verify(service => service.ApplyAsync(It.IsAny<IReadOnlyList<InterruptChange>>()), Times.Never);
            Assert.False(viewModel.HasLayoutPreview);
        }

        [Fact]
        public async Task ShowLayout_SaysWhyAUsbControllerIsOnTheAudioCore()
        {
            var harness = new Harness();
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync([Device("XHCI1", deviceClass: "USB"), Device("XHCI2", deviceClass: "USB")]);
            harness.Diagnostics.Setup(service => service.GetUsbControllerUseAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(UsbControllerUse.None with { Audio = new Dictionary<string, string> { ["PCI\\XHCI1"] = "Headphones (DAC)" } });
            var viewModel = harness.CreateViewModel();
            await viewModel.LoadAsync();
            IReadOnlyList<InterruptLayoutPreviewRow>? shown = null;
            viewModel.ShowLayoutDialog = rows =>
            {
                shown = rows;
                return null;
            };

            await viewModel.ShowLayoutAsync();

            Assert.Equal(
                "Will be set. On the audio core because it carries Headphones (DAC) and no mouse or keyboard",
                shown![0].StatusText);
            Assert.NotEqual(shown[0].CpuText, shown[1].CpuText);
            Assert.Equal("Will be set", shown[1].StatusText);
        }

        [Fact]
        public async Task MeasureCores_ReordersTheOpenSuggestionAndShowsBothRounds()
        {
            var harness = new Harness();
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Device("GPU")]);
            var meter = new Mock<ICoreLatencyMeter>();
            meter.Setup(service => service.MeasureAsync(It.IsAny<CpuTopologySnapshot>(), It.IsAny<ulong>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((CpuTopologySnapshot topology, ulong gameMask, CancellationToken _) =>
                {
                    var cpus = InterruptPolicy.LayoutCandidates(topology, gameMask);
                    CoreRound Round(double first, double wake) => new(
                        cpus.ToDictionary(cpu => cpu, cpu => cpu == cpus[0] ? first : 100),
                        cpus.ToDictionary(cpu => cpu, _ => wake));
                    return new CoreMeasurement([Round(5000, 15), Round(6000, 16)], null);
                });
            var viewModel = harness.CreateViewModel(meter.Object);
            await viewModel.LoadAsync();
            string? before = null;
            string? after = null;
            viewModel.ShowLayoutDialog = rows =>
            {
                before = rows.Single().CpuText;
                Assert.Empty(viewModel.CoreRows);
                Assert.Contains("not measured", viewModel.LayoutBasisText);
                viewModel.MeasureCoresCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                after = viewModel.LayoutRows.Single().CpuText;
                return null;
            };

            await viewModel.ShowLayoutAsync();

            Assert.NotEqual(before, after);
            var row = Assert.Single(viewModel.CoreRows, row => row.WakeText == "15 / 16" && row.FixedText != "100 / 100");
            Assert.Equal(before, row.CpuText);
            Assert.StartsWith("Order measured", viewModel.LayoutBasisText);
            harness.Tweaks.Verify(service => service.ApplyAsync(It.IsAny<IReadOnlyList<InterruptChange>>()), Times.Never);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task MeasureCores_FailedOrStoppedKeepsTheEstimatedOrder(bool stopped)
        {
            var harness = new Harness();
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Device("GPU")]);
            var meter = new Mock<ICoreLatencyMeter>();
            meter.Setup(service => service.MeasureAsync(It.IsAny<CpuTopologySnapshot>(), It.IsAny<ulong>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(stopped ? new OperationCanceledException() : new InvalidOperationException("no trace"));
            var viewModel = harness.CreateViewModel(meter.Object);
            await viewModel.LoadAsync();
            viewModel.ShowLayoutDialog = rows =>
            {
                viewModel.MeasureCoresCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Assert.Equal(rows.Single().CpuText, viewModel.LayoutRows.Single().CpuText);
                return null;
            };

            await viewModel.ShowLayoutAsync();

            Assert.Empty(viewModel.CoreRows);
            Assert.StartsWith(stopped ? "Order estimated" : "The cores could not be measured: no trace", viewModel.LayoutBasisText);
        }

        [Fact]
        public async Task ShowLayout_WarnsWhenTheMouseSharesAControllerWithTheDac()
        {
            var harness = new Harness();
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync([Device("XHCI1", deviceClass: "USB"), Device("XHCI2", deviceClass: "USB")]);
            harness.Diagnostics.Setup(service => service.GetUsbControllerUseAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new UsbControllerUse(
                    new Dictionary<string, string>(),
                    new HashSet<string> { "PCI\\XHCI1" },
                    new Dictionary<string, string> { ["PCI\\XHCI1"] = "Headphones (DAC)" }));
            var viewModel = harness.CreateViewModel();
            await viewModel.LoadAsync();
            IReadOnlyList<InterruptLayoutPreviewRow>? shown = null;
            viewModel.ShowLayoutDialog = rows =>
            {
                shown = rows;
                return null;
            };

            await viewModel.ShowLayoutAsync();

            Assert.StartsWith("Will be set. The mouse shares this controller with Headphones (DAC): ", shown![0].StatusText);
            Assert.True(shown[0].HasWarning);
            Assert.Equal("Will be set. Not on the core of the USB controller with the mouse", shown[1].StatusText);
            Assert.False(shown[1].HasWarning);
            Assert.NotEqual(shown[0].CpuText, shown[1].CpuText);
        }

        [Fact]
        public async Task Measure_PointsOutDriversOverMicrosoftsGuidance_EvenBelowTheTopOnes()
        {
            var harness = new Harness();
            harness.Diagnostics.Setup(service => service.SampleLoadAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync([Load(0, 1.0)]);
            var drivers = Enumerable.Range(0, 10)
                .Select(index => new DriverInterruptLoad($"driver{index}.sys", [], 10, 10, 20 - index, 0, 25, 100, 0))
                .Append(new DriverInterruptLoad("rare.sys", [], 1, 1, 0, 1, 5, 340, 0))
                .ToList();
            harness.Tracer.Setup(service => service.TraceAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new DriverTraceResult(TimeSpan.FromSeconds(5), drivers, null));
            var viewModel = harness.CreateViewModel();
            await viewModel.LoadAsync();

            await viewModel.MeasureAsync();

            Assert.Equal(9, viewModel.DriverRows.Count);
            Assert.All(viewModel.DriverRows.Take(8), row => Assert.Empty(row.WarningText));
            Assert.Equal("rare.sys", viewModel.DriverRows[8].Driver);
            Assert.Contains("longest DPC 340 µs, longest ISR 5 µs", viewModel.DriverRows[8].WarningText);
        }

        [Fact]
        public async Task ShowLayout_StillOpensWhenUsbAudioCannotBeRead()
        {
            var harness = new Harness();
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Device("XHCI", deviceClass: "USB")]);
            harness.Diagnostics.Setup(service => service.GetUsbControllerUseAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("no audio"));
            var viewModel = harness.CreateViewModel();
            await viewModel.LoadAsync();
            IReadOnlyList<InterruptLayoutPreviewRow>? shown = null;
            viewModel.ShowLayoutDialog = rows =>
            {
                shown = rows;
                return null;
            };

            await viewModel.ShowLayoutAsync();

            Assert.Equal("Will be set", Assert.Single(shown!).StatusText);
            Assert.False(viewModel.HasError);
        }

        [Fact]
        public async Task ApplyAgain_WritesTheChosenValuesAgainInsteadOfTheSuggestedLayout()
        {
            var harness = new Harness();
            var usb = Device("XHCI", deviceClass: "USB");
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([usb]);
            harness.Tweaks.Setup(service => service.GetResetInstanceIds()).Returns([usb.InstanceId]);
            harness.Tweaks.Setup(service => service.ReapplyAsync(It.IsAny<IReadOnlyList<InterruptDevice>>(), It.IsAny<IReadOnlyList<NetworkRssInfo>>()))
                .ReturnsAsync(new InterruptWriteResult(true, ["NIC: no link"]));
            var viewModel = harness.CreateViewModel();
            var questions = new List<string>();
            viewModel.ConfirmPrompt = (message, _) =>
            {
                // Yes to writing, no to the restart offered afterwards.
                questions.Add(message);
                return questions.Count == 1;
            };
            await viewModel.LoadAsync();

            await viewModel.ApplyAgainAsync();

            Assert.Equal(2, questions.Count);
            Assert.Contains(usb.Name, questions[0]);
            harness.Tweaks.Verify(service => service.ReapplyAsync(It.Is<IReadOnlyList<InterruptDevice>>(devices => devices.Single() == usb), It.IsAny<IReadOnlyList<NetworkRssInfo>>()), Times.Once);
            harness.Tweaks.Verify(service => service.ApplyAsync(It.IsAny<IReadOnlyList<InterruptChange>>()), Times.Never);
            Assert.False(viewModel.HasError);
            Assert.Contains("NIC: no link", viewModel.StatusMessage);
        }

        [Fact]
        public async Task ApplyAgain_WritesNothingWithoutAnAnswerAndTheRowCanStillBeRestored()
        {
            var harness = new Harness();
            var usb = Device("XHCI", deviceClass: "USB");
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([usb]);
            harness.Tweaks.Setup(service => service.GetResetInstanceIds()).Returns([usb.InstanceId]);
            var viewModel = harness.CreateViewModel();
            viewModel.ConfirmPrompt = (_, _) => false;
            await viewModel.LoadAsync();

            await viewModel.ApplyAgainAsync();

            harness.Tweaks.Verify(service => service.ReapplyAsync(It.IsAny<IReadOnlyList<InterruptDevice>>(), It.IsAny<IReadOnlyList<NetworkRssInfo>>()), Times.Never);
            var row = Assert.Single(viewModel.DeviceRows);
            Assert.False(row.IsManaged);
            Assert.True(row.CanRestore);
        }

        [Fact]
        public async Task ResetBanner_NamesTheCauseAndAnAnswerIsRemembered()
        {
            var harness = new Harness();
            var usb = Device("XHCI", deviceClass: "USB");
            var drift = new InterruptDrift(usb.InstanceId, usb.Name, [InterruptSetting.Msi], InterruptDriftCause.DriverUpdated, [new(InterruptEvidenceKind.DriverVersion, "1.0", "2.0")], "a", Muted: false, Hidden: false);
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([usb]);
            harness.Tweaks.Setup(service => service.GetResetInstanceIds()).Returns([usb.InstanceId]);
            harness.Tweaks.Setup(service => service.CheckDrift()).Returns([drift]);
            var viewModel = harness.CreateViewModel();
            viewModel.ConfirmPrompt = (_, _) => false;
            await viewModel.LoadAsync();

            Assert.Contains("A driver update likely reset MSI", viewModel.DriftText);
            Assert.Contains("1.0", viewModel.DriftText);

            await viewModel.ApplyAgainAsync();
            harness.Tweaks.Verify(service => service.SetDriftDecision(It.Is<IReadOnlyList<InterruptDrift>>(drifts => drifts.Single() == drift), false, null), Times.Once);

            harness.Tweaks.Setup(service => service.CheckDrift()).Returns([drift with { Muted = true, Hidden = true }]);
            viewModel.SnoozeDriftCommand.Execute(null);

            harness.Tweaks.Verify(service => service.SetDriftDecision(It.IsAny<IReadOnlyList<InterruptDrift>>(), true, TimeSpan.FromDays(7)), Times.Once);
            Assert.Equal(string.Empty, viewModel.ResetText);
            Assert.Equal(string.Empty, viewModel.DriftText);
        }

        [Fact]
        public async Task ShowLayout_ApplyWithRestartWritesRestartsTheDevicesAndMeasuresAgain()
        {
            var harness = new Harness();
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Device("GPU")]);
            harness.Tweaks.Setup(service => service.ApplyAsync(It.IsAny<IReadOnlyList<InterruptChange>>())).ReturnsAsync(InterruptWriteResult.Ok);
            var viewModel = harness.CreateViewModel();
            await viewModel.LoadAsync();
            viewModel.ShowLayoutDialog = _ => true;

            await viewModel.ShowLayoutAsync();

            harness.Tweaks.Verify(service => service.ApplyAsync(It.Is<IReadOnlyList<InterruptChange>>(changes => changes.Single().Device.Name == "GPU")), Times.Once);
            harness.DeviceControl.Verify(service => service.RestartAsync(It.Is<IReadOnlyList<InterruptDevice>>(devices => devices.Single().Name == "GPU")), Times.Once);
            harness.Diagnostics.Verify(service => service.SampleLoadAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Once);
            harness.Tracer.Verify(service => service.TraceAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Once);
            Assert.False(viewModel.RestartPending);
        }

        [Fact]
        public async Task ShowLayout_ApplyWithoutRestartLeavesTheDevicesAlone()
        {
            var harness = new Harness();
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Device("GPU")]);
            harness.Tweaks.Setup(service => service.ApplyAsync(It.IsAny<IReadOnlyList<InterruptChange>>())).ReturnsAsync(InterruptWriteResult.Ok);
            var viewModel = harness.CreateViewModel();
            await viewModel.LoadAsync();
            viewModel.ShowLayoutDialog = _ => false;

            await viewModel.ShowLayoutAsync();

            harness.Tweaks.Verify(service => service.ApplyAsync(It.IsAny<IReadOnlyList<InterruptChange>>()), Times.Once);
            harness.DeviceControl.Verify(service => service.RestartAsync(It.IsAny<IReadOnlyList<InterruptDevice>>()), Times.Never);
            harness.Diagnostics.Verify(service => service.SampleLoadAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task ApplyLayout_AsksBeforeReplacingAnotherToolsAffinity()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();
            var prompts = new List<string>();
            viewModel.ConfirmPrompt = (message, _) =>
            {
                prompts.Add(message);
                return false;
            };
            viewModel.SetLayoutPlan([new(Device("GPU", policy: InterruptDevice.SpecifiedProcessorsPolicy, mask: 1UL << 5), InterruptRole.Gpu, 3, 1UL << 3, AlreadySet: false)]);

            await viewModel.ApplyLayoutAsync();

            Assert.Contains("GPU", Assert.Single(prompts));
            harness.Tweaks.Verify(service => service.ApplyAsync(It.IsAny<IReadOnlyList<InterruptChange>>()), Times.Never);
        }

        [Fact]
        public async Task ApplyLayout_WritesOnlyTheRowsThatChange()
        {
            var harness = new Harness();
            IReadOnlyList<InterruptChange>? written = null;
            harness.Tweaks.Setup(service => service.ApplyAsync(It.IsAny<IReadOnlyList<InterruptChange>>()))
                .Callback<IReadOnlyList<InterruptChange>>(changes => written = changes)
                .ReturnsAsync(InterruptWriteResult.Ok);
            var viewModel = harness.CreateViewModel();
            viewModel.SetLayoutPlan(Plan());

            Assert.Equal(3, viewModel.LayoutRows.Count);
            Assert.Equal(["Will be set", "Already set", "Skipped: device disabled"], viewModel.LayoutRows.Select(row => row.StatusText));

            await viewModel.ApplyLayoutAsync();

            var change = Assert.Single(written!);
            Assert.Equal("GPU", change.Device.Name);
            Assert.Equal(1UL << 3, change.AffinityMask);
            Assert.Null(change.EnableMsi);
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
            harness.DeviceControl.Verify(service => service.EnableAllDisabledByThreadPilotAsync(), Times.Once);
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
        public async Task Load_ShowsRestartAndResetBanners_AndNoGameConflictWithoutAGame()
        {
            var harness = new Harness();
            harness.Tweaks.SetupGet(service => service.RestartPending).Returns(true);
            harness.Tweaks.Setup(service => service.GetResetInstanceIds()).Returns(["PCI\\VEN_10DE", "PCI\\REMOVED"]);
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Device("VEN_10DE")]);
            var viewModel = harness.CreateViewModel();

            await viewModel.LoadAsync();

            Assert.True(viewModel.RestartPending);
            Assert.Contains("VEN_10DE", viewModel.ResetText);
            Assert.DoesNotContain("REMOVED", viewModel.ResetText);
            Assert.Equal(string.Empty, viewModel.GameConflictText);
            // Opening the page never measures: that waits for the user.
            harness.Diagnostics.Verify(service => service.SampleLoadAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Never);
            harness.Tracer.Verify(service => service.TraceAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Never);
            Assert.False(viewModel.HasMeasurement);
            Assert.Equal(8, viewModel.CpuLoads.Count);
            Assert.All(viewModel.CpuLoads, row => Assert.True(row.IsPlaceholder));
        }

        [Fact]
        public async Task Load_WithoutResetOrPendingRestart_HidesTheBanners()
        {
            var viewModel = new Harness().CreateViewModel();

            await viewModel.LoadAsync();

            Assert.False(viewModel.RestartPending);
            Assert.Equal(string.Empty, viewModel.ResetText);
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

        [Fact]
        public async Task Measure_FirstBecomesTheBaselineAndTheNextShowsTheChange()
        {
            var harness = new Harness();
            harness.Diagnostics.SetupSequence(service => service.SampleLoadAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([Load(0, 4.0), Load(1, 0.2), Load(2, 0.2), Load(3, 0.2)])
                .ReturnsAsync([Load(0, 1.0), Load(1, 0.2), Load(2, 0.2), Load(3, 0.2)]);
            harness.Tracer.Setup(service => service.TraceAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new DriverTraceResult(TimeSpan.FromSeconds(5), [new("nvlddmkm.sys", ["PCI\\GPU"], 500, 1000, 10, 40, 20, 120, 0)], null));
            var viewModel = harness.CreateViewModel();
            await viewModel.LoadAsync();

            await viewModel.MeasureAsync();

            Assert.True(viewModel.HasMeasurement);
            Assert.True(viewModel.HotCoreIsAlert);
            Assert.Equal("CPU 0", viewModel.HotCpuText);
            Assert.Equal(DeltaKind.None, viewModel.HotDelta.Kind);
            Assert.Equal("nvlddmkm.sys", viewModel.TopDriverText);
            Assert.Equal($"{10:F2} ms/s", Assert.Single(viewModel.DriverRows).TimeText);
            Assert.True(File.Exists(harness.BaselinePath));

            await viewModel.MeasureAsync();

            Assert.Equal(DeltaKind.Better, viewModel.HotDelta.Kind);
            Assert.Equal("\u221275%", viewModel.HotDelta.Text);
            Assert.Equal(DeltaKind.Better, viewModel.CpuLoads.Single(row => row.CpuText == "CPU 0").Delta.Kind);
            Assert.Equal(DeltaKind.Same, viewModel.CpuLoads.Single(row => row.CpuText == "CPU 1").Delta.Kind);
        }

        [Fact]
        public async Task Measure_StillShowsTheCpusWhenTheDriverTraceFails()
        {
            var harness = new Harness();
            harness.Diagnostics.Setup(service => service.SampleLoadAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync([Load(0, 1.0)]);
            harness.Tracer.Setup(service => service.TraceAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ThrowsAsync(new UnauthorizedAccessException("denied"));
            var viewModel = harness.CreateViewModel();
            await viewModel.LoadAsync();

            await viewModel.MeasureAsync();

            Assert.True(viewModel.HasMeasurement);
            Assert.Contains("denied", viewModel.DriverTraceError);
            Assert.False(viewModel.HasError);
        }

        [Fact]
        public async Task Sort_ByDriverTimePutsTheBusiestCpuFirst()
        {
            var harness = new Harness();
            harness.Diagnostics.Setup(service => service.SampleLoadAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([Load(0, 0.5), Load(1, 3.0), Load(2, 1.0), Load(3, 0.1), Load(4, 0.1)]);
            var viewModel = harness.CreateViewModel();
            await viewModel.LoadAsync();
            await viewModel.MeasureAsync();

            viewModel.SelectedSort = viewModel.SortOptions.Single(option => option.Value == CpuSortOrder.DriverTime);

            Assert.Equal(["CPU 1", "CPU 2", "CPU 0"], viewModel.CpuLoads.Take(3).Select(row => row.CpuText));
            Assert.True(viewModel.CpuLoads[0].IsHot);
        }

        [Theory]
        [InlineData(4.0, 1.0, DeltaKind.Better, "\u221275%")]
        [InlineData(1.0, 4.0, DeltaKind.Worse, "+300%")]
        [InlineData(1.0, 1.2, DeltaKind.Same, "= 0%")]
        public void CompareToBaseline_GreenBetterBlueSameRedWorse(double before, double after, DeltaKind kind, string text)
        {
            var badge = InterruptsViewModel.CompareToBaseline(before, after, InterruptsViewModel.DriverPercentNoiseFloor);

            Assert.Equal(kind, badge.Kind);
            Assert.Equal(text, badge.Text);
        }

        [Fact]
        public void DisabledDevice_IsRedAndOffersEnable()
        {
            var harness = new Harness();
            var row = harness.CreateViewModel().CreateDeviceRow(
                Device("NIC", deviceClass: "Net", working: false, problemCode: InterruptDevice.DisabledProblemCode),
                InterruptRole.Network,
                InterruptGuardResult.DeviceNotWorking,
                InterruptGuardResult.DeviceNotWorking,
                managed: false,
                logicalProcessorCount: 8);

            Assert.Equal(DeviceStatusKind.Error, row.StatusKind);
            Assert.Equal("Disabled", row.StatusText);
            Assert.Equal("Enable", row.EnableToggleText);
            Assert.True(row.CanToggleEnabled);
            harness.DeviceControl.Verify(service => service.Check(It.IsAny<InterruptDevice>(), DeviceControlAction.Enable), Times.Once);
        }

        [Fact]
        public void StorageDevice_CannotBeDisabledAndSaysWhy()
        {
            var harness = new Harness();
            harness.DeviceControl.Setup(service => service.Check(It.IsAny<InterruptDevice>(), It.IsAny<DeviceControlAction>())).Returns(DeviceControlGuard.StorageController);
            var row = harness.CreateViewModel().CreateDeviceRow(
                Device("NVMe", deviceClass: "SCSIAdapter"),
                null,
                InterruptGuardResult.StorageController,
                InterruptGuardResult.StorageController,
                managed: false,
                logicalProcessorCount: 8);

            Assert.False(row.CanToggleEnabled);
            Assert.StartsWith("Storage controllers cannot be disabled", row.EnableBlockedReason);
        }

        [Fact]
        public async Task Disable_AsksFirstAndCallsTheServiceOnYes()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();
            var row = viewModel.CreateDeviceRow(Device("USB", deviceClass: "USB"), InterruptRole.Usb, InterruptGuardResult.Allowed, InterruptGuardResult.Allowed, false, 8);
            string? prompt = null;
            viewModel.ConfirmPrompt = (message, _) =>
            {
                prompt = message;
                return true;
            };

            await row.ToggleEnabledCommand!.ExecuteAsync(null);

            Assert.Contains("another keyboard or mouse", prompt);
            harness.DeviceControl.Verify(service => service.SetEnabledAsync(It.Is<InterruptDevice>(device => device.Name == "USB"), false), Times.Once);
        }

        [Fact]
        public async Task Disable_DeclinedDoesNothing()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();
            var row = viewModel.CreateDeviceRow(Device("USB", deviceClass: "USB"), InterruptRole.Usb, InterruptGuardResult.Allowed, InterruptGuardResult.Allowed, false, 8);
            viewModel.ConfirmPrompt = (_, _) => false;

            await row.ToggleEnabledCommand!.ExecuteAsync(null);

            harness.DeviceControl.Verify(service => service.SetEnabledAsync(It.IsAny<InterruptDevice>(), It.IsAny<bool>()), Times.Never);
        }

        [Fact]
        public async Task RestartBanner_StaysWhileAChangeOnAnotherDeviceStillWaitsForWindows()
        {
            var harness = new Harness();
            var pending = false;
            harness.Tweaks.SetupGet(service => service.RestartPending).Returns(() => pending);
            harness.Tweaks.Setup(service => service.ApplyAsync(It.IsAny<IReadOnlyList<InterruptChange>>()))
                .Callback(() => pending = true)
                .ReturnsAsync(InterruptWriteResult.Ok);
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Device("GPU"), Device("NIC", deviceClass: "Net")]);
            var viewModel = harness.CreateViewModel();
            await viewModel.LoadAsync();
            var prompts = 0;
            viewModel.ConfirmPrompt = (_, _) => ++prompts == 1; // yes to the MSI change, no to restarting the NIC
            var nic = viewModel.DeviceRows.Single(row => row.Name == "NIC");
            await nic.ToggleMsiCommand!.ExecuteAsync(null);
            Assert.True(viewModel.RestartPending);

            viewModel.ShowLayoutDialog = _ => true; // layout moves only the GPU and restarts it
            viewModel.SetLayoutPlan([new(Device("GPU"), InterruptRole.Gpu, 3, 1UL << 3, AlreadySet: false)]);
            await viewModel.ApplyLayoutAsync(restartDevices: true);

            Assert.True(viewModel.RestartPending);
        }

        [Fact]
        public async Task RestartBanner_HidesWhenEveryChangedDeviceWasRestarted()
        {
            var harness = new Harness();
            var pending = false;
            harness.Tweaks.SetupGet(service => service.RestartPending).Returns(() => pending);
            harness.Tweaks.Setup(service => service.ApplyAsync(It.IsAny<IReadOnlyList<InterruptChange>>()))
                .Callback(() => pending = true)
                .ReturnsAsync(InterruptWriteResult.Ok);
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Device("GPU")]);
            var viewModel = harness.CreateViewModel();
            await viewModel.LoadAsync();
            viewModel.SetLayoutPlan([new(Device("GPU"), InterruptRole.Gpu, 3, 1UL << 3, AlreadySet: false)]);

            await viewModel.ApplyLayoutAsync(restartDevices: true);

            Assert.False(viewModel.RestartPending);
        }

        [Fact]
        public async Task Restore_OffersARestartAndBringsTheBannerBackAfterAnEarlierRestart()
        {
            var harness = new Harness();
            var pending = false;
            harness.Tweaks.SetupGet(service => service.RestartPending).Returns(() => pending);
            harness.Tweaks.Setup(service => service.ApplyAsync(It.IsAny<IReadOnlyList<InterruptChange>>()))
                .Callback(() => pending = true)
                .ReturnsAsync(InterruptWriteResult.Ok);
            harness.Tweaks.Setup(service => service.RestoreAsync(It.IsAny<IReadOnlyList<string>>()))
                .ReturnsAsync(InterruptWriteResult.Ok);
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Device("NIC", deviceClass: "Net")]);
            var viewModel = harness.CreateViewModel();
            await viewModel.LoadAsync();
            var answers = new Queue<bool>([true, true, false]); // MSI yes, restart yes; after Restore: restart no
            var prompts = new List<string>();
            viewModel.ConfirmPrompt = (message, _) => { prompts.Add(message); return answers.Dequeue(); };
            var nic = viewModel.DeviceRows.Single(row => row.Name == "NIC");
            await nic.ToggleMsiCommand!.ExecuteAsync(null);
            Assert.False(viewModel.RestartPending);

            await viewModel.DeviceRows.Single(row => row.Name == "NIC").RestoreCommand!.ExecuteAsync(null);

            Assert.Equal(3, prompts.Count);
            Assert.True(viewModel.RestartPending);
        }

        [Fact]
        public async Task SharedWindowsDrivers_AreNamedAndTheGraphicsOneGoesToTheGpu()
        {
            var harness = new Harness();
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Device("GPU")]);
            harness.Diagnostics.Setup(service => service.SampleLoadAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync([Load(0, 1.0)]);
            harness.Tracer.Setup(service => service.TraceAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new DriverTraceResult(TimeSpan.FromSeconds(5), [new("dxgkrnl.sys", [], 10, 10, 20, 20, 25, 50, 2), new("Wdf01000.sys", [], 10, 10, 5, 5, 25, 50, 0)], null));
            var viewModel = harness.CreateViewModel();
            await viewModel.LoadAsync();

            await viewModel.MeasureAsync();

            Assert.Equal("GPU", viewModel.DriverRows[0].DevicesText);
            Assert.StartsWith("Shared Windows driver", viewModel.DriverRows[1].DevicesText);
            Assert.Contains("dxgkrnl.sys", Assert.Single(viewModel.DeviceRows).DriverLoadText);
        }

        [Theory]
        [InlineData(0, true)]
        [InlineData(null, false)]
        public async Task RssRow_CanApplyOnlyWhenTheDriverExposesTheFirstCpu(int? baseProcessor, bool canApply)
        {
            var harness = new Harness();
            harness.Diagnostics.Setup(service => service.GetNetworkRssAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync([new NetworkRssInfo("nic", "NIC", "key", Connected: true, Enabled: true, baseProcessor, null, null, null)]);
            var viewModel = harness.CreateViewModel();

            await viewModel.LoadAsync();

            var row = Assert.Single(viewModel.RssRows);
            Assert.Equal(canApply, row.CanApply);
            Assert.Equal(canApply, row.BlockedReason.Length == 0);
        }

        [Fact]
        public async Task ApplyAgain_SaysSoWhenThereIsNothingToChange()
        {
            var viewModel = new Harness().CreateViewModel();
            await viewModel.LoadAsync();

            await viewModel.ApplyAgainAsync();

            Assert.StartsWith("Nothing to change", viewModel.StatusMessage);
        }

        [Fact]
        public async Task Measure_WithoutSamplesShowsAnError()
        {
            var viewModel = new Harness().CreateViewModel();
            await viewModel.LoadAsync();

            await viewModel.MeasureAsync();

            Assert.False(viewModel.HasMeasurement);
            Assert.True(viewModel.HasError);
        }

        [Fact]
        public async Task Placement_ListsAMultiCpuMaskOnEveryCpuAndKeepsUnboundDevicesOffThem()
        {
            var harness = new Harness();
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
            [
                Device("GPU", policy: InterruptDevice.SpecifiedProcessorsPolicy, mask: 0b1010),
                Device("NVMe", deviceClass: "SCSIAdapter", policy: InterruptDevice.SpecifiedProcessorsPolicy, mask: 0b0010),
                Device("Disk", deviceClass: "SCSIAdapter", policy: InterruptDevice.SpreadMessagesPolicy),
                Device("USB"),
                Device("Audio", policy: 1),
            ]);
            harness.Diagnostics.Setup(service => service.GetNetworkRssAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync([new NetworkRssInfo("nic", "NIC", "key", Connected: true, Enabled: true, 2, 4, null, null)]);
            var viewModel = harness.CreateViewModel();

            await viewModel.LoadAsync();

            Assert.Equal(8, viewModel.CpuLoads.Count);
            Assert.Equal(["Graphics · GPU", "Other · NVMe (read-only)"], viewModel.CpuLoads[1].Devices.Select(device => device.Name));
            Assert.Equal("Graphics · GPU", Assert.Single(viewModel.CpuLoads[3].Devices).Name);
            Assert.All(viewModel.CpuLoads.Where((_, cpu) => cpu is not (1 or 3)), row => Assert.Empty(row.Devices));
            var notes = viewModel.PlacementNotes.Split(Environment.NewLine);
            Assert.Contains("Driver default (Windows chooses, not tied to a CPU): Graphics · USB", notes);
            Assert.Contains("Spread across CPUs by the driver, not tied to one: Other · Disk (read-only)", notes);
            Assert.Contains("Another Windows placement policy, not tied to a chosen CPU: Graphics · Audio", notes);
            Assert.Contains(notes, line => line.StartsWith("Network RSS, separate from interrupt affinity: NIC: RSS on · first CPU 2", StringComparison.Ordinal));
        }

        [Fact]
        public async Task Placement_SaysWhenTheMeasurementOrTheTraceIsMissing()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();
            await viewModel.LoadAsync();

            Assert.Equal("Measured ISR/DPC load: not available", viewModel.CpuLoads[0].MeasuredText);
            Assert.Contains("Driver attribution is not available", viewModel.PlacementNotes);

            harness.Diagnostics.Setup(service => service.SampleLoadAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync([Load(0, 1.0)]);
            harness.Tracer.Setup(service => service.TraceAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new DriverTraceResult(TimeSpan.FromSeconds(5), [], "access denied"));
            await viewModel.MeasureAsync();

            Assert.StartsWith("Measured ISR/DPC load: ", viewModel.CpuLoads[0].MeasuredText);
            Assert.EndsWith("100 interrupts/s", viewModel.CpuLoads[0].MeasuredText);
            Assert.Empty(viewModel.CpuLoads[0].DriversText);
            Assert.Contains("Driver attribution is not available", viewModel.PlacementNotes);
        }

        [Fact]
        public async Task Placement_MarksDriverAttributionAsAmbiguousAndKeepsTheTopDriverTile()
        {
            var harness = new Harness();
            harness.Tracer.Setup(service => service.TraceAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new DriverTraceResult(TimeSpan.FromSeconds(5), [new("ndis.sys", [], 10, 10, 20, 20, 25, 50, 2)], null));
            var viewModel = harness.CreateViewModel();
            await viewModel.LoadAsync();

            await viewModel.MeasureAsync();

            Assert.Equal("Drivers that ran mostly here (ambiguous): ndis.sys", viewModel.CpuLoads[2].DriversText);
            Assert.Empty(viewModel.CpuLoads[0].DriversText);
            Assert.Contains("Driver attribution is ambiguous", viewModel.PlacementNotes);

            // No load sample here: rebuilding the rows must keep the driver the trace found.
            harness.Localization.Raise(service => service.LanguageChanged += null, harness.Localization.Object, "it-IT");
            Assert.Equal("ndis.sys", viewModel.TopDriverText);
        }

        [Fact]
        public async Task Placement_FollowsApplyAndRestoreAndOpeningOrSortingWritesNothing()
        {
            var harness = new Harness();
            var current = Device("GPU");
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => [current]);
            harness.Tweaks.Setup(service => service.ApplyAsync(It.IsAny<IReadOnlyList<InterruptChange>>()))
                .Callback(() => current = Device("GPU", policy: InterruptDevice.SpecifiedProcessorsPolicy, mask: 1UL << 5))
                .ReturnsAsync(InterruptWriteResult.Ok);
            harness.Tweaks.Setup(service => service.RestoreAsync(It.IsAny<IReadOnlyList<string>>()))
                .Callback(() => current = Device("GPU"))
                .ReturnsAsync(InterruptWriteResult.Ok);
            var viewModel = harness.CreateViewModel();
            await viewModel.LoadAsync();
            viewModel.ConfirmPrompt = (_, _) => false;

            viewModel.ShowPlacement = true;
            viewModel.SelectedSort = viewModel.SortOptions.Last();

            Assert.DoesNotContain(harness.Tweaks.Invocations, call => call.Method.Name.StartsWith("Apply", StringComparison.Ordinal)
                || call.Method.Name.StartsWith("Restore", StringComparison.Ordinal));

            var row = viewModel.DeviceRows.Single();
            row.SelectedCpu = row.CpuChoices.Single(choice => choice.Cpu == 5);
            await row.ApplyCommand!.ExecuteAsync(null);

            Assert.Equal("Graphics · GPU", Assert.Single(viewModel.CpuLoads[5].Devices).Name);

            await viewModel.DeviceRows.Single().RestoreCommand!.ExecuteAsync(null);

            Assert.All(viewModel.CpuLoads, load => Assert.Empty(load.Devices));
        }

        [Theory]
        [InlineData(0.2, 2.0, 7.0, DeltaKind.Moved)]
        [InlineData(0.2, 8.0, 7.0, DeltaKind.Worse)]
        [InlineData(4.0, 1.0, 7.0, DeltaKind.Better)]
        public void CompareCpu_IsRedOnlyAboveTheOldBusiestCpu(double before, double after, double previousPeak, DeltaKind kind)
        {
            var badge = InterruptsViewModel.CompareCpu(before, after, previousPeak);

            Assert.Equal(kind, badge.Kind);
            Assert.Contains("\u2192", badge.Text);
        }

        [Fact]
        public async Task Measure_ALowerPeakIsNotFlaggedAsAProblem()
        {
            var harness = new Harness();
            harness.Diagnostics.SetupSequence(service => service.SampleLoadAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([Load(0, 7.0), Load(1, 0.2), Load(2, 0.2), Load(3, 0.2)])
                .ReturnsAsync([Load(0, 0.5), Load(1, 2.0), Load(2, 0.2), Load(3, 0.2)]);
            var viewModel = harness.CreateViewModel();
            await viewModel.LoadAsync();

            await viewModel.MeasureAsync();
            await viewModel.MeasureAsync();

            Assert.True(viewModel.HasComparison);
            Assert.False(viewModel.HotCoreIsAlert);
            Assert.All(viewModel.CpuLoads, row => Assert.False(row.IsHot));
            Assert.Equal(DeltaKind.Moved, viewModel.CpuLoads.Single(row => row.CpuText == "CPU 1").Delta.Kind);
        }

        [Fact]
        public async Task Load_NetworkRssAloneCountsAsAChangeToUndo()
        {
            var harness = new Harness();
            harness.Tweaks.Setup(service => service.GetManagedRssInstanceIds()).Returns(["PCI\\NIC"]);
            var viewModel = harness.CreateViewModel();

            await viewModel.LoadAsync();

            Assert.True(viewModel.HasChanges);
        }

        [Fact]
        public async Task ShowLayout_NamesOnlyTheDevicesWaitingForAWindowsRestart()
        {
            var harness = new Harness();
            harness.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([Device("GPU")]);
            harness.Tweaks.Setup(service => service.ApplyAsync(It.IsAny<IReadOnlyList<InterruptChange>>())).ReturnsAsync(InterruptWriteResult.Ok);
            harness.DeviceControl.Setup(service => service.RestartAsync(It.IsAny<IReadOnlyList<InterruptDevice>>()))
                .ReturnsAsync(DeviceControlResult.Ok with { RestartRequired = true, PendingInstanceIds = ["PCI\\GPU"] });
            harness.Tweaks.SetupGet(service => service.RestartPending).Returns(true);
            var viewModel = harness.CreateViewModel();
            await viewModel.LoadAsync();
            viewModel.ShowLayoutDialog = _ => true;

            await viewModel.ShowLayoutAsync();

            Assert.True(viewModel.RestartPending);
            Assert.Contains("GPU", viewModel.RestartPendingDevices);
        }

        [Theory]
        [InlineData(true, false, 0, 1)]
        [InlineData(false, true, 1, 1)]
        [InlineData(false, false, 0, 0)]
        public async Task OpenLatencyMon_InstallsOnlyWithConsent(bool installed, bool consent, int installs, int opens)
        {
            var harness = new Harness();
            var latencyMon = new Mock<ILatencyMonLauncher>();
            latencyMon.SetupGet(launcher => launcher.IsInstalled).Returns(installed);
            latencyMon.Setup(launcher => launcher.InstallAsync()).ReturnsAsync((string?)null);
            var viewModel = harness.CreateViewModel(latencyMon: latencyMon.Object);
            viewModel.ConfirmPrompt = (_, _) => consent;

            await viewModel.OpenLatencyMonAsync();

            latencyMon.Verify(launcher => launcher.InstallAsync(), Times.Exactly(installs));
            latencyMon.Verify(launcher => launcher.Open(), Times.Exactly(opens));
        }

        private static CpuInterruptLoad Load(int cpu, double driverPercent) => new(cpu, driverPercent + 5, driverPercent, 100);

        private static InterruptDevice Device(
            string name,
            string deviceClass = "Display",
            bool working = true,
            bool msiCapable = true,
            int policy = 0,
            ulong mask = 0,
            int problemCode = 0) =>
            new($"PCI\\{name}", name, deviceClass, working, msiCapable, msiCapable, 1, policy, mask, ProblemCode: problemCode);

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

            public Mock<IDriverInterruptTracer> Tracer { get; } = new(MockBehavior.Loose);

            public Mock<IDeviceControlService> DeviceControl { get; } = new(MockBehavior.Loose);

            public string BaselinePath { get; } = Path.Combine(Path.GetTempPath(), "tp-irq-baseline-" + Guid.NewGuid().ToString("N") + ".json");

            public Harness()
            {
                // Empty device and load lists keep these tests on the page logic, not on InterruptPolicy.
                this.Diagnostics.Setup(service => service.GetDevicesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
                this.Diagnostics.Setup(service => service.GetNetworkRssAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
                this.Diagnostics.Setup(service => service.SampleLoadAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
                this.Tweaks.Setup(service => service.GetManagedInstanceIds()).Returns([]);
                this.Tweaks.Setup(service => service.GetManagedRssInstanceIds()).Returns([]);
                this.Tweaks.Setup(service => service.GetResetInstanceIds()).Returns([]);
                this.Tracer.Setup(service => service.TraceAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new DriverTraceResult(TimeSpan.FromSeconds(5), [], null));
                this.DeviceControl.Setup(service => service.Check(It.IsAny<InterruptDevice>(), It.IsAny<DeviceControlAction>())).Returns(DeviceControlGuard.Allowed);
                this.DeviceControl.Setup(service => service.SetEnabledAsync(It.IsAny<InterruptDevice>(), It.IsAny<bool>())).ReturnsAsync(DeviceControlResult.Ok);
                this.DeviceControl.Setup(service => service.RestartAsync(It.IsAny<IReadOnlyList<InterruptDevice>>())).ReturnsAsync(DeviceControlResult.Ok);
                this.DeviceControl.Setup(service => service.EnableAllDisabledByThreadPilotAsync()).ReturnsAsync(DeviceControlResult.Ok);
                this.Topology.Setup(provider => provider.GetTopologySnapshotAsync(It.IsAny<CancellationToken>()))
                    .ReturnsAsync(CpuTopologySnapshot.Create(Enumerable.Range(0, 8).Select(index => new ProcessorRef(0, (byte)index, index))));
            }

            public InterruptsViewModel CreateViewModel(ICoreLatencyMeter? coreLatencyMeter = null, ILatencyMonLauncher? latencyMon = null)
            {
                return new InterruptsViewModel(
                    this.Diagnostics.Object,
                    this.Tweaks.Object,
                    this.Tracer.Object,
                    this.DeviceControl.Object,
                    this.Topology.Object,
                    this.Localization.Object,
                    NullLogger<InterruptsViewModel>.Instance,
                    coreLatencyMeter: coreLatencyMeter,
                    latencyMon: latencyMon)
                {
                    BaselinePath = this.BaselinePath,
                };
            }
        }
    }
}
