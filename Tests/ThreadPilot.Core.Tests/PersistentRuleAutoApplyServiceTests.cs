/*
 * ThreadPilot - persistent rule auto-apply coordinator tests.
 */
namespace ThreadPilot.Core.Tests
{
    using System.Diagnostics;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class PersistentRuleAutoApplyServiceTests
    {
        [Fact]
        public async Task ApplyForProcessStartAsync_WhenMatchingEnabledRuleExists_CallsRulesEngine()
        {
            var process = CreateProcess();
            var rule = CreateRule();
            var engine = CreateEngine(rule, CreateSuccess(rule, process));
            var audit = new ActivityAuditService(NullLogger<ActivityAuditService>.Instance);
            var service = CreateService([rule], engine.Object, audit: audit);

            var results = await service.ApplyForProcessStartAsync(process);

            Assert.Single(results);
            var entry = Assert.Single(await audit.GetEntriesAsync());
            Assert.Equal("Rules", entry.Category);
            Assert.Equal(ActivityAuditSeverity.Success, entry.Severity);
            Assert.Contains("Auto-applied saved rule", entry.Message);
            engine.Verify(
                x => x.ApplyMatchingRulesAsync(
                    process,
                    It.IsAny<Predicate<PersistentProcessRule>?>(),
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Fact]
        public async Task ApplyNowAsync_SkipsTheCooldown_AndDryRunOnlyReportsMatches()
        {
            var process = CreateProcess();
            var rule = CreateRule();
            var engine = CreateEngine(rule, CreateSuccess(rule, process));
            var service = CreateService([rule], engine.Object);

            Assert.Single(await service.ApplyForProcessStartAsync(process));
            Assert.Empty(await service.ApplyForProcessStartAsync(process)); // cooldown

            var dry = Assert.Single(await service.ApplyNowAsync([process], null, dryRun: true));
            Assert.Equal(rule.Id, dry.RuleId);
            Assert.Single(await service.ApplyNowAsync([process], rule.Id, dryRun: false));
            Assert.Empty(await service.ApplyNowAsync([process], "other-rule", dryRun: false));
            engine.Verify(
                x => x.ApplyMatchingRulesAsync(process, It.IsAny<Predicate<PersistentProcessRule>?>(), It.IsAny<CancellationToken>()),
                Times.Exactly(2));
        }

        [Fact]
        public async Task ApplyForProcessStartAsync_WithVerifiedPriority_LogsVerifiedSuccessAndSchedulesDelayedVerification()
        {
            var process = CreateProcess();
            var rule = CreateRule();
            var verified = CreateSuccess(rule, process) with
            {
                PriorityApplied = true,
                RequestedPriority = ProcessPriorityClass.High,
                ObservedPriority = ProcessPriorityClass.High,
                PriorityVerified = true,
                PriorityVerificationPhase = "immediate",
            };
            var engine = CreateEngine(rule, verified);
            var audit = new ActivityAuditService(NullLogger<ActivityAuditService>.Instance);
            var verifier = new Mock<IPersistentRulePriorityVerificationService>(MockBehavior.Strict);
            verifier.Setup(x => x.ScheduleDelayedVerification(
                It.Is<PersistentRuleAutoApplyResult>(r => r.PriorityVerified),
                process,
                "ProcessStarted"));
            var service = CreateService([rule], engine.Object, audit: audit, priorityVerifier: verifier.Object);

            await service.ApplyForProcessStartAsync(process);

            var entry = Assert.Single(await audit.GetEntriesAsync());
            Assert.Contains("priority verified", entry.Message, StringComparison.OrdinalIgnoreCase);
            verifier.VerifyAll();
        }

        [Fact]
        public async Task ApplyForProcessStartAsync_WithPriorityNotObserved_DoesNotLogAutoAppliedSuccess()
        {
            var process = CreateProcess();
            var rule = CreateRule();
            var notObserved = CreateSuccess(rule, process) with
            {
                Success = false,
                PriorityApplied = true,
                RequestedPriority = ProcessPriorityClass.High,
                ObservedPriority = ProcessPriorityClass.Normal,
                UserMessage = "ThreadPilot requested the saved priority, but the process reported a different priority.",
            };
            var audit = new ActivityAuditService(NullLogger<ActivityAuditService>.Instance);
            var service = CreateService([rule], CreateEngine(rule, notObserved).Object, audit: audit);

            await service.ApplyForProcessStartAsync(process);

            var entry = Assert.Single(await audit.GetEntriesAsync());
            Assert.DoesNotContain("Auto-applied saved rule", entry.Message);
            Assert.Contains("observed Normal instead of High", entry.Message);
            Assert.Equal(ActivityAuditSeverity.Warning, entry.Severity);
        }

        [Fact]
        public async Task ApplyForProcessStartAsync_WhenRuleIsDisabled_DoesNotCallRulesEngine()
        {
            var process = CreateProcess();
            var rule = CreateRule() with { IsEnabled = false };
            var engine = CreateEngine(rule, CreateSuccess(rule, process));
            var service = CreateService([rule], engine.Object);

            var results = await service.ApplyForProcessStartAsync(process);

            Assert.Empty(results);
            engine.Verify(
                x => x.ApplyMatchingRulesAsync(
                    It.IsAny<ProcessModel>(),
                    It.IsAny<Predicate<PersistentProcessRule>?>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Fact]
        public async Task ApplyForProcessStartAsync_WhenNoRuleMatches_DoesNotCallRulesEngine()
        {
            var process = CreateProcess("editor.exe");
            var rule = CreateRule(processName: "game.exe");
            var engine = CreateEngine(rule, CreateSuccess(rule, process));
            var service = CreateService([rule], engine.Object);

            var results = await service.ApplyForProcessStartAsync(process);

            Assert.Empty(results);
            engine.Verify(
                x => x.ApplyMatchingRulesAsync(
                    It.IsAny<ProcessModel>(),
                    It.IsAny<Predicate<PersistentProcessRule>?>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Fact]
        public async Task ApplyForProcessStartAsync_WhenNameCannotMatch_DoesNotEnrichProcess()
        {
            var process = CreateProcess("editor.exe");
            process.ExecutablePath = string.Empty;
            var rule = CreateRule(processName: "game.exe") with { ExecutablePath = @"C:\Games\Game.exe" };
            var engine = CreateEngine(rule, CreateSuccess(rule, process));
            var processService = new Mock<IProcessService>(MockBehavior.Strict);
            var service = CreateService([rule], engine.Object, processService: processService.Object);

            var results = await service.ApplyForProcessStartAsync(process);

            Assert.Empty(results);
            processService.Verify(
                service => service.RefreshProcessInfo(It.IsAny<ProcessModel>()),
                Times.Never);
        }

        [Fact]
        public async Task ApplyForProcessStartAsync_WhenPathRuleNameMatches_EnrichesBeforeMatching()
        {
            var process = CreateProcess();
            process.ExecutablePath = string.Empty;
            var rule = CreateRule() with { ExecutablePath = @"C:\Games\Game.exe" };
            var engine = CreateEngine(rule, CreateSuccess(rule, process));
            var processService = new Mock<IProcessService>(MockBehavior.Strict);
            processService
                .Setup(service => service.RefreshProcessInfo(process))
                .Callback(() => process.ExecutablePath = @"C:\Games\Game.exe")
                .Returns(Task.CompletedTask);
            var service = CreateService([rule], engine.Object, processService: processService.Object);

            var results = await service.ApplyForProcessStartAsync(process);

            Assert.Single(results);
            processService.Verify(service => service.RefreshProcessInfo(process), Times.Once);
            engine.Verify(
                service => service.ApplyMatchingRulesAsync(
                    process,
                    It.IsAny<Predicate<PersistentProcessRule>?>(),
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Fact]
        public async Task ApplyForProcessStartAsync_DoesNotReapplySameRuleDuringCooldown()
        {
            var now = DateTimeOffset.UtcNow;
            var process = CreateProcess();
            var rule = CreateRule();
            var engine = CreateEngine(rule, CreateSuccess(rule, process));
            var audit = new ActivityAuditService(NullLogger<ActivityAuditService>.Instance);
            var service = CreateService([rule], engine.Object, nowProvider: () => now, audit: audit);

            await service.ApplyForProcessStartAsync(process);
            await service.ApplyForProcessStartAsync(process);

            Assert.Single(await audit.GetEntriesAsync());
            engine.Verify(
                x => x.ApplyMatchingRulesAsync(
                    process,
                    It.IsAny<Predicate<PersistentProcessRule>?>(),
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Fact]
        public async Task ApplyForProcessStartAsync_AfterCooldown_RetriesRule()
        {
            var now = DateTimeOffset.UtcNow;
            var process = CreateProcess();
            var rule = CreateRule();
            var engine = CreateEngine(rule, CreateSuccess(rule, process));
            var service = CreateService([rule], engine.Object, nowProvider: () => now);

            await service.ApplyForProcessStartAsync(process);
            now = now.AddSeconds(31);
            await service.ApplyForProcessStartAsync(process);

            engine.Verify(
                x => x.ApplyMatchingRulesAsync(
                    process,
                    It.IsAny<Predicate<PersistentProcessRule>?>(),
                    It.IsAny<CancellationToken>()),
                Times.Exactly(2));
        }

        [Fact]
        public async Task ApplyForProcessStartAsync_AfterProcessExit_DoesNotSuppressReusedPid()
        {
            var process = CreateProcess();
            var rule = CreateRule();
            var engine = CreateEngine(rule, CreateSuccess(rule, process));
            var service = CreateService([rule], engine.Object);

            await service.ApplyForProcessStartAsync(process);
            service.MarkProcessExited(process.ProcessId);
            await service.ApplyForProcessStartAsync(process);

            engine.Verify(
                x => x.ApplyMatchingRulesAsync(
                    process,
                    It.IsAny<Predicate<PersistentProcessRule>?>(),
                    It.IsAny<CancellationToken>()),
                Times.Exactly(2));
        }

        [Fact]
        public async Task ApplyForProcessStartAsync_WithAccessDeniedFailure_ReturnsFailureWithoutThrowing()
        {
            var process = CreateProcess();
            var rule = CreateRule();
            var failure = CreateFailure(rule, process, ProcessOperationUserMessages.AccessDenied, isAccessDenied: true);
            var engine = CreateEngine(rule, failure);
            var audit = new ActivityAuditService(NullLogger<ActivityAuditService>.Instance);
            var service = CreateService([rule], engine.Object, audit: audit);

            var result = Assert.Single(await service.ApplyForProcessStartAsync(process));

            Assert.False(result.Success);
            Assert.True(result.IsAccessDenied);
            Assert.Equal(ProcessOperationUserMessages.AccessDenied, result.UserMessage);
            var entry = Assert.Single(await audit.GetEntriesAsync());
            Assert.Equal("Rules", entry.Category);
            Assert.Equal(ActivityAuditSeverity.Warning, entry.Severity);
            Assert.Contains("Failed to auto-apply saved rule", entry.Message);
        }

        [Fact]
        public async Task ApplyForProcessStartAsync_WithProcessExitedFailure_ReturnsFailureWithoutThrowing()
        {
            var process = CreateProcess();
            var rule = CreateRule();
            var failure = CreateFailure(rule, process, ProcessOperationUserMessages.ProcessExited, isProcessExited: true);
            var engine = CreateEngine(rule, failure);
            var service = CreateService([rule], engine.Object);

            var result = Assert.Single(await service.ApplyForProcessStartAsync(process));

            Assert.False(result.Success);
            Assert.True(result.IsProcessExited);
            Assert.Equal(ProcessOperationUserMessages.ProcessExited, result.UserMessage);
        }

        [Fact]
        public async Task ApplyForProcessStartAsync_WithProtectedProcessFailure_ReturnsSafeFailureWithoutThrowing()
        {
            var process = CreateProcess();
            var rule = CreateRule();
            var failure = CreateFailure(
                rule,
                process,
                ProcessOperationUserMessages.AntiCheatProtectedLikely,
                isAccessDenied: true,
                isAntiCheatLikely: true);
            var engine = CreateEngine(rule, failure);
            var service = CreateService([rule], engine.Object);

            var result = Assert.Single(await service.ApplyForProcessStartAsync(process));

            Assert.False(result.Success);
            Assert.True(result.IsAntiCheatLikely);
            Assert.DoesNotContain("bypass", result.UserMessage, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task ApplyForProcessStartAsync_WhenRulesEngineCancels_PropagatesCancellation()
        {
            var process = CreateProcess();
            var rule = CreateRule();
            var engine = CreateEngineThatCancels();
            var service = CreateService([rule], engine.Object);

            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                service.ApplyForProcessStartAsync(process));
        }

        [Fact]
        public async Task ApplyForProcessStartAsync_FeatureFlagDisabled_DoesNotCallRulesEngine()
        {
            var process = CreateProcess();
            var rule = CreateRule();
            var engine = CreateEngine(rule, CreateSuccess(rule, process));
            var service = CreateService(
                [rule],
                engine.Object,
                settings: new ApplicationSettingsModel { ApplyPersistentRulesOnProcessStart = false });

            var results = await service.ApplyForProcessStartAsync(process);

            Assert.Empty(results);
            engine.Verify(
                x => x.ApplyMatchingRulesAsync(
                    It.IsAny<ProcessModel>(),
                    It.IsAny<Predicate<PersistentProcessRule>?>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Theory]
        [InlineData(0, "game.exe")]
        [InlineData(42, "")]
        [InlineData(42, "   ")]
        public async Task ApplyForProcessStartAsync_WithInvalidProcess_DoesNotCallRulesEngine(int processId, string processName)
        {
            var process = CreateProcess(processName);
            process.ProcessId = processId;
            var rule = CreateRule();
            var engine = CreateEngine(rule, CreateSuccess(rule, process));
            var service = CreateService([rule], engine.Object);

            var results = await service.ApplyForProcessStartAsync(process);

            Assert.Empty(results);
            engine.Verify(
                x => x.ApplyMatchingRulesAsync(
                    It.IsAny<ProcessModel>(),
                    It.IsAny<Predicate<PersistentProcessRule>?>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Fact]
        public async Task ApplyForDiscoveredProcessesAsync_FeatureFlagDisabled_DoesNotCallRulesEngine()
        {
            var process = CreateProcess();
            var rule = CreateRule();
            var engine = CreateEngine(rule, CreateSuccess(rule, process));
            var service = CreateService(
                [rule],
                engine.Object,
                settings: new ApplicationSettingsModel { ApplyPersistentRulesOnProcessStart = false });

            var results = await service.ApplyForDiscoveredProcessesAsync([process]);

            Assert.Empty(results);
            engine.Verify(
                x => x.ApplyMatchingRulesAsync(
                    It.IsAny<ProcessModel>(),
                    It.IsAny<Predicate<PersistentProcessRule>?>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Fact]
        public async Task ApplyForDiscoveredProcessesAsync_GroupsDuplicateProcessesByProcessId()
        {
            var process = CreateProcess();
            var duplicate = CreateProcess("game.exe");
            duplicate.ExecutablePath = @"C:\Games\GameCopy.exe";
            var rule = CreateRule();
            var engine = CreateEngine(rule, CreateSuccess(rule, process));
            var service = CreateService([rule], engine.Object);

            await service.ApplyForDiscoveredProcessesAsync([process, duplicate]);

            engine.Verify(
                x => x.ApplyMatchingRulesAsync(
                    It.IsAny<ProcessModel>(),
                    It.IsAny<Predicate<PersistentProcessRule>?>(),
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Fact]
        public async Task ApplyForDiscoveredProcessesAsync_ClearsCooldownForProcessesNoLongerPresent()
        {
            var process = CreateProcess();
            var rule = CreateRule();
            var engine = CreateEngine(rule, CreateSuccess(rule, process));
            var service = CreateService([rule], engine.Object);

            await service.ApplyForDiscoveredProcessesAsync([process]);
            await service.ApplyForDiscoveredProcessesAsync([]);
            await service.ApplyForDiscoveredProcessesAsync([process]);

            engine.Verify(
                x => x.ApplyMatchingRulesAsync(
                    process,
                    It.IsAny<Predicate<PersistentProcessRule>?>(),
                    It.IsAny<CancellationToken>()),
                Times.Exactly(2));
        }

        [Fact]
        public async Task ApplyForProcessStartAsync_WhenRuleUpdatedDuringCooldown_AllowsReapply()
        {
            var process = CreateProcess();
            var rule = CreateRule();
            var rules = new List<PersistentProcessRule> { rule };
            var engine = CreateEngine(rule, CreateSuccess(rule, process));
            var service = CreateService(rules, engine.Object);

            await service.ApplyForProcessStartAsync(process);
            rules[0] = rule with { UpdatedAt = rule.UpdatedAt.AddSeconds(1) };
            await service.ApplyForProcessStartAsync(process);

            engine.Verify(
                x => x.ApplyMatchingRulesAsync(
                    process,
                    It.IsAny<Predicate<PersistentProcessRule>?>(),
                    It.IsAny<CancellationToken>()),
                Times.Exactly(2));
        }

        [Fact]
        public async Task ApplyForProcessStartAsync_WhenRulesEngineThrows_ReturnsControlledFailure()
        {
            var process = CreateProcess();
            var rule = CreateRule();
            var engine = CreateEngineThatThrows(new InvalidOperationException("native apply failed"));
            var service = CreateService([rule], engine.Object);

            var result = Assert.Single(await service.ApplyForProcessStartAsync(process));

            Assert.False(result.Success);
            Assert.Equal(rule.Id, result.RuleId);
            Assert.Equal(process.ProcessId, result.ProcessId);
            Assert.Equal("ThreadPilot could not apply the saved rule.", result.UserMessage);
            Assert.Equal("native apply failed", result.TechnicalMessage);
        }

        [Fact]
        public async Task MarkProcessExited_RemovesOnlyMatchingProcessAttempts()
        {
            var process = CreateProcess();
            var otherProcess = CreateProcess("game.exe");
            otherProcess.ProcessId = 84;
            var rule = CreateRule();
            var engine = CreateEngine(rule, CreateSuccess(rule, process));
            var service = CreateService([rule], engine.Object);

            await service.ApplyForProcessStartAsync(process);
            await service.ApplyForProcessStartAsync(otherProcess);
            service.MarkProcessExited(process.ProcessId);
            await service.ApplyForProcessStartAsync(process);
            await service.ApplyForProcessStartAsync(otherProcess);

            engine.Verify(
                x => x.ApplyMatchingRulesAsync(
                    process,
                    It.IsAny<Predicate<PersistentProcessRule>?>(),
                    It.IsAny<CancellationToken>()),
                Times.Exactly(2));
            engine.Verify(
                x => x.ApplyMatchingRulesAsync(
                    otherProcess,
                    It.IsAny<Predicate<PersistentProcessRule>?>(),
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Fact]
        public async Task ApplyForProcessStartAsync_WhenPathBecomesAvailable_RetriesWithoutAnotherEvent()
        {
            var process = CreateProcess();
            process.ProcessId = Environment.ProcessId;
            process.ExecutablePath = string.Empty;
            var rule = CreateRule() with { ExecutablePath = @"C:\Games\Game.exe" };
            var engine = CreateEngine(rule, CreateSuccess(rule, process));
            var processes = new Mock<IProcessService>(MockBehavior.Strict);
            int refreshes = 0;
            processes.Setup(x => x.RefreshProcessInfo(process)).Returns(() =>
            {
                if (Interlocked.Increment(ref refreshes) == 1)
                {
                    throw new InvalidOperationException("Metadata not ready");
                }

                process.ExecutablePath = rule.ExecutablePath!;
                return Task.CompletedTask;
            });
            var diagnostics = new Mock<IEnhancedLoggingService>();
            var service = CreateService([rule], engine.Object, processService: processes.Object, enhancedLogger: diagnostics.Object);

            var results = await service.ApplyForProcessStartAsync(process);

            Assert.Single(results);
            Assert.Equal(2, refreshes);
            diagnostics.Verify(
                x => x.LogProcessMonitoringEventAsync(
                    "PersistentRulePathRetry", process.Name, process.ProcessId,
                    It.Is<string>(message => message.Contains("completed: 1 succeeded, 0 failed"))), Times.Once);
            await service.ApplyForProcessStartAsync(process);
            engine.Verify(
                x => x.ApplyMatchingRulesAsync(
                    process,
                    It.IsAny<Predicate<PersistentProcessRule>?>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Theory]
        [InlineData("cancel")]
        [InlineData("exit")]
        [InlineData("missing")]
        public async Task PathRetry_WhenLifetimeEnds_DoesNotRefreshOrApply(string reason)
        {
            var process = CreateProcess();
            process.ProcessId = Environment.ProcessId;
            process.ExecutablePath = string.Empty;
            var rule = CreateRule() with { ExecutablePath = @"C:\Games\Game.exe" };
            var engine = CreateEngine(rule, CreateSuccess(rule, process));
            var processes = new Mock<IProcessService>(MockBehavior.Strict);
            processes.Setup(x => x.RefreshProcessInfo(process)).Returns(Task.CompletedTask);
            var scheduled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var diagnostics = new Mock<IEnhancedLoggingService>();
            diagnostics.Setup(x => x.LogProcessMonitoringEventAsync(
                "PersistentRulePathRetry", process.Name, process.ProcessId, It.IsAny<string>()))
                .Callback<string, string, int, string>((_, _, _, message) =>
                {
                    if (message.Contains("scheduled", StringComparison.Ordinal))
                    {
                        scheduled.TrySetResult();
                    }
                }).Returns(Task.CompletedTask);
            using var lifetime = new CancellationTokenSource();
            var service = CreateService([rule], engine.Object, processService: processes.Object, enhancedLogger: diagnostics.Object);
            var pending = service.ApplyForProcessStartAsync(process, cancellationToken: lifetime.Token);
            await scheduled.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // A duplicate discovery must not start another retry loop.
            Assert.Empty(await service.ApplyForProcessStartAsync(process));
            if (reason == "cancel")
            {
                lifetime.Cancel();
            }
            else if (reason == "exit")
            {
                service.MarkProcessExited(process.ProcessId);
            }
            else
            {
                await service.ApplyForDiscoveredProcessesAsync([]);
            }

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            processes.Verify(x => x.RefreshProcessInfo(process), Times.Once);
            engine.Verify(
                x => x.ApplyMatchingRulesAsync(
                    It.IsAny<ProcessModel>(), It.IsAny<Predicate<PersistentProcessRule>?>(),
                    It.IsAny<CancellationToken>()), Times.Never);
            diagnostics.Verify(
                x => x.LogProcessMonitoringEventAsync(
                    "PersistentRulePathRetry", process.Name, process.ProcessId,
                    It.Is<string>(message => message.Contains("cancelled"))), Times.Once);

            // A later process with the same PID can be evaluated normally.
            process.ExecutablePath = rule.ExecutablePath!;
            Assert.Single(await service.ApplyForProcessStartAsync(process));
        }

        [Theory]
        [InlineData(false, false, 4)]
        [InlineData(true, false, 1)]
        [InlineData(false, true, 2)]
        public async Task PathRetry_IsBoundedAndUsesCurrentRules(bool removeRule, bool wrongPath, int expectedRefreshes)
        {
            var process = CreateProcess();
            process.ProcessId = Environment.ProcessId;
            process.ExecutablePath = string.Empty;
            var rule = CreateRule() with { ExecutablePath = @"C:\Games\Game.exe" };
            var rules = new List<PersistentProcessRule> { rule };
            var engine = CreateEngine(rule, CreateSuccess(rule, process));
            var processes = new Mock<IProcessService>(MockBehavior.Strict);
            int refreshes = 0;
            processes.Setup(x => x.RefreshProcessInfo(process)).Returns(() =>
            {
                if (++refreshes == 1 && removeRule)
                {
                    rules.Clear();
                }

                if (refreshes > 1 && wrongPath)
                {
                    process.ExecutablePath = @"C:\Other\Game.exe";
                }

                return Task.CompletedTask;
            });
            var service = CreateService(rules, engine.Object, processService: processes.Object);

            Assert.Empty(await service.ApplyForProcessStartAsync(process));
            Assert.Equal(expectedRefreshes, refreshes);
            await Task.Delay(300);
            Assert.Equal(expectedRefreshes, refreshes);
            engine.Verify(
                x => x.ApplyMatchingRulesAsync(
                    It.IsAny<ProcessModel>(), It.IsAny<Predicate<PersistentProcessRule>?>(),
                    It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task PathRetry_WhenOriginalProcessExitsWithoutEvent_DoesNotApply()
        {
            using var child = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c ping -n 60 127.0.0.1 >nul")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            })!;
            try
            {
                var process = CreateProcess();
                process.ProcessId = child.Id;
                process.ExecutablePath = string.Empty;
                var rule = CreateRule() with { ExecutablePath = @"C:\Games\Game.exe" };
                var engine = CreateEngine(rule, CreateSuccess(rule, process));
                var processes = new Mock<IProcessService>(MockBehavior.Strict);
                processes.Setup(x => x.RefreshProcessInfo(process)).Returns(Task.CompletedTask);
                var scheduled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var diagnostics = new Mock<IEnhancedLoggingService>();
                diagnostics.Setup(x => x.LogProcessMonitoringEventAsync(
                    "PersistentRulePathRetry", process.Name, process.ProcessId, It.IsAny<string>()))
                    .Callback(() => scheduled.TrySetResult()).Returns(Task.CompletedTask);
                var service = CreateService([rule], engine.Object, processService: processes.Object, enhancedLogger: diagnostics.Object);
                var pending = service.ApplyForProcessStartAsync(process);
                await scheduled.Task.WaitAsync(TimeSpan.FromSeconds(5));

                child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync();

                Assert.Empty(await pending);
                processes.Verify(x => x.RefreshProcessInfo(process), Times.Once);
                engine.Verify(
                    x => x.ApplyMatchingRulesAsync(
                        It.IsAny<ProcessModel>(), It.IsAny<Predicate<PersistentProcessRule>?>(),
                        It.IsAny<CancellationToken>()), Times.Never);
            }
            finally
            {
                if (!child.HasExited)
                {
                    child.Kill(entireProcessTree: true);
                    await child.WaitForExitAsync();
                }
            }
        }

        [Fact]
        public async Task GetLastResult_KeepsWhatWasApplied_ButNotDryRunsOrEarlierVersionsOfTheRule()
        {
            var process = CreateProcess();
            var rule = CreateRule();
            var service = CreateService([rule], CreateEngine(rule, CreateSuccess(rule, process)).Object);
            var changes = 0;
            service.LastResultChanged += (_, _) => changes++;

            await service.ApplyNowAsync([process], rule.Id, dryRun: true);
            Assert.Null(service.GetLastResult(rule));

            await service.ApplyForProcessStartAsync(process);

            Assert.Equal(1, changes);
            Assert.True(service.GetLastResult(rule)!.Result.Success);
            Assert.NotNull(service.GetLastResult(rule with { IsEnabled = false, UpdatedAt = DateTime.UtcNow.AddMinutes(1) }));
            Assert.Null(service.GetLastResult(rule with { LegacyAffinityMask = 1, UpdatedAt = DateTime.UtcNow.AddMinutes(1) }));
        }

        [Fact]
        public async Task GetLastResult_RecordsFailuresFromTheEngineAndFromItsExceptions_ButNotExitedProcesses()
        {
            var process = CreateProcess();
            var rule = CreateRule();

            var denied = CreateService([rule], CreateEngine(rule, CreateFailure(rule, process, "denied", isAccessDenied: true)).Object);
            await denied.ApplyForProcessStartAsync(process);
            Assert.True(denied.GetLastResult(rule)!.Result.IsAccessDenied);

            var thrown = CreateService([rule], CreateEngineThatThrows(new InvalidOperationException("boom")).Object);
            await thrown.ApplyForProcessStartAsync(process);
            Assert.False(thrown.GetLastResult(rule)!.Result.Success);

            var exited = CreateService([rule], CreateEngine(rule, CreateFailure(rule, process, "gone", isProcessExited: true)).Object);
            await exited.ApplyForProcessStartAsync(process);
            Assert.Null(exited.GetLastResult(rule));

            var exitedThrow = CreateService([rule], CreateEngineThatThrows(new ArgumentException("Process with an Id of 42 is not running.")).Object);
            await exitedThrow.ApplyForProcessStartAsync(process);
            var classifiedAsExit = AffinityApplyExceptionClassifier.IsProcessExited(new ArgumentException("Process with an Id of 42 is not running."));
            Assert.Equal(classifiedAsExit, exitedThrow.GetLastResult(rule) == null);
        }

        [Fact]
        public async Task GetLastResult_FollowsTheLaterPriorityCheck()
        {
            var process = CreateProcess();
            var rule = CreateRule();
            var verifier = new Mock<IPersistentRulePriorityVerificationService>();
            var service = CreateService([rule], CreateEngine(rule, CreateSuccess(rule, process)).Object, priorityVerifier: verifier.Object);
            var applied = Assert.Single(await service.ApplyForProcessStartAsync(process));

            verifier.Raise(x => x.PriorityChecked += null, applied, false);
            Assert.False(service.GetLastResult(rule)!.Result.Success);

            verifier.Raise(x => x.PriorityChecked += null, applied, true);
            Assert.True(service.GetLastResult(rule)!.Result.Success);

            // Applied again: a check still running for the earlier application says nothing about this one.
            await service.ApplyNowAsync([process], rule.Id, dryRun: false);
            verifier.Raise(x => x.PriorityChecked += null, applied, false);
            Assert.True(service.GetLastResult(rule)!.Result.Success);
        }

        [Fact]
        public async Task GetLastResult_ShowsAFailedAffinityRestore_WhateverThePriorityCheckSays()
        {
            using var host = System.Diagnostics.Process.GetCurrentProcess();
            var started = host.StartTime.ToUniversalTime();
            var process = CreateProcess();
            process.ProcessId = host.Id;
            process.StartTimeUtc = started;
            process.ProcessorAffinity = 0xF;

            // The deadline is relative to the test host's real start time. Only the mocks see the write.
            var rule = CreateRule() with
            {
                CpuAssignmentMode = CpuAssignmentMode.AffinityMask,
                AffinityVerificationDelaySeconds = (int)(DateTime.UtcNow - started).TotalSeconds + 2,
            };
            var processes = new Mock<IProcessService>();
            processes.Setup(x => x.GetProcessByIdAsync(host.Id)).ReturnsAsync(process);
            var affinity = new Mock<IAffinityApplyService>();
            affinity.Setup(x => x.ApplyAsync(process, 3, CpuAssignmentMode.AffinityMask))
                .ReturnsAsync(AffinityApplyResult.Failed(
                    AffinityApplyErrorCodes.AccessDenied, ProcessOperationUserMessages.AccessDenied, "Access denied."));
            var affinityVerifier = new PersistentRuleAffinityVerificationService(
                new FakePersistentProcessRuleStore([rule]), new PersistentProcessRuleMatcher(),
                CreateSettingsService(new ApplicationSettingsModel { EnableAutomationMonitoring = true, ApplyPersistentRulesOnProcessStart = true }),
                processes.Object, affinity.Object, Mock.Of<ISecurityService>(), new ProcessPolicyApplyGate(), Mock.Of<IActivityAuditService>());
            var priorityVerifier = new Mock<IPersistentRulePriorityVerificationService>();
            var service = CreateService([rule], CreateEngine(rule, CreateSuccess(rule, process)).Object,
                priorityVerifier: priorityVerifier.Object, affinityVerifier: affinityVerifier);
            var failed = new TaskCompletionSource();
            service.LastResultChanged += (_, _) =>
            {
                if (service.GetLastResult(rule) is { Result.Success: false })
                {
                    failed.TrySetResult();
                }
            };

            var applied = Assert.Single(await service.ApplyForProcessStartAsync(process));
            priorityVerifier.Raise(x => x.PriorityChecked += null, applied, false);
            await failed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(SpinWait.SpinUntil(
                () => service.GetLastResult(rule)!.Result.UserMessage.Contains(ProcessOperationUserMessages.AccessDenied), TimeSpan.FromSeconds(10)));

            priorityVerifier.Raise(x => x.PriorityChecked += null, applied, true);

            var last = service.GetLastResult(rule)!.Result;
            Assert.False(last.Success);
            Assert.Contains(ProcessOperationUserMessages.AccessDenied, last.UserMessage);
        }

        private static PersistentRuleAutoApplyService CreateService(
            IReadOnlyList<PersistentProcessRule> rules,
            IPersistentRulesEngine engine,
            ApplicationSettingsModel? settings = null,
            Func<DateTimeOffset>? nowProvider = null,
            IActivityAuditService? audit = null,
            IPersistentRulePriorityVerificationService? priorityVerifier = null,
            IProcessService? processService = null,
            IEnhancedLoggingService? enhancedLogger = null,
            PersistentRuleAffinityVerificationService? affinityVerifier = null) =>
            new(
                new FakePersistentProcessRuleStore(rules),
                new PersistentProcessRuleMatcher(),
                engine,
                CreateSettingsService(settings ?? new ApplicationSettingsModel()),
                NullLogger<PersistentRuleAutoApplyService>.Instance,
                nowProvider ?? (() => DateTimeOffset.UtcNow),
                TimeSpan.FromSeconds(30),
                audit,
                priorityVerifier,
                processService,
                enhancedLogger,
                affinityVerificationService: affinityVerifier);

        private static Mock<IPersistentRulesEngine> CreateEngine(
            PersistentProcessRule rule,
            PersistentRuleApplyResult result)
        {
            var engine = new Mock<IPersistentRulesEngine>(MockBehavior.Strict);
            engine
                .Setup(x => x.ApplyMatchingRulesAsync(
                    It.IsAny<ProcessModel>(),
                    It.IsAny<Predicate<PersistentProcessRule>?>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((ProcessModel _, Predicate<PersistentProcessRule>? predicate, CancellationToken _) =>
                    predicate == null || predicate(rule)
                        ? new[] { result }
                        : Array.Empty<PersistentRuleApplyResult>());
            return engine;
        }

        private static Mock<IPersistentRulesEngine> CreateEngineThatCancels()
        {
            var engine = new Mock<IPersistentRulesEngine>(MockBehavior.Strict);
            engine
                .Setup(x => x.ApplyMatchingRulesAsync(
                    It.IsAny<ProcessModel>(),
                    It.IsAny<Predicate<PersistentProcessRule>?>(),
                    It.IsAny<CancellationToken>()))
                .ThrowsAsync(new OperationCanceledException());
            return engine;
        }

        private static Mock<IPersistentRulesEngine> CreateEngineThatThrows(Exception exception)
        {
            var engine = new Mock<IPersistentRulesEngine>(MockBehavior.Strict);
            engine
                .Setup(x => x.ApplyMatchingRulesAsync(
                    It.IsAny<ProcessModel>(),
                    It.IsAny<Predicate<PersistentProcessRule>?>(),
                    It.IsAny<CancellationToken>()))
                .ThrowsAsync(exception);
            return engine;
        }

        private static IApplicationSettingsService CreateSettingsService(ApplicationSettingsModel settings)
        {
            var settingsService = new Mock<IApplicationSettingsService>(MockBehavior.Loose);
            settingsService.SetupGet(x => x.Settings).Returns(settings);
            return settingsService.Object;
        }

        private static ProcessModel CreateProcess(string name = "game.exe") =>
            new()
            {
                ProcessId = 42,
                Name = name,
                ExecutablePath = @"C:\Games\Game.exe",
                Priority = ProcessPriorityClass.Normal,
            };

        private static PersistentProcessRule CreateRule(string id = "rule", string processName = "game.exe") =>
            new()
            {
                Id = id,
                Name = id,
                IsEnabled = true,
                ProcessName = processName,
                LegacyAffinityMask = 3,
                ApplyAffinityOnStart = true,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };

        private static PersistentRuleApplyResult CreateSuccess(PersistentProcessRule rule, ProcessModel process) =>
            new()
            {
                Success = true,
                RuleId = rule.Id,
                ProcessId = process.ProcessId,
                ProcessName = process.Name,
                AffinityApplied = true,
                UserMessage = "Persistent rule applied.",
                TechnicalMessage = "ok",
            };

        private static PersistentRuleApplyResult CreateFailure(
            PersistentProcessRule rule,
            ProcessModel process,
            string userMessage,
            bool isAccessDenied = false,
            bool isAntiCheatLikely = false,
            bool isProcessExited = false) =>
            new()
            {
                Success = false,
                RuleId = rule.Id,
                ProcessId = process.ProcessId,
                ProcessName = process.Name,
                UserMessage = userMessage,
                TechnicalMessage = userMessage,
                IsAccessDenied = isAccessDenied,
                IsAntiCheatLikely = isAntiCheatLikely,
                IsProcessExited = isProcessExited,
            };

        private sealed class FakePersistentProcessRuleStore(IReadOnlyList<PersistentProcessRule> rules)
            : IPersistentProcessRuleStore
        {
            public Task<IReadOnlyList<PersistentProcessRule>> LoadAsync() =>
                Task.FromResult(rules);

            public Task SaveAsync(IReadOnlyList<PersistentProcessRule> rules) =>
                Task.CompletedTask;
        }
    }
}
