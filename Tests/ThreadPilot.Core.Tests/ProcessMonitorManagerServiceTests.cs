/*
 * ThreadPilot - process monitor manager unit tests.
 */
namespace ThreadPilot.Core.Tests
{
    using System.Collections.ObjectModel;
    using System.Diagnostics;
    using System.Threading;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed partial class ProcessMonitorManagerServiceTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Start_AppliesRulesToAlreadyRunningProcesses_AndRecoveryReevaluatesSnapshot(bool manual)
        {
            var process = new ProcessModel { ProcessId = 41, Name = "game" };
            var monitor = new FakeProcessMonitorService();
            monitor.RunningProcesses.Add(process);
            var autoApply = CreateAutoApplyService();
            using var manager = CreateService(
                monitor,
                CreateAssociationService(new ProcessMonitorConfiguration()),
                CreatePowerPlanService(), CreateNotificationService(), CreateProcessService(),
                CreateCoreMaskService(), CreateAffinityApplyService(), autoApply);

            if (manual)
            {
                await manager.SetAutomationMonitoringEnabledAsync(true);
            }
            else
            {
                await manager.StartAsync();
            }

            autoApply.Verify(
                x => x.ApplyForDiscoveredProcessesAsync(
                It.Is<IEnumerable<ProcessModel>>(ps => ps.Any(p => p.ProcessId == 41)),
                It.IsAny<Func<ProcessModel, PersistentRuleApplyOptions>>(), It.IsAny<CancellationToken>()), Times.Once);
            autoApply.Verify(x => x.MarkProcessExited(41), Times.Once);
            var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            autoApply.Setup(x => x.ApplyForDiscoveredProcessesAsync(
                It.Is<IEnumerable<ProcessModel>>(ps => ps.Any(p => p.ProcessId == 42)),
                It.IsAny<Func<ProcessModel, PersistentRuleApplyOptions>>(), It.IsAny<CancellationToken>()))
                .Callback(() => applied.TrySetResult())
                .ReturnsAsync(Array.Empty<PersistentRuleAutoApplyResult>());
            monitor.RunningProcesses.Add(new ProcessModel { ProcessId = 42, Name = "missed-during-sleep" });
            monitor.RaiseSnapshotRefreshed();
            await applied.Task.WaitAsync(TimeSpan.FromSeconds(3));
            autoApply.Verify(x => x.MarkProcessExited(41), Times.Exactly(2));
            autoApply.Verify(x => x.MarkProcessExited(42), Times.Once);
        }

        [Fact]
        public async Task StartAsync_WhenFileLoggingCannotInitialize_StillStartsMonitoring()
        {
            var monitor = new FakeProcessMonitorService();
            var diagnostics = CreateEnhancedLogger();
            diagnostics.Setup(x => x.InitializeAsync()).ThrowsAsync(new IOException("Log directory unavailable"));
            using var manager = CreateService(
                monitor,
                CreateAssociationService(new ProcessMonitorConfiguration()),
                CreatePowerPlanService(),
                CreateNotificationService(),
                CreateProcessService(),
                CreateCoreMaskService(),
                CreateAffinityApplyService(),
                enhancedLogger: diagnostics);

            await manager.StartAsync();

            Assert.True(manager.IsRunning);
            Assert.True(monitor.IsMonitoring);
        }

        [Fact]
        public async Task StartAsync_InitializesPersistentLoggingBeforeMonitoring()
        {
            var monitor = new FakeProcessMonitorService();
            var diagnostics = CreateEnhancedLogger();
            var initialized = false;
            diagnostics.Setup(x => x.InitializeAsync())
                .Callback(() => initialized = true)
                .Returns(Task.CompletedTask);
            diagnostics.Setup(x => x.LogSystemEventAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<LogLevel>()))
                .Callback(() => Assert.True(initialized))
                .Returns(Task.CompletedTask);
            using var manager = CreateService(
                monitor,
                CreateAssociationService(new ProcessMonitorConfiguration()),
                CreatePowerPlanService(),
                CreateNotificationService(),
                CreateProcessService(),
                CreateCoreMaskService(),
                CreateAffinityApplyService(),
                enhancedLogger: diagnostics);

            await manager.StartAsync();

            diagnostics.Verify(x => x.InitializeAsync(), Times.Once);
            Assert.True(monitor.IsMonitoring);
        }

        [Fact]
        public async Task StartAsync_LoadsConfiguration_AndStartsMonitoring()
        {
            var processMonitor = new FakeProcessMonitorService();
            var configuration = new ProcessMonitorConfiguration();
            var associationService = CreateAssociationService(configuration);
            var powerPlanService = CreatePowerPlanService();
            var notificationService = CreateNotificationService();
            var processService = CreateProcessService();
            var coreMaskService = CreateCoreMaskService();
            var affinityApplyService = CreateAffinityApplyService();
            var manager = CreateService(
                processMonitor,
                associationService,
                powerPlanService,
                notificationService,
                processService,
                coreMaskService,
                affinityApplyService);

            await manager.StartAsync();

            Assert.True(manager.IsRunning);
            Assert.Equal("Running", manager.Status);
            Assert.Equal(1, processMonitor.StartCalls);
            associationService.Verify(x => x.LoadConfigurationAsync(), Times.Once);
        }

        [Fact]
        public async Task SetAutomationMonitoringEnabledAsync_StopsAndPersistsDisabledState()
        {
            var processMonitor = new FakeProcessMonitorService();
            var settings = new ApplicationSettingsModel();
            var manager = CreateService(
                processMonitor,
                CreateAssociationService(new ProcessMonitorConfiguration()),
                CreatePowerPlanService(),
                CreateNotificationService(),
                CreateProcessService(),
                CreateCoreMaskService(),
                CreateAffinityApplyService(),
                settings: settings);
            await manager.StartAsync();

            await manager.SetAutomationMonitoringEnabledAsync(false);

            Assert.False(manager.IsRunning);
            Assert.Equal(1, processMonitor.StopCalls);
            Assert.False(settings.EnableAutomationMonitoring);
        }

        [Fact]
        public async Task SetAutomationMonitoringEnabledAsync_StartsAndPersistsEnabledState()
        {
            var processMonitor = new FakeProcessMonitorService();
            var settings = new ApplicationSettingsModel { EnableAutomationMonitoring = false };
            var manager = CreateService(
                processMonitor,
                CreateAssociationService(new ProcessMonitorConfiguration()),
                CreatePowerPlanService(),
                CreateNotificationService(),
                CreateProcessService(),
                CreateCoreMaskService(),
                CreateAffinityApplyService(),
                settings: settings);

            await manager.SetAutomationMonitoringEnabledAsync(true);

            Assert.True(manager.IsRunning);
            Assert.Equal(1, processMonitor.StartCalls);
            Assert.True(settings.EnableAutomationMonitoring);
        }

        [Fact]
        public async Task SetAutomationMonitoringEnabledAsync_LateEnableKeepsDisabledPreference()
        {
            var monitor = new FakeProcessMonitorService();
            var settings = new ApplicationSettingsModel { EnableAutomationMonitoring = true };
            var scanEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishScan = new TaskCompletionSource<IReadOnlyList<PersistentRuleAutoApplyResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var autoApply = CreateAutoApplyService();
            autoApply.Setup(x => x.ApplyForDiscoveredProcessesAsync(
                It.IsAny<IEnumerable<ProcessModel>>(), It.IsAny<Func<ProcessModel, PersistentRuleApplyOptions>>(),
                It.IsAny<CancellationToken>())).Returns(() =>
            {
                scanEntered.TrySetResult();
                return finishScan.Task;
            });
            using var manager = CreateService(monitor, CreateAssociationService(new()),
                CreatePowerPlanService(), CreateNotificationService(), CreateProcessService(),
                CreateCoreMaskService(), CreateAffinityApplyService(), autoApply, settings: settings);
            var starting = manager.SetAutomationMonitoringEnabledAsync(true);
            try
            {
                await scanEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await manager.SetAutomationMonitoringEnabledAsync(false);
                Assert.False(settings.EnableAutomationMonitoring);
            }
            finally
            {
                finishScan.TrySetResult(Array.Empty<PersistentRuleAutoApplyResult>());
                await starting.WaitAsync(TimeSpan.FromSeconds(5));
            }

            Assert.False(manager.IsRunning);
            Assert.False(settings.EnableAutomationMonitoring);
        }

        [Fact]
        public async Task StartAsync_SelectsHighestPriorityAssociation()
        {
            var processMonitor = new FakeProcessMonitorService
            {
                RunningProcesses =
                {
                    new ProcessModel { ProcessId = 1, Name = "game-low" },
                    new ProcessModel { ProcessId = 2, Name = "game-high" },
                },
            };

            var configuration = new ProcessMonitorConfiguration
            {
                Associations =
                {
                    new ProcessPowerPlanAssociation("game-low", "plan-low", "Low") { Priority = 1 },
                    new ProcessPowerPlanAssociation("game-high", "plan-high", "High") { Priority = 10 },
                },
                PowerPlanChangeDelayMs = 0,
            };

            var associationService = CreateAssociationService(configuration);
            var powerPlanService = CreatePowerPlanService();
            var notificationService = CreateNotificationService();
            var processService = CreateProcessService();
            var coreMaskService = CreateCoreMaskService();
            var affinityApplyService = CreateAffinityApplyService();
            var manager = CreateService(
                processMonitor,
                associationService,
                powerPlanService,
                notificationService,
                processService,
                coreMaskService,
                affinityApplyService);

            await manager.StartAsync();

            powerPlanService.Verify(
                x => x.SetActivePowerPlanByGuidAsync("plan-high", true),
                Times.Once);
            notificationService.Verify(
                x => x.ShowPowerPlanChangeNotificationAsync("Balanced", "plan-high-name", "game-high"),
                Times.Once);
        }

        [Fact]
        public async Task PersistentRuleAndAssociation_OrderIsObservable()
        {
            var process = new ProcessModel { ProcessId = 10, Name = "game", Priority = ProcessPriorityClass.Normal };
            var processMonitor = new FakeProcessMonitorService();
            var configuration = new ProcessMonitorConfiguration
            {
                PowerPlanChangeDelayMs = 0,
                Associations =
                {
                    new ProcessPowerPlanAssociation("game", "plan-game", "Game")
                    {
                        ProcessPriority = ProcessPriorityClass.Normal.ToString(),
                    },
                },
            };
            var autoApply = CreateAutoApplyService();
            autoApply
                .Setup(x => x.ApplyForProcessStartAsync(process, It.IsAny<Func<ProcessModel, PersistentRuleApplyOptions>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() =>
                {
                    process.Priority = ProcessPriorityClass.High;
                    return
                    [
                        new PersistentRuleAutoApplyResult
                        {
                            Success = true,
                            RuleId = "persistent-high",
                            ProcessId = process.ProcessId,
                            ProcessName = process.Name,
                            RequestedPriority = ProcessPriorityClass.High,
                            ObservedPriority = ProcessPriorityClass.High,
                            PriorityVerified = true,
                        },
                    ];
                });
            var processService = CreateProcessService();
            processService.Setup(x => x.TrackPriorityChange(process.ProcessId, ProcessPriorityClass.High));
            processService
                .Setup(x => x.SetProcessPriority(process, ProcessPriorityClass.Normal, ProcessPriorityWriteSource.PowerPlanAssociation))
                .Returns(() =>
                {
                    process.Priority = ProcessPriorityClass.Normal;
                    return Task.CompletedTask;
                });
            var manager = CreateService(
                processMonitor,
                CreateAssociationService(configuration),
                CreatePowerPlanService(),
                CreateNotificationService(),
                processService,
                CreateCoreMaskService(),
                CreateAffinityApplyService(),
                autoApply);

            await manager.StartAsync();
            processMonitor.RaiseProcessStarted(process);
            await Task.Delay(50);

            Assert.Equal(ProcessPriorityClass.Normal, process.Priority);
            autoApply.Verify(x => x.ApplyForProcessStartAsync(process, It.IsAny<Func<ProcessModel, PersistentRuleApplyOptions>>(), It.IsAny<CancellationToken>()), Times.Once);
            processService.Verify(x => x.SetProcessPriority(process, ProcessPriorityClass.Normal, ProcessPriorityWriteSource.PowerPlanAssociation), Times.Once);
        }

        [Fact]
        public async Task ProcessStarted_WithDelay_TriggersSingleReevaluation()
        {
            var processMonitor = new FakeProcessMonitorService();
            var configuration = new ProcessMonitorConfiguration
            {
                PowerPlanChangeDelayMs = 25,
                Associations =
                {
                    new ProcessPowerPlanAssociation("game", "plan-game", "Game") { Priority = 5 },
                },
            };

            var associationService = CreateAssociationService(configuration);
            var powerPlanService = CreatePowerPlanService();
            var notificationService = CreateNotificationService();
            var processService = CreateProcessService();
            var coreMaskService = CreateCoreMaskService();
            var affinityApplyService = CreateAffinityApplyService();
            var manager = CreateService(
                processMonitor,
                associationService,
                powerPlanService,
                notificationService,
                processService,
                coreMaskService,
                affinityApplyService);

            await manager.StartAsync();
            processMonitor.RaiseProcessStarted(new ProcessModel { ProcessId = 10, Name = "game" });
            processMonitor.RaiseProcessStarted(new ProcessModel { ProcessId = 11, Name = "game" });

            // Slow CI runners can take longer than a fixed delay to fire the timer.
            for (var i = 0; i < 100 && !powerPlanService.Invocations.Any(inv => inv.Method.Name == nameof(IPowerPlanService.SetActivePowerPlanByGuidAsync)); i++)
            {
                await Task.Delay(50);
            }

            // Leave room for a wrong second reevaluation to show up.
            await Task.Delay(150);

            powerPlanService.Verify(
                x => x.SetActivePowerPlanByGuidAsync("plan-game", true),
                Times.Once);
        }

        [Fact]
        public async Task ProcessStarted_SamePlanRequest_IsSuppressedWithinDuplicateWindow()
        {
            var processMonitor = new FakeProcessMonitorService();
            var configuration = new ProcessMonitorConfiguration
            {
                PowerPlanChangeDelayMs = 0,
                Associations =
                {
                    new ProcessPowerPlanAssociation("game", "plan-game", "Game") { Priority = 5 },
                },
            };

            var associationService = CreateAssociationService(configuration);
            var powerPlanService = CreatePowerPlanService();
            var notificationService = CreateNotificationService();
            var processService = CreateProcessService();
            var coreMaskService = CreateCoreMaskService();
            var affinityApplyService = CreateAffinityApplyService();
            var manager = CreateService(
                processMonitor,
                associationService,
                powerPlanService,
                notificationService,
                processService,
                coreMaskService,
                affinityApplyService);

            await manager.StartAsync();
            processMonitor.RaiseProcessStarted(new ProcessModel { ProcessId = 10, Name = "game" });
            processMonitor.RaiseProcessStarted(new ProcessModel { ProcessId = 11, Name = "game" });

            await Task.Delay(100);

            powerPlanService.Verify(
                x => x.SetActivePowerPlanByGuidAsync("plan-game", true),
                Times.Once);
        }

        [Fact]
        public async Task ProcessStarted_WhenPowerPlanChangeFails_DoesNotRetrySamePlanImmediately()
        {
            var processMonitor = new FakeProcessMonitorService();
            var configuration = new ProcessMonitorConfiguration
            {
                PowerPlanChangeDelayMs = 0,
                Associations =
                {
                    new ProcessPowerPlanAssociation("game", "plan-game", "Game") { Priority = 5 },
                },
            };

            var associationService = CreateAssociationService(configuration);
            var powerPlanService = CreatePowerPlanService();
            powerPlanService
                .Setup(x => x.SetActivePowerPlanByGuidAsync("plan-game", true))
                .ReturnsAsync(false);
            var notificationService = CreateNotificationService();
            var processService = CreateProcessService();
            var coreMaskService = CreateCoreMaskService();
            var affinityApplyService = CreateAffinityApplyService();
            var manager = CreateService(
                processMonitor,
                associationService,
                powerPlanService,
                notificationService,
                processService,
                coreMaskService,
                affinityApplyService);

            await manager.StartAsync();
            processMonitor.RaiseProcessStarted(new ProcessModel { ProcessId = 10, Name = "game" });
            processMonitor.RaiseProcessStarted(new ProcessModel { ProcessId = 11, Name = "game" });

            await Task.Delay(100);

            powerPlanService.Verify(
                x => x.SetActivePowerPlanByGuidAsync("plan-game", true),
                Times.Once);
            notificationService.Verify(
                x => x.ShowPowerPlanChangeNotificationAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()),
                Times.Never);
        }

        [Fact]
        public async Task StopAsync_RestoresDefaultPowerPlan_WhenConfigured()
        {
            var processMonitor = new FakeProcessMonitorService
            {
                RunningProcesses =
                {
                    new ProcessModel { ProcessId = 21, Name = "game" },
                },
            };

            var configuration = new ProcessMonitorConfiguration
            {
                DefaultPowerPlanGuid = "plan-default",
                DefaultPowerPlanName = "Balanced",
                PowerPlanChangeDelayMs = 0,
                Associations =
                {
                    new ProcessPowerPlanAssociation("game", "plan-game", "Game") { Priority = 1 },
                },
            };

            var associationService = CreateAssociationService(configuration);
            var powerPlanService = CreatePowerPlanService();
            var notificationService = CreateNotificationService();
            var processService = CreateProcessService();
            var coreMaskService = CreateCoreMaskService();
            var affinityApplyService = CreateAffinityApplyService();
            var manager = CreateService(
                processMonitor,
                associationService,
                powerPlanService,
                notificationService,
                processService,
                coreMaskService,
                affinityApplyService);

            await manager.StartAsync();
            await manager.StopAsync();

            powerPlanService.Verify(
                x => x.SetActivePowerPlanByGuidAsync("plan-default", true),
                Times.AtLeastOnce);
            processService.Verify(x => x.UntrackProcess(21), Times.Once);
            coreMaskService.Verify(x => x.UnregisterMaskApplication(21), Times.Once);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Recovery_WhenThePidWasReused_AppliesTheNewProcessAssociation(bool sameExecutable)
        {
            var started = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var first = new ProcessModel { ProcessId = 42, Name = "first", StartTimeUtc = started };
            var replacement = new ProcessModel
            {
                ProcessId = 42,
                Name = sameExecutable ? "first" : "replacement",
                StartTimeUtc = started.AddMinutes(1),
            };
            var monitor = new FakeProcessMonitorService { RunningProcesses = { first } };
            var config = new ProcessMonitorConfiguration
            {
                PowerPlanChangeDelayMs = 0,
                Associations =
                {
                    new ProcessPowerPlanAssociation("first", "plan-first", "First") { CoreMaskId = "mask-first" },
                    new ProcessPowerPlanAssociation("replacement", "plan-replacement", "Replacement") { CoreMaskId = "mask-replacement" },
                },
            };
            var masks = CreateCoreMaskService();
            masks.SetupGet(x => x.AvailableMasks).Returns(new ObservableCollection<CoreMask>
            {
                new() { Id = "mask-first", Name = "First", BoolMask = new ObservableCollection<bool> { true, false } },
                new() { Id = "mask-replacement", Name = "Replacement", BoolMask = new ObservableCollection<bool> { false, true } },
            });
            masks.Setup(x => x.RegisterMaskApplication(42, It.IsAny<string>()));
            var processes = CreateProcessService();
            processes.Setup(x => x.TrackAppliedMask(42, It.IsAny<string>()));
            var affinity = CreateAffinityApplyService();
            using var manager = CreateService(monitor, CreateAssociationService(config),
                CreatePowerPlanService(), CreateNotificationService(), processes, masks, affinity);

            await manager.StartAsync();
            affinity.Verify(x => x.ApplyAsync(first, 1), Times.Once);
            monitor.RunningProcesses.Clear();
            monitor.RunningProcesses.Add(replacement);
            monitor.RaiseSnapshotRefreshed();

            affinity.Verify(x => x.ApplyAsync(replacement, sameExecutable ? 1 : 2), Times.Once);
        }

        [Theory]
        [InlineData(ProcessPriorityClass.Normal)]
        [InlineData(ProcessPriorityClass.BelowNormal)]
        public async Task Recovery_PreservesAssociationAndManualPriorityWhileReapplyingOtherRuleFields(
            ProcessPriorityClass priorityBeforeRecovery)
        {
            var process = new ProcessModel { ProcessId = 42, Name = "game", Priority = ProcessPriorityClass.Normal };
            var monitor = new FakeProcessMonitorService { RunningProcesses = { process } };
            var configuration = new ProcessMonitorConfiguration
            {
                Associations =
                {
                    new ProcessPowerPlanAssociation("game", "plan-game", "Game")
                    {
                        ProcessPriority = nameof(ProcessPriorityClass.Normal),
                    },
                },
            };
            var settings = new Mock<IApplicationSettingsService>();
            settings.SetupGet(x => x.Settings).Returns(new ApplicationSettingsModel { ApplyPersistentRulesOnProcessStart = true });
            var store = new Mock<IPersistentProcessRuleStore>();
            store.Setup(x => x.LoadAsync()).ReturnsAsync(
            [
                new PersistentProcessRule
                {
                    ProcessName = "game",
                    IsEnabled = true,
                    Priority = ProcessPriorityClass.High,
                    ApplyPriorityOnStart = true,
                    MemoryPriority = ProcessMemoryPriority.Low,
                    ApplyMemoryPriorityOnStart = true,
                },
            ]);
            var processes = CreateProcessService();
            processes.Setup(x => x.RefreshProcessInfo(process)).Returns(Task.CompletedTask);
            processes.Setup(x => x.TrackPriorityChange(42, It.IsAny<ProcessPriorityClass>()));
            processes.Setup(x => x.SetProcessPriority(process, It.IsAny<ProcessPriorityClass>(), It.IsAny<ProcessPriorityWriteSource>()))
                .Callback((ProcessModel target, ProcessPriorityClass priority, ProcessPriorityWriteSource _) => target.Priority = priority)
                .Returns(Task.CompletedTask);
            var actualMemoryPriority = ProcessMemoryPriority.Normal;
            var memory = new Mock<IProcessMemoryPriorityService>();
            memory.Setup(x => x.SetMemoryPriorityAsync(process, It.IsAny<ProcessMemoryPriority>()))
                .Callback((ProcessModel _, ProcessMemoryPriority priority) => actualMemoryPriority = priority)
                .ReturnsAsync(ProcessOperationResult.Succeeded("Memory priority applied", string.Empty));
            var affinity = CreateAffinityApplyService();
            var matcher = new PersistentProcessRuleMatcher();
            var engine = new PersistentRulesEngine(store.Object, matcher, affinity.Object, processes.Object,
                memory.Object, NullLogger<PersistentRulesEngine>.Instance);
            var autoApply = new PersistentRuleAutoApplyService(store.Object, matcher, engine, settings.Object,
                NullLogger<PersistentRuleAutoApplyService>.Instance);
            using var manager = new ProcessMonitorManagerService(
                monitor, CreateAssociationService(configuration).Object, CreatePowerPlanService().Object,
                CreateNotificationService().Object, settings.Object, processes.Object, CreateCoreMaskService().Object,
                affinity.Object, autoApply, new PowerPlanTransitionGate(TimeSpan.FromSeconds(2), () => DateTimeOffset.UtcNow),
                NullLogger<ProcessMonitorManagerService>.Instance, CreateEnhancedLogger().Object);

            await manager.StartAsync();
            Assert.Equal(ProcessPriorityClass.Normal, process.Priority);
            Assert.Equal(ProcessMemoryPriority.Low, actualMemoryPriority);

            process.Priority = priorityBeforeRecovery;
            actualMemoryPriority = ProcessMemoryPriority.Normal;
            monitor.RaiseSnapshotRefreshed();

            Assert.Equal(ProcessMemoryPriority.Low, actualMemoryPriority);
            Assert.Equal(priorityBeforeRecovery, process.Priority);
        }

        [Fact]
        public async Task StartAsync_WhenAnAssociatedProcessStartsDuringTheScan_KeepsItsPowerPlan()
        {
            var monitor = new FakeProcessMonitorService
            {
                RunningProcesses = { new ProcessModel { ProcessId = 80, Name = "unrelated" } },
            };
            var config = new ProcessMonitorConfiguration
            {
                DefaultPowerPlanGuid = "plan-default",
                PowerPlanChangeDelayMs = 0,
                Associations = { new ProcessPowerPlanAssociation("game", "plan-game", "Game") },
            };
            var activePlan = "balanced";
            var power = CreatePowerPlanService();
            power.Setup(x => x.GetActivePowerPlan())
                .ReturnsAsync(() => new PowerPlanModel { Guid = activePlan, Name = activePlan });
            power.Setup(x => x.SetActivePowerPlanByGuidAsync(It.IsAny<string>(), It.IsAny<bool>()))
                .Callback((string id, bool _) => activePlan = id)
                .ReturnsAsync(true);
            var scanEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishScan = new TaskCompletionSource<IReadOnlyList<PersistentRuleAutoApplyResult>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var autoApply = CreateAutoApplyService();
            autoApply.Setup(x => x.ApplyForDiscoveredProcessesAsync(
                It.IsAny<IEnumerable<ProcessModel>>(), It.IsAny<Func<ProcessModel, PersistentRuleApplyOptions>>(), It.IsAny<CancellationToken>())).Returns(() =>
            {
                scanEntered.TrySetResult();
                return finishScan.Task;
            });
            using var manager = CreateService(monitor, CreateAssociationService(config), power,
                CreateNotificationService(), CreateProcessService(), CreateCoreMaskService(), CreateAffinityApplyService(),
                autoApply);
            var evaluation = manager.StartAsync();
            try
            {
                await scanEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                monitor.RaiseProcessStarted(new ProcessModel { ProcessId = 42, Name = "game" });
                Assert.Equal("plan-game", activePlan);
            }
            finally
            {
                finishScan.TrySetResult(Array.Empty<PersistentRuleAutoApplyResult>());
                await evaluation.WaitAsync(TimeSpan.FromSeconds(5));
            }

            Assert.Equal("plan-game", activePlan);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task DiscoveredOrStartedProcess_AppliesConfiguredCoreMaskOnce(bool alreadyRunning)
        {
            var process = new ProcessModel { ProcessId = 31, Name = "game" };
            var processMonitor = new FakeProcessMonitorService();

            var configuration = new ProcessMonitorConfiguration
            {
                PowerPlanChangeDelayMs = 0,
                Associations =
                {
                    new ProcessPowerPlanAssociation("game", "plan-game", "Game")
                    {
                        CoreMaskId = "mask-game",
                        Priority = 5,
                    },
                },
            };

            var associationService = CreateAssociationService(configuration);
            var powerPlanService = CreatePowerPlanService();
            var notificationService = CreateNotificationService();
            var processService = CreateProcessService();
            processService.Setup(x => x.TrackAppliedMask(31, "mask-game"));
            var coreMaskService = CreateCoreMaskService();
            coreMaskService.SetupGet(x => x.AvailableMasks).Returns(new ObservableCollection<CoreMask>
            {
                new()
                {
                    Id = "mask-game",
                    Name = "Game Mask",
                    BoolMask = new ObservableCollection<bool> { true, false },
                },
            });
            coreMaskService.Setup(x => x.RegisterMaskApplication(31, "mask-game"));
            var affinityApplyService = CreateAffinityApplyService();
            var manager = CreateService(
                processMonitor,
                associationService,
                powerPlanService,
                notificationService,
                processService,
                coreMaskService,
                affinityApplyService);

            if (alreadyRunning)
            {
                processMonitor.RunningProcesses.Add(process);
            }

            await manager.StartAsync();
            affinityApplyService.Verify(x => x.ApplyAsync(process, 1), alreadyRunning ? Times.Once() : Times.Never());
            processMonitor.RaiseProcessStarted(process);
            processMonitor.RaiseProcessStarted(process);
            await manager.EvaluateCurrentProcessesAsync();

            affinityApplyService.Verify(x => x.ApplyAsync(process, 1), Times.Once);
            processService.Verify(x => x.TrackAppliedMask(31, "mask-game"), Times.Once);
            coreMaskService.Verify(x => x.RegisterMaskApplication(31, "mask-game"), Times.Once);
        }

        [Fact]
        public async Task ProcessStarted_AppliesPersistentRulesThroughCoordinator()
        {
            var process = new ProcessModel { ProcessId = 41, Name = "game.exe" };
            var processMonitor = new FakeProcessMonitorService();
            var configuration = new ProcessMonitorConfiguration();
            var associationService = CreateAssociationService(configuration);
            var powerPlanService = CreatePowerPlanService();
            var notificationService = CreateNotificationService();
            var processService = CreateProcessService();
            var coreMaskService = CreateCoreMaskService();
            var affinityApplyService = CreateAffinityApplyService();
            var autoApplyService = CreateAutoApplyService();
            var manager = CreateService(
                processMonitor,
                associationService,
                powerPlanService,
                notificationService,
                processService,
                coreMaskService,
                affinityApplyService,
                autoApplyService);

            await manager.StartAsync();
            processMonitor.RaiseProcessStarted(process);
            await Task.Delay(100);

            autoApplyService.Verify(
                x => x.ApplyForDiscoveredProcessesAsync(
                    It.IsAny<IEnumerable<ProcessModel>>(),
                    It.IsAny<Func<ProcessModel, PersistentRuleApplyOptions>>(), It.IsAny<CancellationToken>()),
                Times.Once);
            autoApplyService.Verify(
                x => x.ApplyForProcessStartAsync(process, It.IsAny<Func<ProcessModel, PersistentRuleApplyOptions>>(), It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Fact]
        public async Task EvaluateCurrentProcessesAsync_WhenPersistentRuleSnapshotApplyCancels_DoesNotLogWarning()
        {
            var processMonitor = new FakeProcessMonitorService
            {
                RunningProcesses =
                {
                    new ProcessModel { ProcessId = 42, Name = "game.exe" },
                },
            };
            var configuration = new ProcessMonitorConfiguration();
            var associationService = CreateAssociationService(configuration);
            var powerPlanService = CreatePowerPlanService();
            var notificationService = CreateNotificationService();
            var processService = CreateProcessService();
            var coreMaskService = CreateCoreMaskService();
            var affinityApplyService = CreateAffinityApplyService();
            var autoApplyService = CreateAutoApplyService();
            autoApplyService
                .Setup(x => x.ApplyForDiscoveredProcessesAsync(
                    It.IsAny<IEnumerable<ProcessModel>>(),
                    It.IsAny<Func<ProcessModel, PersistentRuleApplyOptions>>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new OperationCanceledException());
            var logger = new CapturingLogger<ProcessMonitorManagerService>();
            var manager = CreateService(
                processMonitor,
                associationService,
                powerPlanService,
                notificationService,
                processService,
                coreMaskService,
                affinityApplyService,
                autoApplyService,
                logger);

            await manager.StartAsync();
            await manager.EvaluateCurrentProcessesAsync();

            Assert.Empty(logger.WarningMessages);
        }

        [Fact]
        public async Task ProcessStarted_WhenPersistentRuleAutoApplyCancels_DoesNotLogWarning()
        {
            var process = new ProcessModel { ProcessId = 43, Name = "game.exe" };
            var processMonitor = new FakeProcessMonitorService();
            var configuration = new ProcessMonitorConfiguration();
            var associationService = CreateAssociationService(configuration);
            var powerPlanService = CreatePowerPlanService();
            var notificationService = CreateNotificationService();
            var processService = CreateProcessService();
            var coreMaskService = CreateCoreMaskService();
            var affinityApplyService = CreateAffinityApplyService();
            var autoApplyService = CreateAutoApplyService();
            autoApplyService
                .Setup(x => x.ApplyForProcessStartAsync(
                    process,
                    It.IsAny<Func<ProcessModel, PersistentRuleApplyOptions>>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new OperationCanceledException());
            var logger = new CapturingLogger<ProcessMonitorManagerService>();
            var manager = CreateService(
                processMonitor,
                associationService,
                powerPlanService,
                notificationService,
                processService,
                coreMaskService,
                affinityApplyService,
                autoApplyService,
                logger);

            await manager.StartAsync();
            processMonitor.RaiseProcessStarted(process);
            await Task.Delay(100);

            Assert.Empty(logger.WarningMessages);
        }

        [Fact]
        public async Task EvaluateCurrentProcessesAsync_WhenPersistentRuleAutoApplyThrows_LogsWarningWithoutBreakingRefresh()
        {
            var processMonitor = new FakeProcessMonitorService
            {
                RunningProcesses =
                {
                    new ProcessModel { ProcessId = 44, Name = "game.exe" },
                },
            };
            var configuration = new ProcessMonitorConfiguration();
            var associationService = CreateAssociationService(configuration);
            var powerPlanService = CreatePowerPlanService();
            var notificationService = CreateNotificationService();
            var processService = CreateProcessService();
            var coreMaskService = CreateCoreMaskService();
            var affinityApplyService = CreateAffinityApplyService();
            var autoApplyService = CreateAutoApplyService();
            autoApplyService
                .Setup(x => x.ApplyForDiscoveredProcessesAsync(
                    It.IsAny<IEnumerable<ProcessModel>>(),
                    It.IsAny<Func<ProcessModel, PersistentRuleApplyOptions>>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("auto apply failed"));
            var logger = new CapturingLogger<ProcessMonitorManagerService>();
            var manager = CreateService(
                processMonitor,
                associationService,
                powerPlanService,
                notificationService,
                processService,
                coreMaskService,
                affinityApplyService,
                autoApplyService,
                logger);

            await manager.StartAsync();
            await manager.EvaluateCurrentProcessesAsync();

            Assert.Contains(
                logger.WarningMessages,
                message => message.Contains("snapshot refresh", StringComparison.OrdinalIgnoreCase));
            Assert.True(manager.IsRunning);
        }

        [Fact]
        public async Task ProcessStarted_WhenPersistentRuleAutoApplyThrows_LogsWarningWithoutBreakingStartHandling()
        {
            var process = new ProcessModel { ProcessId = 45, Name = "game.exe" };
            var processMonitor = new FakeProcessMonitorService();
            var configuration = new ProcessMonitorConfiguration();
            var associationService = CreateAssociationService(configuration);
            var powerPlanService = CreatePowerPlanService();
            var notificationService = CreateNotificationService();
            var processService = CreateProcessService();
            var coreMaskService = CreateCoreMaskService();
            var affinityApplyService = CreateAffinityApplyService();
            var autoApplyService = CreateAutoApplyService();
            autoApplyService
                .Setup(x => x.ApplyForProcessStartAsync(
                    process,
                    It.IsAny<Func<ProcessModel, PersistentRuleApplyOptions>>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("auto apply failed"));
            var logger = new CapturingLogger<ProcessMonitorManagerService>();
            var manager = CreateService(
                processMonitor,
                associationService,
                powerPlanService,
                notificationService,
                processService,
                coreMaskService,
                affinityApplyService,
                autoApplyService,
                logger);

            await manager.StartAsync();
            processMonitor.RaiseProcessStarted(process);
            await Task.Delay(100);

            Assert.Contains(
                logger.WarningMessages,
                message => message.Contains("Persistent rule auto-apply failed", StringComparison.OrdinalIgnoreCase));
            Assert.True(manager.IsRunning);
        }

        [Fact]
        public async Task ProcessStarted_WhenPersistentRuleAutoApplySucceeds_LogsEnhancedMonitoringEvent()
        {
            var process = new ProcessModel { ProcessId = 46, Name = "game.exe" };
            var processMonitor = new FakeProcessMonitorService();
            var configuration = new ProcessMonitorConfiguration();
            var associationService = CreateAssociationService(configuration);
            var powerPlanService = CreatePowerPlanService();
            var notificationService = CreateNotificationService();
            var processService = CreateProcessService();
            var coreMaskService = CreateCoreMaskService();
            var affinityApplyService = CreateAffinityApplyService();
            var autoApplyService = CreateAutoApplyService();
            autoApplyService
                .Setup(x => x.ApplyForProcessStartAsync(
                    process,
                    It.IsAny<Func<ProcessModel, PersistentRuleApplyOptions>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[]
                {
                    new PersistentRuleAutoApplyResult
                    {
                        Success = true,
                        RuleId = "rule-game",
                        ProcessId = process.ProcessId,
                        ProcessName = process.Name,
                        UserMessage = "Persistent rule applied.",
                    },
                });
            var enhancedLogger = CreateEnhancedLogger();
            var manager = CreateService(
                processMonitor,
                associationService,
                powerPlanService,
                notificationService,
                processService,
                coreMaskService,
                affinityApplyService,
                autoApplyService,
                enhancedLogger: enhancedLogger);

            await manager.StartAsync();
            processMonitor.RaiseProcessStarted(process);
            await Task.Delay(100);

            enhancedLogger.Verify(
                x => x.LogProcessMonitoringEventAsync(
                    LogEventTypes.ProcessMonitoring.AssociationTriggered,
                    process.Name,
                    process.ProcessId,
                    It.Is<string>(message => message.Contains("Persistent rule 'rule-game' applied automatically", StringComparison.Ordinal))),
                Times.Once);
        }

        [Fact]
        public async Task ProcessStarted_WhenPersistentRuleAutoApplyReturnsFailure_DoesNotNotifyOrThrow()
        {
            var process = new ProcessModel { ProcessId = 47, Name = "game.exe" };
            var processMonitor = new FakeProcessMonitorService();
            var configuration = new ProcessMonitorConfiguration();
            var associationService = CreateAssociationService(configuration);
            var powerPlanService = CreatePowerPlanService();
            var notificationService = CreateNotificationService();
            var processService = CreateProcessService();
            var coreMaskService = CreateCoreMaskService();
            var affinityApplyService = CreateAffinityApplyService();
            var autoApplyService = CreateAutoApplyService();
            autoApplyService
                .Setup(x => x.ApplyForProcessStartAsync(
                    process,
                    It.IsAny<Func<ProcessModel, PersistentRuleApplyOptions>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[]
                {
                    new PersistentRuleAutoApplyResult
                    {
                        Success = false,
                        RuleId = "rule-game",
                        ProcessId = process.ProcessId,
                        ProcessName = process.Name,
                        UserMessage = ProcessOperationUserMessages.AccessDenied,
                        IsAccessDenied = true,
                    },
                });
            var manager = CreateService(
                processMonitor,
                associationService,
                powerPlanService,
                notificationService,
                processService,
                coreMaskService,
                affinityApplyService,
                autoApplyService);

            await manager.StartAsync();
            processMonitor.RaiseProcessStarted(process);
            await Task.Delay(100);

            Assert.True(manager.IsRunning);
            notificationService.Verify(
                x => x.ShowNotificationAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<NotificationType>()),
                Times.Never);
            notificationService.Verify(
                x => x.ShowErrorNotificationAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Exception?>(), It.IsAny<bool>()),
                Times.Never);
        }

        [Fact]
        public async Task ProcessStarted_WithoutRelevantAssociation_DoesNotEnrichOrPersistEventLog()
        {
            var processMonitor = new FakeProcessMonitorService();
            var configuration = new ProcessMonitorConfiguration();
            var processService = CreateProcessService();
            var enhancedLogger = CreateEnhancedLogger();
            var manager = CreateService(
                processMonitor,
                CreateAssociationService(configuration),
                CreatePowerPlanService(),
                CreateNotificationService(),
                processService,
                CreateCoreMaskService(),
                CreateAffinityApplyService(),
                enhancedLogger: enhancedLogger);

            await manager.StartAsync();
            enhancedLogger.Invocations.Clear();
            processMonitor.RaiseProcessStarted(new ProcessModel { ProcessId = 42, Name = "irrelevant" });
            await Task.Delay(100);

            processService.Verify(
                service => service.RefreshProcessInfo(It.IsAny<ProcessModel>()),
                Times.Never);
            enhancedLogger.Verify(
                logger => logger.LogProcessMonitoringEventAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<int>(),
                    It.IsAny<string>()),
                Times.Never);
        }

        [Fact]
        public async Task ProcessStopped_AlwaysClearsPidCaches()
        {
            var processMonitor = new FakeProcessMonitorService();
            var processService = CreateProcessService();
            var coreMaskService = CreateCoreMaskService();
            var autoApplyService = CreateAutoApplyService();
            var manager = CreateService(
                processMonitor,
                CreateAssociationService(new ProcessMonitorConfiguration()),
                CreatePowerPlanService(),
                CreateNotificationService(),
                processService,
                coreMaskService,
                CreateAffinityApplyService(),
                autoApplyService);

            await manager.StartAsync();
            processMonitor.RaiseProcessStopped(new ProcessModel { ProcessId = 73, Name = "short-lived" });
            await Task.Delay(100);

            autoApplyService.Verify(service => service.MarkProcessExited(73), Times.Once);
            coreMaskService.Verify(service => service.UnregisterMaskApplication(73), Times.Once);
            processService.Verify(service => service.UntrackProcess(73), Times.Once);
        }

        [Fact]
        public async Task Dispose_CompletesOnBlockingSynchronizationContext()
        {
            var processMonitor = new FakeProcessMonitorService
            {
                StopMonitoringAsyncImpl = async () =>
                {
                    await Task.Yield();
                },
            };

            var configuration = new ProcessMonitorConfiguration();
            var associationService = CreateAssociationService(configuration);
            var powerPlanService = CreatePowerPlanService();
            var notificationService = CreateNotificationService();
            var processService = CreateProcessService();
            var coreMaskService = CreateCoreMaskService();
            var affinityApplyService = CreateAffinityApplyService();
            var manager = CreateService(
                processMonitor,
                associationService,
                powerPlanService,
                notificationService,
                processService,
                coreMaskService,
                affinityApplyService);

            await manager.StartAsync();

            Exception? disposeException = null;
            using var completed = new ManualResetEventSlim(false);
            var disposeThread = new Thread(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new BlockingSynchronizationContext());

                try
                {
                    manager.Dispose();
                }
                catch (Exception ex)
                {
                    disposeException = ex;
                }
                finally
                {
                    completed.Set();
                }
            });

            disposeThread.Start();

            // A deadlock never ends, so a generous limit still catches it; one second was too short on a busy build server.
            Assert.True(completed.Wait(TimeSpan.FromSeconds(10)), "Dispose did not complete.");
            Assert.Null(disposeException);
            Assert.Equal(1, processMonitor.StopCalls);
            Assert.Equal(1, processMonitor.DisposeCalls);
        }

        [Fact]
        public async Task StopAsync_CancelsUnassociatedAutomationAndRestartGetsFreshLifetime()
        {
            var monitor = new FakeProcessMonitorService();
            var automation = CreateAutoApplyService();
            var tokens = new List<CancellationToken>();
            automation.Setup(x => x.ApplyForProcessStartAsync(
                It.IsAny<ProcessModel>(), It.IsAny<Func<ProcessModel, PersistentRuleApplyOptions>>(), It.IsAny<CancellationToken>()))
                .Callback((ProcessModel _, Func<ProcessModel, PersistentRuleApplyOptions> _, CancellationToken token) => tokens.Add(token))
                .ReturnsAsync(Array.Empty<PersistentRuleAutoApplyResult>());
            using var manager = CreateService(
                monitor,
                CreateAssociationService(new ProcessMonitorConfiguration()),
                CreatePowerPlanService(),
                CreateNotificationService(),
                CreateProcessService(),
                CreateCoreMaskService(),
                CreateAffinityApplyService(),
                automation);

            await manager.StartAsync();
            monitor.RaiseProcessStarted(new ProcessModel { ProcessId = 42, Name = "game" });
            Assert.Single(tokens);
            Assert.True(tokens[0].CanBeCanceled);
            Assert.False(tokens[0].IsCancellationRequested);

            await manager.StopAsync();
            Assert.True(tokens[0].IsCancellationRequested);
            await manager.StartAsync();
            monitor.RaiseProcessStarted(new ProcessModel { ProcessId = 43, Name = "game" });
            Assert.Equal(2, tokens.Count);
            Assert.False(tokens[1].IsCancellationRequested);
            await manager.StopAsync();
            Assert.True(tokens[1].IsCancellationRequested);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(25)]
        public async Task ProcessStopped_DuringStartRefresh_DoesNotApplyExitedProcessPlan(int delayMs)
        {
            var processMonitor = new FakeProcessMonitorService();
            var process = new ProcessModel { ProcessId = 21, Name = "game" };
            var powerPlans = new PowerPlanState();
            var processService = CreateProcessService();
            var refresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            processService.Setup(x => x.IsProcessStillRunning(process)).ReturnsAsync(false);
            var pathAssociation = new ProcessPowerPlanAssociation("game", "plan-game", "Game")
            {
                MatchByPath = true,
                ExecutablePath = @"C:\Games\game.exe",
                Priority = 10,
            };
            using var manager = CreatePowerPlanManager(processMonitor, powerPlans, processService, delayMs, pathAssociation);
            processService.Setup(x => x.RefreshProcessInfo(process)).Returns(refresh.Task);

            await manager.StartAsync();
            processMonitor.RaiseProcessStarted(process);
            processService.Verify(x => x.RefreshProcessInfo(process), Times.Once);
            processMonitor.RaiseProcessStopped(process);
            refresh.SetException(new InvalidOperationException("Process no longer exists"));

            // Give the start continuation and the delayed power plan callback time to finish.
            await Task.WhenAny(powerPlans.GameApplied.Task, Task.Delay(500));
            Assert.Equal("balanced", powerPlans.Active);
            Assert.Empty(manager.RunningAssociatedProcesses);
            powerPlans.Service.Verify(x => x.SetActivePowerPlanByGuidAsync("plan-game", true), Times.Never);
        }

        [Fact]
        public async Task ProcessStopped_DuringActivePlanRead_SkipsExitedProcessPlan()
        {
            var processMonitor = new FakeProcessMonitorService();
            var process = new ProcessModel { ProcessId = 21, Name = "game" };
            var powerPlans = new PowerPlanState();
            var processService = CreateProcessService();
            using var manager = CreatePowerPlanManager(processMonitor, powerPlans, processService);
            await manager.StartAsync();

            var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishRead = new TaskCompletionSource<PowerPlanModel?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var restoreChecked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            powerPlans.Service.SetupSequence(x => x.GetActivePowerPlan())
                .Returns(() =>
                {
                    readStarted.TrySetResult();
                    return finishRead.Task;
                })
                .Returns(() =>
                {
                    restoreChecked.TrySetResult();
                    return Task.FromResult<PowerPlanModel?>(powerPlans.Current);
                })
                .Returns(() => Task.FromResult<PowerPlanModel?>(powerPlans.Current));

            processMonitor.RaiseProcessStarted(process);
            try
            {
                await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                processMonitor.RaiseProcessStopped(process);
            }
            finally
            {
                finishRead.TrySetResult(powerPlans.Current);
            }

            await restoreChecked.Task.WaitAsync(TimeSpan.FromSeconds(5));
            powerPlans.Service.Verify(x => x.SetActivePowerPlanByGuidAsync("plan-game", true), Times.Never);
            Assert.Equal("balanced", powerPlans.Active);
        }

        [Fact]
        public async Task ProcessStopped_RestoresDefaultOnlyAfterLastInstanceExits()
        {
            var processMonitor = new FakeProcessMonitorService();
            var first = new ProcessModel { ProcessId = 21, Name = "game" };
            var second = new ProcessModel { ProcessId = 22, Name = "game" };
            var powerPlans = new PowerPlanState();
            using var manager = CreatePowerPlanManager(processMonitor, powerPlans, CreateProcessService());

            await manager.StartAsync();
            processMonitor.RaiseProcessStarted(first);
            processMonitor.RaiseProcessStarted(second);
            await powerPlans.GameApplied.Task.WaitAsync(TimeSpan.FromSeconds(5));
            processMonitor.RaiseProcessStopped(first);
            Assert.Equal("plan-game", powerPlans.Active);
            powerPlans.Service.Verify(x => x.SetActivePowerPlanByGuidAsync("balanced", true), Times.Never);

            processMonitor.RaiseProcessStopped(second);
            await powerPlans.DefaultRestored.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("balanced", powerPlans.Active);
            Assert.Empty(manager.RunningAssociatedProcesses);
        }

        [Fact]
        public async Task Snapshot_WhenPidIsReusedByUnassociatedProcess_RestoresDefaultPlan()
        {
            var game = new ProcessModel { ProcessId = 21, Name = "game" };
            var monitor = new FakeProcessMonitorService { RunningProcesses = { game } };
            var plans = new PowerPlanState();
            using var manager = CreatePowerPlanManager(monitor, plans, CreateProcessService());

            await manager.StartAsync();
            Assert.Equal("plan-game", plans.Active);

            monitor.RunningProcesses.Clear();
            monitor.RunningProcesses.Add(new ProcessModel { ProcessId = 21, Name = "unrelated" });
            await manager.EvaluateCurrentProcessesAsync();

            Assert.Equal("balanced", plans.Active);
            Assert.Empty(manager.RunningAssociatedProcesses);
        }

        [Fact]
        public async Task ProcessStopped_DuringPlanChange_ReevaluatesAfterTheWrite()
        {
            var processMonitor = new FakeProcessMonitorService();
            var game = new ProcessModel { ProcessId = 21, Name = "game" };
            var secondary = new ProcessModel { ProcessId = 22, Name = "secondary" };
            var powerPlans = new PowerPlanState();
            var writeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            powerPlans.Service.Setup(x => x.SetActivePowerPlanByGuidAsync("plan-game", true))
                .Returns(async () =>
                {
                    writeStarted.TrySetResult();
                    await finishWrite.Task;
                    return powerPlans.SetActive("plan-game");
                });
            using var manager = CreatePowerPlanManager(
                processMonitor, powerPlans, CreateProcessService(),
                delayMs: 25, additionalAssociation: new ProcessPowerPlanAssociation("secondary", "plan-secondary", "Secondary"));
            await manager.StartAsync();
            processMonitor.RaiseProcessStarted(game);
            try
            {
                await writeStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                processMonitor.RaiseProcessStarted(secondary);
                processMonitor.RaiseProcessStopped(game);
                processMonitor.RaiseProcessStopped(secondary);
            }
            finally
            {
                finishWrite.TrySetResult();
            }

            await powerPlans.DefaultRestored.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("balanced", powerPlans.Active);
            powerPlans.Service.Verify(x => x.SetActivePowerPlanByGuidAsync("plan-secondary", true), Times.Never);
        }

        [Fact]
        public async Task RuleEnd_WithoutADefaultPlan_PutsBackThePlanTheRuleReplaced()
        {
            var monitor = new FakeProcessMonitorService { RunningProcesses = { new ProcessModel { ProcessId = 21, Name = "game" } } };
            var plans = new PowerPlanState();
            plans.SetActive("vendor-plan");
            using var manager = CreatePowerPlanManager(monitor, plans, CreateProcessService(), defaultPlanGuid: string.Empty);
            await manager.StartAsync();
            Assert.Equal("plan-game", plans.Active);

            monitor.RunningProcesses.Clear();
            await manager.EvaluateCurrentProcessesAsync();

            Assert.Equal("vendor-plan", plans.Active);
        }

        [Fact]
        public async Task RuleEnd_WithoutADefaultPlan_KeepsAPlanChosenMeanwhile()
        {
            var monitor = new FakeProcessMonitorService { RunningProcesses = { new ProcessModel { ProcessId = 21, Name = "game" } } };
            var plans = new PowerPlanState();
            plans.SetActive("vendor-plan");
            using var manager = CreatePowerPlanManager(monitor, plans, CreateProcessService(), defaultPlanGuid: string.Empty);
            await manager.StartAsync();
            plans.SetActive("chosen-by-hand");

            monitor.RunningProcesses.Clear();
            await manager.EvaluateCurrentProcessesAsync();

            Assert.Equal("chosen-by-hand", plans.Active);
        }

        [Fact]
        public async Task RuleEnd_AfterAnotherRuleTookOver_PutsBackThePlanBeforeBoth()
        {
            var monitor = new FakeProcessMonitorService { RunningProcesses = { new ProcessModel { ProcessId = 21, Name = "game" } } };
            var plans = new PowerPlanState();
            plans.SetActive("vendor-plan");
            using var manager = CreatePowerPlanManager(
                monitor,
                plans,
                CreateProcessService(),
                additionalAssociation: new ProcessPowerPlanAssociation("render", "plan-render", "Render"),
                defaultPlanGuid: string.Empty);
            await manager.StartAsync();
            monitor.RunningProcesses.Clear();
            monitor.RunningProcesses.Add(new ProcessModel { ProcessId = 22, Name = "render" });
            await manager.EvaluateCurrentProcessesAsync();
            Assert.Equal("plan-render", plans.Active);

            monitor.RunningProcesses.Clear();
            await manager.EvaluateCurrentProcessesAsync();

            Assert.Equal("vendor-plan", plans.Active);
        }

        [Fact]
        public async Task StopAsync_WithoutADefaultPlan_PutsBackThePlanTheRuleReplaced()
        {
            var monitor = new FakeProcessMonitorService { RunningProcesses = { new ProcessModel { ProcessId = 21, Name = "game" } } };
            var plans = new PowerPlanState();
            plans.SetActive("vendor-plan");
            using var manager = CreatePowerPlanManager(monitor, plans, CreateProcessService(), defaultPlanGuid: string.Empty);
            await manager.StartAsync();
            Assert.Equal("plan-game", plans.Active);

            await manager.StopAsync();

            Assert.Equal("vendor-plan", plans.Active);
        }

        [Fact]
        public async Task PowerSourceChange_WhileARuleIsInCharge_AppliesItsModeToTheNewSource()
        {
            var efficiency = PowerModeService.BestEfficiency;
            var configuration = new ProcessMonitorConfiguration
            {
                PowerPlanChangeDelayMs = 0,
                Associations = { new ProcessPowerPlanAssociation("game", "plan-game", "Game") { PowerModeGuid = efficiency.ToString("D") } },
            };
            var source = PowerSource.PluggedIn;
            var modes = new Dictionary<PowerSource, Guid>
            {
                [PowerSource.PluggedIn] = PowerModeService.Balanced,
                [PowerSource.OnBattery] = PowerModeService.Balanced,
            };
            var powerModes = new PowerModeService(NullLogger<PowerModeService>.Instance)
            {
                ReadIsSupported = () => true,
                ReadSource = () => source,
                ReadMode = power => modes[power],
                WriteMode = mode =>
                {
                    modes[source] = mode;
                    return 0;
                },
                Record = (_, _, _) => { },
                LoadReplaced = _ => null,
                SaveReplaced = (_, _) => { },
            };
            var monitor = new FakeProcessMonitorService { RunningProcesses = { new ProcessModel { ProcessId = 21, Name = "game" } } };
            using var manager = CreateService(
                monitor, CreateAssociationService(configuration), new PowerPlanState().Service, CreateNotificationService(),
                CreateProcessService(), CreateCoreMaskService(), CreateAffinityApplyService(), powerModeService: powerModes);
            await manager.StartAsync();
            Assert.Equal(efficiency, modes[PowerSource.PluggedIn]);

            // Windows still works on the old source when it announces the change: a mode written then would go to that one.
            manager.WaitForPowerSourceToSettle = () =>
            {
                source = PowerSource.OnBattery;
                return Task.CompletedTask;
            };
            await manager.OnPowerSourceChangedAsync();

            Assert.Equal(efficiency, modes[PowerSource.OnBattery]);
        }

        [Fact]
        public async Task PowerSourceChange_KeepsAPlanChosenByHand()
        {
            var plans = new PowerPlanState();
            using var manager = CreatePowerPlanManager(new FakeProcessMonitorService(), plans, CreateProcessService());
            await manager.StartAsync();
            plans.SetActive("chosen-by-hand");
            manager.WaitForPowerSourceToSettle = () => Task.CompletedTask;

            await manager.OnPowerSourceChangedAsync();

            Assert.Equal("chosen-by-hand", plans.Active);
        }

        // Windows sends the same event each time the battery charge changes.
        [Fact]
        public void PowerStatusEvents_CountOnlyWhenTheSourceChanges()
        {
            using var manager = CreatePowerPlanManager(new FakeProcessMonitorService(), new PowerPlanState(), CreateProcessService());
            var now = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus;
            var other = now == System.Windows.Forms.PowerLineStatus.Online ? System.Windows.Forms.PowerLineStatus.Offline : System.Windows.Forms.PowerLineStatus.Online;

            Assert.False(manager.PowerLineChanged(now));
            Assert.True(manager.PowerLineChanged(other));
            Assert.False(manager.PowerLineChanged(other));
            Assert.True(manager.PowerLineChanged(now));
        }

        [Fact]

        public async Task RulePlanChanges_AreListedInActivity()

        {

            var processMonitor = new FakeProcessMonitorService();

            var plans = new PowerPlanState();

            var activity = new ActivityAuditService(NullLogger<ActivityAuditService>.Instance);

            using var manager = CreatePowerPlanManager(processMonitor, plans, CreateProcessService(), activity: activity);

            var game = new ProcessModel { ProcessId = 10, Name = "game" };



            await manager.StartAsync();

            processMonitor.RaiseProcessStarted(game);

            await plans.GameApplied.Task.WaitAsync(TimeSpan.FromSeconds(10));

            processMonitor.RaiseProcessStopped(game);

            await plans.DefaultRestored.Task.WaitAsync(TimeSpan.FromSeconds(10));

            await WaitForEntriesAsync(activity, 2);



            var entries = (await activity.GetEntriesAsync()).Reverse().ToList();

            Assert.All(entries, entry => Assert.Equal("Power Plans", entry.Category));

            Assert.All(entries, entry => Assert.Equal(ActivityAuditSeverity.Success, entry.Severity));

            Assert.Equal("Power plan changed to plan-game-name for game", entries[0].Message);

            Assert.Equal("Power plan put back to balanced-name: no rule asks for another one", entries[1].Message);

        }



        [Fact]

        public async Task RefusedRulePlanChange_IsListedInActivityOnce()

        {

            var plans = new PowerPlanState();

            plans.Service.Setup(x => x.SetActivePowerPlanByGuidAsync("plan-game", true)).ReturnsAsync(false);

            var processMonitor = new FakeProcessMonitorService { RunningProcesses = { new ProcessModel { ProcessId = 10, Name = "game" } } };

            var activity = new ActivityAuditService(NullLogger<ActivityAuditService>.Instance);

            using var manager = CreatePowerPlanManager(processMonitor, plans, CreateProcessService(), activity: activity);



            await manager.StartAsync();

            await manager.EvaluateCurrentProcessesAsync();



            var entry = Assert.Single(await activity.GetEntriesAsync());

            Assert.Equal(ActivityAuditSeverity.Error, entry.Severity);

            Assert.Equal("Could not change the power plan to plan-game-name", entry.Message);

        }



        private static async Task WaitForEntriesAsync(ActivityAuditService activity, int count)

        {

            for (var attempt = 0; attempt < 200 && (await activity.GetEntriesAsync()).Count < count; attempt++)

            {

                await Task.Delay(10);

            }

        }



        private static ProcessMonitorManagerService CreatePowerPlanManager(
            FakeProcessMonitorService processMonitor,
            PowerPlanState powerPlans,
            Mock<IProcessService> processService,
            int delayMs = 0,
            ProcessPowerPlanAssociation? additionalAssociation = null,
            string defaultPlanGuid = "balanced",
            IActivityAuditService? activity = null)
        {
            var configuration = new ProcessMonitorConfiguration
            {
                DefaultPowerPlanGuid = defaultPlanGuid,
                DefaultPowerPlanName = "Balanced",
                PowerPlanChangeDelayMs = delayMs,
                Associations = { new ProcessPowerPlanAssociation("game", "plan-game", "Game") },
            };
            if (additionalAssociation != null)
            {
                configuration.Associations.Add(additionalAssociation);
            }

            processService.Setup(x => x.RefreshProcessInfo(It.IsAny<ProcessModel>())).Returns(Task.CompletedTask);
            return CreateService(
                processMonitor, CreateAssociationService(configuration), powerPlans.Service,
                CreateNotificationService(), processService, CreateCoreMaskService(), CreateAffinityApplyService(), activity: activity);
        }

        private static ProcessMonitorManagerService CreateService(
            FakeProcessMonitorService processMonitorService,
            Mock<IProcessPowerPlanAssociationService> associationService,
            Mock<IPowerPlanService> powerPlanService,
            Mock<INotificationService> notificationService,
            Mock<IProcessService> processService,
            Mock<ICoreMaskService> coreMaskService,
            Mock<IAffinityApplyService> affinityApplyService,
            Mock<IPersistentRuleAutoApplyService>? autoApplyService = null,
            ILogger<ProcessMonitorManagerService>? logger = null,
            Mock<IEnhancedLoggingService>? enhancedLogger = null,
            ApplicationSettingsModel? settings = null,
            IPowerModeService? powerModeService = null,
            IActivityAuditService? activity = null)
        {
            var resolvedEnhancedLogger = enhancedLogger ?? CreateEnhancedLogger();

            var persistedSettings = settings ?? new ApplicationSettingsModel();
            var settingsService = new Mock<IApplicationSettingsService>(MockBehavior.Loose);
            settingsService.SetupGet(x => x.Settings).Returns(() => persistedSettings);
            settingsService
                .Setup(x => x.EditSettingsAsync(It.IsAny<Action<ApplicationSettingsModel>>()))
                .Callback<Action<ApplicationSettingsModel>>(edit => edit(persistedSettings))
                .Returns(Task.CompletedTask);

            return new ProcessMonitorManagerService(
                processMonitorService,
                associationService.Object,
                powerPlanService.Object,
                notificationService.Object,
                settingsService.Object,
                processService.Object,
                coreMaskService.Object,
                affinityApplyService.Object,
                (autoApplyService ?? CreateAutoApplyService()).Object,
                new PowerPlanTransitionGate(TimeSpan.FromSeconds(2), () => DateTimeOffset.UtcNow),
                logger ?? NullLogger<ProcessMonitorManagerService>.Instance,
                resolvedEnhancedLogger.Object,
                powerModeService: powerModeService,
                activityAuditService: activity);
        }

        private static Mock<IEnhancedLoggingService> CreateEnhancedLogger()
        {
            var enhancedLogger = new Mock<IEnhancedLoggingService>(MockBehavior.Loose);
            enhancedLogger
                .Setup(x => x.LogSystemEventAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Microsoft.Extensions.Logging.LogLevel>()))
                .Returns(Task.CompletedTask);
            enhancedLogger
                .Setup(x => x.LogProcessMonitoringEventAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string>()))
                .Returns(Task.CompletedTask);
            enhancedLogger
                .Setup(x => x.LogErrorAsync(It.IsAny<Exception>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>?>()))
                .Returns(Task.CompletedTask);
            return enhancedLogger;
        }

        private static Mock<IProcessPowerPlanAssociationService> CreateAssociationService(ProcessMonitorConfiguration configuration)
        {
            var associationService = new Mock<IProcessPowerPlanAssociationService>(MockBehavior.Strict);
            associationService.SetupGet(x => x.Configuration).Returns(configuration);
            associationService.Setup(x => x.LoadConfigurationAsync()).ReturnsAsync(true);
            return associationService;
        }

        private static Mock<IPowerPlanService> CreatePowerPlanService()
        {
            var powerPlanService = new Mock<IPowerPlanService>(MockBehavior.Strict);
            powerPlanService.Setup(x => x.GetActivePowerPlan()).ReturnsAsync(new PowerPlanModel { Guid = "balanced", Name = "Balanced" });
            powerPlanService.Setup(x => x.SetActivePowerPlanByGuidAsync(It.IsAny<string>(), It.IsAny<bool>())).ReturnsAsync(true);
            powerPlanService.Setup(x => x.GetPowerPlanByGuidAsync(It.IsAny<string>()))
                .ReturnsAsync((string guid) => new PowerPlanModel { Guid = guid, Name = $"{guid}-name" });
            return powerPlanService;
        }

        private static Mock<INotificationService> CreateNotificationService()
        {
            var notificationService = new Mock<INotificationService>(MockBehavior.Strict);
            notificationService.SetupGet(x => x.NotificationHistory).Returns(Array.Empty<NotificationModel>());
            notificationService.Setup(x => x.ShowPowerPlanChangeNotificationAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                .Returns(Task.CompletedTask);
            notificationService.Setup(x => x.ShowErrorNotificationAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Exception?>(), It.IsAny<bool>()))
                .Returns(Task.CompletedTask);
            notificationService.Setup(x => x.ShowNotificationAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<NotificationType>()))
                .Returns(Task.CompletedTask);
            notificationService.Setup(x => x.ShowPersistentRuleNotificationAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string?>()))
                .Returns(Task.CompletedTask);
            return notificationService;
        }

        private static Mock<IProcessService> CreateProcessService()
        {
            var processService = new Mock<IProcessService>(MockBehavior.Strict);
            processService.Setup(x => x.UntrackProcess(It.IsAny<int>()));
            processService.Setup(x => x.IsProcessStillRunning(It.IsAny<ProcessModel>())).ReturnsAsync(true);
            return processService;
        }

        private static Mock<ICoreMaskService> CreateCoreMaskService()
        {
            var coreMaskService = new Mock<ICoreMaskService>(MockBehavior.Strict);
            coreMaskService.SetupGet(x => x.AvailableMasks).Returns(new ObservableCollection<CoreMask>());
            coreMaskService.Setup(x => x.UnregisterMaskApplication(It.IsAny<int>()));
            return coreMaskService;
        }

        private static Mock<IAffinityApplyService> CreateAffinityApplyService()
        {
            var affinityApplyService = new Mock<IAffinityApplyService>(MockBehavior.Strict);
            affinityApplyService
                .Setup(x => x.ApplyAsync(It.IsAny<ProcessModel>(), It.IsAny<long>()))
                .ReturnsAsync((ProcessModel process, long affinity) =>
                    AffinityApplyResult.Succeeded(affinity, affinity));
            return affinityApplyService;
        }

        private static Mock<IPersistentRuleAutoApplyService> CreateAutoApplyService()
        {
            var autoApplyService = new Mock<IPersistentRuleAutoApplyService>(MockBehavior.Strict);
            autoApplyService
                .Setup(x => x.ApplyForDiscoveredProcessesAsync(
                    It.IsAny<IEnumerable<ProcessModel>>(),
                    It.IsAny<Func<ProcessModel, PersistentRuleApplyOptions>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Array.Empty<PersistentRuleAutoApplyResult>());
            autoApplyService
                .Setup(x => x.ApplyForProcessStartAsync(
                    It.IsAny<ProcessModel>(),
                    It.IsAny<Func<ProcessModel, PersistentRuleApplyOptions>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Array.Empty<PersistentRuleAutoApplyResult>());
            autoApplyService.Setup(x => x.MarkProcessExited(It.IsAny<int>()));
            return autoApplyService;
        }

        private sealed class PowerPlanState
        {
            public PowerPlanState()
            {
                this.Service = CreatePowerPlanService();
                this.Service.Setup(x => x.GetActivePowerPlan()).ReturnsAsync(() => this.Current);
                this.Service.Setup(x => x.SetActivePowerPlanByGuidAsync(It.IsAny<string>(), true))
                    .ReturnsAsync((string guid, bool _) => this.SetActive(guid));
            }

            public Mock<IPowerPlanService> Service { get; }

            public string Active { get; private set; } = "balanced";

            public PowerPlanModel Current => new() { Guid = this.Active, Name = this.Active };

            public TaskCompletionSource GameApplied { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public TaskCompletionSource DefaultRestored { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public bool SetActive(string guid)
            {
                this.Active = guid;
                if (guid == "plan-game")
                {
                    this.GameApplied.TrySetResult();
                }

                if (guid == "balanced")
                {
                    this.DefaultRestored.TrySetResult();
                }

                return true;
            }
        }

        private sealed class FakeProcessMonitorService : IProcessMonitorService
        {
            public event EventHandler<ProcessEventArgs>? ProcessStarted;

            public event EventHandler<ProcessEventArgs>? ProcessStopped;

            public event EventHandler<MonitoringStatusEventArgs>? MonitoringStatusChanged;

            public void RaiseSnapshotRefreshed() => this.MonitoringStatusChanged?.Invoke(
                this,
                new MonitoringStatusEventArgs(true, true, false, snapshotRefreshed: true));

            public List<ProcessModel> RunningProcesses { get; } = new();

            public int StartCalls { get; private set; }

            public int StopCalls { get; private set; }

            public int DisposeCalls { get; private set; }

            public bool IsMonitoring { get; private set; }

            public bool IsWmiAvailable => false;

            public bool IsFallbackPollingActive => false;

            public Func<Task>? StopMonitoringAsyncImpl { get; init; }

            public Task StartMonitoringAsync()
            {
                this.StartCalls++;
                this.IsMonitoring = true;
                return Task.CompletedTask;
            }

            public Task StopMonitoringAsync()
            {
                this.StopCalls++;
                this.IsMonitoring = false;
                return this.StopMonitoringAsyncImpl?.Invoke() ?? Task.CompletedTask;
            }

            public Task<IEnumerable<ProcessModel>> GetRunningProcessesAsync() =>
                Task.FromResult<IEnumerable<ProcessModel>>(this.RunningProcesses.ToList());

            public Task<bool> IsProcessRunningAsync(string executableName) =>
                Task.FromResult(this.RunningProcesses.Any(x => string.Equals(x.Name, executableName, StringComparison.OrdinalIgnoreCase)));

            public void UpdateSettings()
            {
            }

            public void RaiseProcessStarted(ProcessModel process) =>
                this.ProcessStarted?.Invoke(this, new ProcessEventArgs(process));

            public void RaiseProcessStopped(ProcessModel process) =>
                this.ProcessStopped?.Invoke(this, new ProcessEventArgs(process));

            public void Dispose()
            {
                this.DisposeCalls++;
            }
        }

        private sealed class BlockingSynchronizationContext : SynchronizationContext
        {
            public override void Post(SendOrPostCallback d, object? state)
            {
                // Intentionally do not pump posted work to emulate a blocked UI thread.
            }
        }

        private sealed class CapturingLogger<T> : ILogger<T>
        {
            public List<string> WarningMessages { get; } = new();

            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull =>
                NullScope.Instance;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (logLevel == LogLevel.Warning)
                {
                    this.WarningMessages.Add(formatter(state, exception));
                }
            }

            private sealed class NullScope : IDisposable
            {
                public static readonly NullScope Instance = new();

                public void Dispose()
                {
                }
            }
        }
    }
}
