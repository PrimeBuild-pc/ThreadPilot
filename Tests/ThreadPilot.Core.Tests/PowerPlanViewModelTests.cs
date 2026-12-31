namespace ThreadPilot.Core.Tests
{
    using System.Collections.ObjectModel;
    using System.Windows.Controls;
    using System.Windows.Controls.Primitives;
    using System.Windows.Threading;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;

    public sealed class PowerPlanViewModelTests
    {
        [Fact]
        public async Task DeletePowerPlanCommand_CallsServiceRefreshesAndLogs_WhenPlanIsNotActive()
        {
            var harness = new Harness();
            var deletePlan = new PowerPlanModel { Guid = Harness.DeleteGuid, Name = "Gaming" };
            var viewModel = harness.CreateViewModel();

            await viewModel.DeletePowerPlanCommand.ExecuteAsync(deletePlan);

            harness.PowerPlan.Verify(service => service.DeletePowerPlanAsync(Harness.DeleteGuid), Times.Once);
            harness.PowerPlan.Verify(service => service.GetPowerPlansAsync(), Times.Once);
            harness.Logging.Verify(
                logger => logger.LogUserActionAsync(
                    "PowerPlanDeleted",
                    "Deleted power plan Gaming",
                    $"Guid: {Harness.DeleteGuid}"),
                Times.Once);
            var entry = Assert.Single(await harness.Audit.GetEntriesAsync());
            Assert.Equal("Power Plans", entry.Category);
            Assert.Equal(ActivityAuditSeverity.Success, entry.Severity);
            Assert.Equal("Deleted power plan Gaming", entry.Message);
            Assert.Equal("Power plan deleted: Gaming.", viewModel.StatusMessage);
            Assert.False(viewModel.HasError);
        }

        [Fact]
        public async Task DeletePowerPlanCommand_BlocksActivePlanBeforeCallingService()
        {
            var harness = new Harness();
            var activePlan = new PowerPlanModel { Guid = Harness.ActiveGuid, Name = "Balanced", IsActive = true };
            var viewModel = harness.CreateViewModel();

            await viewModel.DeletePowerPlanCommand.ExecuteAsync(activePlan);

            harness.PowerPlan.Verify(service => service.DeletePowerPlanAsync(It.IsAny<string>()), Times.Never);
            Assert.Equal("Switch to another power plan before deleting the active plan.", viewModel.StatusMessage);
            Assert.True(viewModel.HasError);
            var entry = Assert.Single(await harness.Audit.GetEntriesAsync());
            Assert.Equal("Power Plans", entry.Category);
            Assert.Equal(ActivityAuditSeverity.Warning, entry.Severity);
            Assert.Contains("Switch to another power plan", entry.Message);
        }

        [Fact]
        public async Task DeletePowerPlanCommand_ShowsFailureAndDoesNotCrash_WhenServiceFails()
        {
            var harness = new Harness(deleteSucceeds: false);
            var deletePlan = new PowerPlanModel { Guid = Harness.DeleteGuid, Name = "Gaming" };
            var viewModel = harness.CreateViewModel();

            await viewModel.DeletePowerPlanCommand.ExecuteAsync(deletePlan);

            Assert.Equal("Could not delete power plan Gaming. Windows may not allow this plan to be removed.", viewModel.StatusMessage);
            Assert.True(viewModel.HasError);
        }

        [Fact]
        public async Task DeletePowerPlanCommand_DoesNothingWhenDeclined()
        {
            var harness = new Harness();
            var questions = new List<string>();
            var viewModel = harness.CreateViewModel(question =>
            {
                questions.Add(question);
                return false;
            });

            await viewModel.DeletePowerPlanCommand.ExecuteAsync(new PowerPlanModel { Guid = Harness.DeleteGuid, Name = "Gaming" });

            Assert.Contains("Gaming", Assert.Single(questions), StringComparison.Ordinal);
            harness.PowerPlan.Verify(service => service.DeletePowerPlanAsync(It.IsAny<string>()), Times.Never);
            Assert.Empty(viewModel.StatusMessage);
        }

        [Fact]
        public async Task ImportCustomPlanCommand_ImportsTheGivenFile()
        {
            var harness = new Harness();
            harness.PowerPlan.Setup(service => service.ImportCustomPowerPlan(@"C:\Plans\Quiet.pow")).ReturnsAsync(true);
            var viewModel = harness.CreateViewModel();

            await viewModel.ImportCustomPlanCommand.ExecuteAsync(new PowerPlanModel { Name = "Quiet", FilePath = @"C:\Plans\Quiet.pow" });

            harness.PowerPlan.Verify(service => service.ImportCustomPowerPlan(@"C:\Plans\Quiet.pow"), Times.Once);
            Assert.Equal("Power plan imported: Quiet.", viewModel.StatusMessage);
        }

        [Fact]
        public async Task Refresh_KeepsTheRowsOnScreen_WhenOnlyTheActivePlanChanged()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();
            harness.ReturnPlans(active: "a", "a", "b");
            harness.ReturnFiles(@"C:\Plans\Quiet.pow");
            await viewModel.RefreshPowerPlansCommand.ExecuteAsync(null);
            var plans = viewModel.PowerPlans;
            var files = viewModel.CustomPowerPlans;

            harness.ReturnPlans(active: "b", "a", "b");
            harness.ReturnFiles(@"C:\Plans\Quiet.pow");
            await viewModel.RefreshPowerPlansCommand.ExecuteAsync(null);

            Assert.Same(plans, viewModel.PowerPlans);
            Assert.Same(files, viewModel.CustomPowerPlans);
            Assert.Equal([false, true], viewModel.PowerPlans.Select(plan => plan.IsActive));
            Assert.Same(plans[1], viewModel.ActivePowerPlan);
        }

        [Fact]
        public async Task Refresh_ShowsAddedPlansAndFiles()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();
            harness.ReturnPlans(active: "a", "a");
            await viewModel.RefreshPowerPlansCommand.ExecuteAsync(null);

            harness.ReturnPlans(active: "a", "a", "b");
            harness.ReturnFiles(@"C:\Plans\Quiet.pow");
            await viewModel.RefreshPowerPlansCommand.ExecuteAsync(null);

            Assert.Equal(["a", "b"], viewModel.PowerPlans.Select(plan => plan.Guid));
            Assert.Equal("Quiet", Assert.Single(viewModel.CustomPowerPlans).Name);
        }

        [Fact]
        public void PowerModeSelector_NeverShowsAModeWindowsDoesNotHave()
        {
            var current = PowerModeService.Balanced;
            var modes = new Mock<IPowerModeService>();
            modes.SetupGet(service => service.IsSupported).Returns(true);
            modes.Setup(service => service.GetCurrent()).Returns(() => current);
            var shown = new List<int>();
            PowerPlanViewModel? viewModel = null;

            RunOnStaThread(() =>
            {
                viewModel = new Harness().CreateViewModel(powerModes: modes.Object);
                viewModel.ReadPowerMode();
                var selector = new ComboBox { DataContext = viewModel, DisplayMemberPath = nameof(PowerModeOption.Name) };
                selector.SetBinding(ItemsControl.ItemsSourceProperty, nameof(viewModel.PowerModeOptions));
                selector.SetBinding(Selector.SelectedItemProperty, nameof(viewModel.SelectedPowerMode));
                shown.Add(selector.SelectedIndex);

                selector.SelectedIndex = 2; // refused: Select returns false
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                shown.Add(selector.SelectedIndex); // SelectedItem is already right when the entry on screen is not

                current = PowerModeService.BestEfficiency; // a rule or the change from mains to battery
                viewModel.ReadPowerMode();
                shown.Add(selector.SelectedIndex);
            });

            Assert.Equal([1, 1, 0], shown);
            Assert.Equal("Windows did not change the power mode.", viewModel?.ErrorMessage);
            modes.Verify(service => service.Select(It.IsAny<Guid>()), Times.Once);
        }

        [Fact]
        public async Task TurnOffDevicePowerSaving_ShowsProgressAndReportsRefusingDevicesAsAnError()
        {
            var writing = new TaskCompletionSource<DevicePowerResult>();
            var devices = new Mock<IDevicePowerSavingService>();
            devices.Setup(service => service.GetStateAsync()).ReturnsAsync(new DevicePowerState(3, 0));
            devices.Setup(service => service.DisableAsync()).Returns(writing.Task);
            var viewModel = new Harness().CreateViewModel(devices: devices.Object);

            var command = viewModel.TurnOffDevicePowerSavingCommand.ExecuteAsync(null);
            Assert.True(viewModel.IsBusy);
            Assert.Equal("Applying...", viewModel.StatusMessage);

            writing.SetResult(new DevicePowerResult(Changed: 2, Failed: 1));
            await command;

            Assert.False(viewModel.IsBusy);
            Assert.True(viewModel.HasError);
            Assert.Contains("1 devices refused", viewModel.StatusMessage, StringComparison.Ordinal);
        }

        [Fact]
        public async Task RestoreDevicePowerSaving_KeepsTheMissingDevicesOnScreen()
        {
            var devices = new Mock<IDevicePowerSavingService>();
            devices.Setup(service => service.GetStateAsync()).ReturnsAsync(new DevicePowerState(0, 3));
            devices.Setup(service => service.RestoreAsync()).ReturnsAsync(new DevicePowerResult(Changed: 2, Failed: 0, Missing: 1));
            var viewModel = new Harness().CreateViewModel(devices: devices.Object);

            await viewModel.RestoreDevicePowerSavingCommand.ExecuteAsync(null);

            Assert.True(viewModel.HasError);
            Assert.Contains("1 devices are not connected", viewModel.ErrorMessage, StringComparison.Ordinal);
        }

        [Fact]
        public async Task SetActivePlanCommand_ShowsSuccessStatusAndLogs()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();
            var plan = new PowerPlanModel { Guid = Harness.DeleteGuid, Name = "Gaming" };

            await viewModel.SetActivePlanCommand.ExecuteAsync(plan);

            harness.PowerPlan.Verify(service => service.SetActivePowerPlan(plan), Times.Once);
            Assert.Equal("Power plan applied: Gaming.", viewModel.StatusMessage);
            harness.Logging.Verify(
                logger => logger.LogUserActionAsync(
                    "PowerPlanApplied",
                    "Applied power plan Gaming",
                    $"Guid: {Harness.DeleteGuid}"),
                Times.Once);
            var entry = Assert.Single(await harness.Audit.GetEntriesAsync());
            Assert.Equal("Power Plans", entry.Category);
            Assert.Equal(ActivityAuditSeverity.Success, entry.Severity);
            Assert.Equal("Applied power plan Gaming", entry.Message);
        }

        [Fact]
        public async Task RefreshPowerPlansCommand_ShowsCompletionStatusAndLogs()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();

            await viewModel.RefreshPowerPlansCommand.ExecuteAsync(null);

            Assert.Equal("Power plans refreshed.", viewModel.StatusMessage);
            harness.Logging.Verify(
                logger => logger.LogUserActionAsync(
                    "PowerPlansRefreshed",
                    "Refreshed power plan list",
                    null),
                Times.Once);
            var entry = Assert.Single(await harness.Audit.GetEntriesAsync());
            Assert.Equal("Power Plans", entry.Category);
            Assert.Equal(ActivityAuditSeverity.Success, entry.Severity);
            Assert.Equal("Refreshed power plan list", entry.Message);
        }

        private static void RunOnStaThread(Action action)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            Assert.True(failure == null, failure?.ToString());
        }

        private sealed class Harness
        {
            public const string ActiveGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";
            public const string DeleteGuid = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";

            public Mock<IPowerPlanService> PowerPlan { get; } = new(MockBehavior.Strict);

            public Mock<IEnhancedLoggingService> Logging { get; } = new(MockBehavior.Loose);

            public ActivityAuditService Audit { get; } = new(NullLogger<ActivityAuditService>.Instance);

            public Harness(bool deleteSucceeds = true)
            {
                var active = new PowerPlanModel { Guid = ActiveGuid, Name = "Balanced", IsActive = true };
                var delete = new PowerPlanModel { Guid = DeleteGuid, Name = "Gaming" };

                this.PowerPlan
                    .Setup(service => service.GetPowerPlansAsync())
                    .ReturnsAsync(new ObservableCollection<PowerPlanModel> { active, delete });
                this.PowerPlan
                    .Setup(service => service.GetCustomPowerPlansAsync())
                    .ReturnsAsync(new ObservableCollection<PowerPlanModel>());
                this.PowerPlan
                    .Setup(service => service.GetActivePowerPlan())
                    .ReturnsAsync(active);
                this.PowerPlan
                    .Setup(service => service.SetActivePowerPlan(It.IsAny<PowerPlanModel>()))
                    .ReturnsAsync(true);
                this.PowerPlan
                    .Setup(service => service.DeletePowerPlanAsync(DeleteGuid))
                    .ReturnsAsync(deleteSucceeds);
            }

            /// <summary>New instances at every call, as the service does.</summary>
            public void ReturnPlans(string active, params string[] guids) =>
                this.PowerPlan
                    .Setup(service => service.GetPowerPlansAsync())
                    .ReturnsAsync(new ObservableCollection<PowerPlanModel>(
                        guids.Select(guid => new PowerPlanModel { Guid = guid, Name = "Plan " + guid, IsActive = guid == active })));

            public void ReturnFiles(params string[] paths) =>
                this.PowerPlan
                    .Setup(service => service.GetCustomPowerPlansAsync())
                    .ReturnsAsync(new ObservableCollection<PowerPlanModel>(
                        paths.Select(path => new PowerPlanModel { Name = Path.GetFileNameWithoutExtension(path), FilePath = path })));

            public PowerPlanViewModel CreateViewModel(
                Func<string, bool>? confirm = null,
                IPowerModeService? powerModes = null,
                IDevicePowerSavingService? devices = null) =>
                new(
                    NullLogger<PowerPlanViewModel>.Instance,
                    this.PowerPlan.Object,
                    this.Logging.Object,
                    this.Audit,
                    devicePowerSaving: devices,
                    powerModes: powerModes)
                {
                    Confirm = (message, _) => confirm?.Invoke(message) ?? true,
                };
        }
    }
}
