namespace ThreadPilot.Core.Tests
{
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;
    using ThreadPilot.ViewModels;

    public sealed class PerformanceViewModelDiagnosticsTests
    {
        [Fact]
        public async Task InitializeAsync_DoesNotStartLiveMonitoringOrScanProcesses()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();

            await viewModel.InitializeAsync();

            harness.Performance.Verify(x => x.StartMonitoringAsync(), Times.Never);
            harness.Performance.Verify(x => x.GetSystemMetricsAsync(It.IsAny<bool>()), Times.Never);
            harness.Performance.Verify(x => x.GetTopCpuProcessesAsync(It.IsAny<int>()), Times.Never);
            harness.Performance.Verify(x => x.GetTopMemoryProcessesAsync(It.IsAny<int>()), Times.Never);
            harness.PowerPlan.Verify(x => x.GetActivePowerPlan(), Times.Never);
        }

        [Fact]
        public async Task ActivateDiagnosticsAsync_LoadsSnapshotWithoutStartingLiveMonitoring()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();

            await viewModel.ActivateDiagnosticsAsync();

            harness.Performance.Verify(x => x.GetSystemMetricsAsync(false), Times.Once);
            harness.Performance.Verify(x => x.GetHistoricalDataAsync(TimeSpan.FromHours(1)), Times.Once);
            harness.Performance.Verify(x => x.GetTopCpuProcessesAsync(25), Times.Once);
            harness.Performance.Verify(x => x.GetTopMemoryProcessesAsync(25), Times.Once);
            harness.PowerPlan.Verify(x => x.GetActivePowerPlan(), Times.Once);
            harness.Performance.Verify(x => x.StartMonitoringAsync(), Times.Never);
            Assert.False(viewModel.IsMonitoring);
            Assert.Empty(await harness.Audit.GetEntriesAsync());
        }

        [Fact]
        public async Task ActivateDiagnosticsAsync_WhileLoading_ShowsIndicatorAndLoadsOnce()
        {
            var harness = new Harness();
            var snapshot = new TaskCompletionSource<SystemPerformanceMetrics>();
            harness.Performance.Setup(x => x.GetSystemMetricsAsync(false)).Returns(snapshot.Task);
            var viewModel = harness.CreateViewModel();

            var first = viewModel.ActivateDiagnosticsAsync();
            await viewModel.SuspendBackgroundMonitoringAsync();
            var second = viewModel.ActivateDiagnosticsAsync();

            Assert.True(viewModel.IsLoading);
            Assert.False(first.IsCompleted);

            snapshot.SetResult(new SystemPerformanceMetrics());
            await Task.WhenAll(first, second);

            Assert.False(viewModel.IsLoading);
            harness.Performance.Verify(x => x.GetSystemMetricsAsync(false), Times.Once);
        }

        [Fact]
        public async Task ActivateDiagnosticsAsync_ShowsUtcMetricTimesAsLocalTime()
        {
            var harness = new Harness();
            var metrics = new SystemPerformanceMetrics { Timestamp = DateTime.UtcNow };
            harness.Performance.Setup(x => x.GetSystemMetricsAsync(false)).ReturnsAsync(metrics);
            var viewModel = harness.CreateViewModel();

            await viewModel.ActivateDiagnosticsAsync();

            // Kind, not the hour: on a UTC machine both times read the same.
            Assert.Equal(DateTimeKind.Local, viewModel.LastUpdateTime.Kind);
            Assert.Equal(DateTimeKind.Local, metrics.LocalTimestamp.Kind);
            Assert.Equal(DateTimeKind.Utc, metrics.Timestamp.Kind);
        }

        [Fact]
        public async Task ActivateDiagnosticsAsync_WhenTheSnapshotFails_HidesIndicator()
        {
            var harness = new Harness(metricsThrows: true);
            var viewModel = harness.CreateViewModel();

            await viewModel.ActivateDiagnosticsAsync();

            Assert.False(viewModel.IsLoading);
            Assert.Equal("Diagnostics snapshot failed", viewModel.MonitoringStatusText);
        }

        [Fact]
        public async Task SuspendBackgroundMonitoringAsync_StopsLiveMonitoringAndDoesNotAutoResume()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();

            await viewModel.StartMonitoringCommand.ExecuteAsync(null);
            await viewModel.SuspendBackgroundMonitoringAsync();
            await viewModel.ResumeBackgroundMonitoringAsync();

            harness.Performance.Verify(x => x.StartMonitoringAsync(), Times.Once);
            harness.Performance.Verify(x => x.StopMonitoringAsync(), Times.Once);
            Assert.False(viewModel.IsMonitoring);
            Assert.Equal("Stopped", viewModel.MonitoringStateText);
        }

        [Fact]
        public async Task StartMonitoringCommand_LogsSuccess_WhenServiceStarts()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();

            await viewModel.StartMonitoringCommand.ExecuteAsync(null);

            harness.Logging.Verify(
                logger => logger.LogUserActionAsync(
                    "OptimizationMonitoringStarted",
                    "Performance monitoring started",
                    null),
                Times.Once);
            var entry = Assert.Single(
                await harness.Audit.GetEntriesAsync(),
                entry => entry.Message == "Performance monitoring started");
            Assert.Equal("Optimization", entry.Category);
            Assert.Equal(ActivityAuditSeverity.Success, entry.Severity);
        }

        [Fact]
        public async Task StartMonitoringCommand_LogsFailure_WhenServiceFails()
        {
            var harness = new Harness(startMonitoringThrows: true);
            var viewModel = harness.CreateViewModel();

            await viewModel.StartMonitoringCommand.ExecuteAsync(null);

            Assert.True(viewModel.HasError);
            harness.Logging.Verify(
                logger => logger.LogUserActionAsync(
                    "OptimizationActionFailed",
                    It.Is<string>(details => details.Contains("Failed to start performance monitoring")),
                    null),
                Times.Once);
            var entry = Assert.Single(
                await harness.Audit.GetEntriesAsync(),
                entry => entry.Message.Contains("Failed to start performance monitoring"));
            Assert.Equal("Optimization", entry.Category);
            Assert.Equal(ActivityAuditSeverity.Error, entry.Severity);
        }

        [Fact]
        public async Task StopMonitoringCommand_StopsServiceAndLogsSuccess()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();

            await viewModel.StopMonitoringCommand.ExecuteAsync(null);

            harness.Performance.Verify(service => service.StopMonitoringAsync(), Times.Once);
            harness.Logging.Verify(
                logger => logger.LogUserActionAsync(
                    "OptimizationMonitoringStopped",
                    "Performance monitoring stopped",
                    null),
                Times.Once);
            var entry = Assert.Single(await harness.Audit.GetEntriesAsync());
            Assert.Equal("Optimization", entry.Category);
            Assert.Equal(ActivityAuditSeverity.Success, entry.Severity);
            Assert.Equal("Performance monitoring stopped", viewModel.StatusMessage);
        }

        [Fact]
        public async Task RefreshMetricsCommand_WhenMetricsFails_LogsFailureSafely()
        {
            var harness = new Harness(metricsThrows: true);
            var viewModel = harness.CreateViewModel();

            await viewModel.RefreshMetricsCommand.ExecuteAsync(null);

            Assert.True(viewModel.HasError);
            harness.Logging.Verify(
                logger => logger.LogUserActionAsync(
                    "OptimizationActionFailed",
                    It.Is<string>(details => details.Contains("Failed to refresh performance snapshot")),
                    null),
                Times.Once);
            var entry = Assert.Single(await harness.Audit.GetEntriesAsync());
            Assert.Equal("Optimization", entry.Category);
            Assert.Equal(ActivityAuditSeverity.Error, entry.Severity);
        }

        [Fact]
        public async Task ClearHistoricalDataCommand_ClearsServiceAndLogsSuccess()
        {
            var harness = new Harness();
            var viewModel = harness.CreateViewModel();

            await viewModel.ClearHistoricalDataCommand.ExecuteAsync(null);

            harness.Performance.Verify(service => service.ClearHistoricalDataAsync(), Times.Once);
            harness.Logging.Verify(
                logger => logger.LogUserActionAsync(
                    "OptimizationHistoryCleared",
                    "Historical metrics cleared",
                    null),
                Times.Once);
            var entry = Assert.Single(await harness.Audit.GetEntriesAsync());
            Assert.Equal("Optimization", entry.Category);
            Assert.Equal(ActivityAuditSeverity.Success, entry.Severity);
            Assert.Equal("Historical data cleared", viewModel.StatusMessage);
        }

        [Fact]
        public void ShowAdvancedDiagnostics_DefaultsToHidden()
        {
            Assert.False(AppNavigationOptions.ShowAdvancedDiagnostics);
        }

        private sealed class Harness
        {
            public Mock<IPerformanceMonitoringService> Performance { get; } = new(MockBehavior.Strict);

            public Mock<IProcessService> Process { get; } = new(MockBehavior.Strict);

            public Mock<IProcessPowerPlanAssociationService> Associations { get; } = new(MockBehavior.Strict);

            public Mock<IPowerPlanService> PowerPlan { get; } = new(MockBehavior.Strict);

            public Mock<IProcessMonitorManagerService> ProcessMonitorManager { get; } = new(MockBehavior.Strict);

            public Mock<ISystemTweaksService> SystemTweaks { get; } = new(MockBehavior.Strict);

            public Mock<IEnhancedLoggingService> Logging { get; } = new(MockBehavior.Loose);

            public ActivityAuditService Audit { get; } = new(NullLogger<ActivityAuditService>.Instance);

            public Harness(bool startMonitoringThrows = false, bool metricsThrows = false)
            {
                if (metricsThrows)
                {
                    this.Performance
                        .Setup(x => x.GetSystemMetricsAsync(It.IsAny<bool>()))
                        .ThrowsAsync(new InvalidOperationException("metrics unavailable"));
                }
                else
                {
                    this.Performance
                        .Setup(x => x.GetSystemMetricsAsync(It.IsAny<bool>()))
                        .ReturnsAsync(new SystemPerformanceMetrics());
                }

                this.Performance
                    .Setup(x => x.GetHistoricalDataAsync(It.IsAny<TimeSpan>()))
                    .ReturnsAsync(new List<SystemPerformanceMetrics>());
                this.Performance
                    .Setup(x => x.GetTopCpuProcessesAsync(It.IsAny<int>()))
                    .ReturnsAsync(new List<ProcessPerformanceInfo>());
                this.Performance
                    .Setup(x => x.GetTopMemoryProcessesAsync(It.IsAny<int>()))
                    .ReturnsAsync(new List<ProcessPerformanceInfo>());
                if (startMonitoringThrows)
                {
                    this.Performance
                        .Setup(x => x.StartMonitoringAsync())
                        .ThrowsAsync(new InvalidOperationException("monitoring unavailable"));
                }
                else
                {
                    this.Performance
                        .Setup(x => x.StartMonitoringAsync())
                        .Returns(Task.CompletedTask);
                }

                this.Performance
                    .Setup(x => x.StopMonitoringAsync())
                    .Returns(Task.CompletedTask);
                this.Performance
                    .Setup(x => x.ClearHistoricalDataAsync())
                    .Returns(Task.CompletedTask);

                this.Associations
                    .Setup(x => x.GetAssociationsAsync())
                    .ReturnsAsync(Array.Empty<ProcessPowerPlanAssociation>());

                this.PowerPlan
                    .Setup(x => x.GetActivePowerPlan())
                    .ReturnsAsync(new PowerPlanModel { Guid = "balanced", Name = "Balanced" });
            }

            public PerformanceViewModel CreateViewModel() =>
                new(
                    this.Performance.Object,
                    this.Process.Object,
                    this.Associations.Object,
                    this.PowerPlan.Object,
                    this.ProcessMonitorManager.Object,
                    this.SystemTweaks.Object,
                    NullLogger<PerformanceViewModel>.Instance,
                    this.Logging.Object,
                    this.Audit);
        }
    }
}
