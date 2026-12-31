/*
 * ThreadPilot - persistent rules engine tests.
 */
namespace ThreadPilot.Core.Tests
{
    using System.Diagnostics;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class PersistentRulesEngineTests
    {
        [Fact]
        public async Task ApplyMatchingRulesAsync_WithCpuLoadCondition_LeavesThePriorityToTheLoadRule()
        {
            var rule = CreateRule() with { Priority = ProcessPriorityClass.High, ApplyPriorityOnStart = false, CpuLoad = new() { AbovePercent = 50 } };
            var processService = CreateProcessService();
            var engine = CreateEngine([rule], CreateAffinityService().Object, processService.Object, CreateMemoryPriorityService().Object);

            Assert.Empty(await engine.ApplyMatchingRulesAsync(CreateProcess()));
            processService.Verify(
                s => s.SetProcessPriority(It.IsAny<ProcessModel>(), It.IsAny<ProcessPriorityClass>(), It.IsAny<ProcessPriorityWriteSource>()),
                Times.Never);
        }

        [Fact]
        public async Task ApplyMatchingRulesAsync_WithCpuSelection_AppliesCpuSelection()
        {
            var selection = CreateCpuSelection();
            var rule = CreateRule(cpuSelection: selection, applyAffinity: true);
            var affinity = CreateAffinityService();
            var processService = CreateProcessService();
            var engine = CreateEngine([rule], affinity.Object, processService.Object, CreateMemoryPriorityService().Object);
            var process = CreateProcess();

            var results = await engine.ApplyMatchingRulesAsync(process);

            Assert.Single(results);
            Assert.True(results[0].Success);
            Assert.True(results[0].AffinityApplied);
            affinity.Verify(s => s.ApplyAsync(process, selection), Times.Once);
            affinity.Verify(s => s.ApplyAsync(It.IsAny<ProcessModel>(), It.IsAny<long>()), Times.Never);
        }

        [Fact]
        public async Task ApplyMatchingRulesAsync_WithLegacyAffinityMask_AppliesLegacyAffinity()
        {
            var rule = CreateRule(legacyAffinityMask: 3, applyAffinity: true);
            var affinity = CreateAffinityService();
            var processService = CreateProcessService();
            var engine = CreateEngine([rule], affinity.Object, processService.Object, CreateMemoryPriorityService().Object);
            var process = CreateProcess();

            var results = await engine.ApplyMatchingRulesAsync(process);

            Assert.Single(results);
            Assert.True(results[0].Success);
            Assert.True(results[0].AffinityApplied);
            affinity.Verify(s => s.ApplyAsync(process, 3), Times.Once);
            affinity.Verify(s => s.ApplyAsync(It.IsAny<ProcessModel>(), It.IsAny<CpuSelection>()), Times.Never);
        }

        [Theory]
        [InlineData(CpuAssignmentMode.AffinityMask)]
        [InlineData(CpuAssignmentMode.IdealProcessor)]
        [InlineData(CpuAssignmentMode.CpuSets)]
        public async Task ApplyMatchingRulesAsync_WithExplicitMode_DispatchesThatModeWithoutAutomaticPath(
            CpuAssignmentMode mode)
        {
            var selection = CreateCpuSelection();
            var rule = CreateRule(cpuSelection: selection, cpuAssignmentMode: mode, applyAffinity: true);
            var affinity = new Mock<IAffinityApplyService>(MockBehavior.Strict);
            affinity
                .Setup(service => service.ApplyAsync(It.IsAny<ProcessModel>(), selection, mode))
                .ReturnsAsync(AffinityApplyResult.Succeeded(1, 1) with
                {
                    RequestedMode = mode,
                    EffectiveMode = mode,
                });
            var engine = CreateEngine(
                [rule],
                affinity.Object,
                CreateProcessService().Object,
                CreateMemoryPriorityService().Object);
            var process = CreateProcess();

            var result = Assert.Single(await engine.ApplyMatchingRulesAsync(process));

            Assert.True(result.Success);
            affinity.Verify(service => service.ApplyAsync(process, selection, mode), Times.Once);
            affinity.Verify(service => service.ApplyAsync(process, selection), Times.Never);
        }

        [Fact]
        public async Task ApplyPriority_ObservedPriorityMatchesRequested_ReturnsVerifiedSuccess()
        {
            var rule = CreateRule(priority: ProcessPriorityClass.High, applyPriority: true);
            var affinity = CreateAffinityService();
            var processService = CreateProcessService();
            var memoryPriorityService = CreateMemoryPriorityService();
            var engine = CreateEngine([rule], affinity.Object, processService.Object, memoryPriorityService.Object);
            var process = CreateProcess();

            var result = Assert.Single(await engine.ApplyMatchingRulesAsync(process));

            Assert.True(result.Success);
            Assert.True(result.PriorityApplied);
            Assert.True(result.PriorityVerified);
            Assert.False(result.PriorityVerificationUnavailable);
            Assert.Equal(ProcessPriorityClass.High, result.RequestedPriority);
            Assert.Equal(ProcessPriorityClass.High, result.ObservedPriority);
            Assert.Equal("immediate", result.PriorityVerificationPhase);
            processService.Verify(s => s.SetProcessPriority(process, ProcessPriorityClass.High), Times.Once);
            processService.Verify(s => s.RefreshProcessInfo(process), Times.Once);
        }

        [Fact]
        public async Task ApplyPriority_SetterReturnsWithoutException_ObservedPriorityIsNormal_ReturnsNotObserved()
        {
            var rule = CreateRule(priority: ProcessPriorityClass.High, applyPriority: true);
            var affinity = CreateAffinityService();
            var processService = CreateProcessService();
            processService
                .Setup(s => s.RefreshProcessInfo(It.IsAny<ProcessModel>()))
                .Returns<ProcessModel>(process =>
                {
                    process.Priority = ProcessPriorityClass.Normal;
                    return Task.CompletedTask;
                });
            var engine = CreateEngine([rule], affinity.Object, processService.Object, CreateMemoryPriorityService().Object);
            var process = CreateProcess();

            var result = Assert.Single(await engine.ApplyMatchingRulesAsync(process));

            Assert.False(result.Success);
            Assert.True(result.PriorityApplied);
            Assert.False(result.PriorityVerified);
            Assert.Equal(ProcessPriorityClass.High, result.RequestedPriority);
            Assert.Equal(ProcessPriorityClass.Normal, result.ObservedPriority);
            Assert.Equal("PriorityNotObserved", result.ErrorCode);
        }

        [Fact]
        public async Task ApplyPriority_ProcessExitedDuringVerification_ReturnsVerificationUnavailableOrProcessExited()
        {
            var rule = CreateRule(priority: ProcessPriorityClass.High, applyPriority: true);
            var affinity = CreateAffinityService();
            var processService = CreateProcessService();
            processService
                .Setup(s => s.RefreshProcessInfo(It.IsAny<ProcessModel>()))
                .ThrowsAsync(new InvalidOperationException("Process has exited"));
            var engine = CreateEngine([rule], affinity.Object, processService.Object, CreateMemoryPriorityService().Object);

            var result = Assert.Single(await engine.ApplyMatchingRulesAsync(CreateProcess()));

            Assert.False(result.Success);
            Assert.True(result.PriorityApplied);
            Assert.False(result.PriorityVerified);
            Assert.True(result.PriorityVerificationUnavailable);
            Assert.True(result.IsProcessExited);
            Assert.Equal(AffinityApplyErrorCodes.ProcessExited, result.ErrorCode);
            Assert.Equal(ProcessPriorityClass.High, result.RequestedPriority);
        }

        [Fact]
        public async Task ApplyMatchingRulesAsync_WithMemoryPriority_AppliesMemoryPriority()
        {
            var rule = CreateRule(memoryPriority: ProcessMemoryPriority.Low, applyMemoryPriority: true);
            var affinity = CreateAffinityService();
            var processService = CreateProcessService();
            var memoryPriorityService = CreateMemoryPriorityService();
            var engine = CreateEngine([rule], affinity.Object, processService.Object, memoryPriorityService.Object);
            var process = CreateProcess();

            var results = await engine.ApplyMatchingRulesAsync(process);

            Assert.Single(results);
            Assert.True(results[0].Success);
            Assert.True(results[0].MemoryPriorityApplied);
            memoryPriorityService.Verify(
                s => s.SetMemoryPriorityAsync(process, ProcessMemoryPriority.Low),
                Times.Once);
        }

        [Fact]
        public async Task ApplyMatchingRulesAsync_WithEfficiencyMode_AppliesIt()
        {
            var rule = CreateRule() with { EfficiencyMode = ProcessEfficiencyMode.On, ApplyEfficiencyModeOnStart = true };
            var memoryPriorityService = new Mock<IProcessMemoryPriorityService>(MockBehavior.Strict);
            memoryPriorityService
                .Setup(s => s.SetEfficiencyModeAsync(It.IsAny<ProcessModel>(), ProcessEfficiencyMode.On))
                .ReturnsAsync(ProcessOperationResult.Succeeded("Efficiency mode applied.", "test"));
            var engine = CreateEngine([rule], CreateAffinityService().Object, CreateProcessService().Object, memoryPriorityService.Object);

            var result = Assert.Single(await engine.ApplyMatchingRulesAsync(CreateProcess()));

            Assert.True(result.Success);
            Assert.True(result.EfficiencyModeApplied);
            memoryPriorityService.Verify(s => s.SetEfficiencyModeAsync(It.IsAny<ProcessModel>(), ProcessEfficiencyMode.On), Times.Once);
        }

        [Fact]
        public async Task ApplyMatchingRulesAsync_WithRealtimePriority_ReturnsControlledFailure()
        {
            var rule = CreateRule(priority: ProcessPriorityClass.RealTime, applyPriority: true);
            var affinity = CreateAffinityService();
            var processService = CreateProcessService();
            processService
                .Setup(s => s.SetProcessPriority(It.IsAny<ProcessModel>(), ProcessPriorityClass.RealTime))
                .ThrowsAsync(new InvalidOperationException(ProcessOperationUserMessages.RealtimePriorityBlocked));
            var engine = CreateEngine([rule], affinity.Object, processService.Object, CreateMemoryPriorityService().Object);

            var results = await engine.ApplyMatchingRulesAsync(CreateProcess());

            var result = Assert.Single(results);
            Assert.False(result.Success);
            Assert.False(result.PriorityApplied);
            Assert.Equal(ProcessOperationUserMessages.RealtimePriorityBlocked, result.UserMessage);
        }

        [Fact]
        public async Task ApplyMatchingRulesAsync_WithAccessDeniedAffinity_ReturnsAccessDeniedResult()
        {
            var rule = CreateRule(legacyAffinityMask: 3, applyAffinity: true);
            var affinity = CreateAffinityService(AffinityApplyResult.Failed(
                AffinityApplyErrorCodes.AccessDenied,
                ProcessOperationUserMessages.AccessDenied,
                "Access is denied.",
                isAccessDenied: true));
            var engine = CreateEngine([rule], affinity.Object, CreateProcessService().Object, CreateMemoryPriorityService().Object);

            var results = await engine.ApplyMatchingRulesAsync(CreateProcess());

            var result = Assert.Single(results);
            Assert.False(result.Success);
            Assert.True(result.IsAccessDenied);
            Assert.Equal(ProcessOperationUserMessages.AccessDenied, result.UserMessage);
        }

        [Fact]
        public async Task ApplyMatchingRulesAsync_WithAntiCheatAffinity_ReturnsSafeProtectedResult()
        {
            var rule = CreateRule(legacyAffinityMask: 3, applyAffinity: true);
            var affinity = CreateAffinityService(AffinityApplyResult.Failed(
                AffinityApplyErrorCodes.AntiCheatOrProtectedProcessLikely,
                ProcessOperationUserMessages.AntiCheatProtectedLikely,
                "Protected process.",
                isAccessDenied: true,
                isAntiCheatLikely: true));
            var engine = CreateEngine([rule], affinity.Object, CreateProcessService().Object, CreateMemoryPriorityService().Object);

            var results = await engine.ApplyMatchingRulesAsync(CreateProcess());

            var result = Assert.Single(results);
            Assert.False(result.Success);
            Assert.True(result.IsAntiCheatLikely);
            Assert.DoesNotContain("bypass", result.UserMessage, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public async Task ApplyMatchingRulesAsync_WithProcessExitedAffinity_ReturnsProcessExitedResult()
        {
            var rule = CreateRule(legacyAffinityMask: 3, applyAffinity: true);
            var affinity = CreateAffinityService(AffinityApplyResult.Failed(
                AffinityApplyErrorCodes.ProcessExited,
                ProcessOperationUserMessages.ProcessExited,
                "Process exited.",
                failureReason: AffinityApplyFailureReason.ProcessTerminated));
            var engine = CreateEngine([rule], affinity.Object, CreateProcessService().Object, CreateMemoryPriorityService().Object);

            var results = await engine.ApplyMatchingRulesAsync(CreateProcess());

            var result = Assert.Single(results);
            Assert.False(result.Success);
            Assert.True(result.IsProcessExited);
            Assert.Equal(ProcessOperationUserMessages.ProcessExited, result.UserMessage);
        }

        [Fact]
        public async Task ApplyMatchingRulesAsync_WithDisabledRule_DoesNotApply()
        {
            var rule = CreateRule(legacyAffinityMask: 3, applyAffinity: true) with { IsEnabled = false };
            var affinity = CreateAffinityService();
            var processService = CreateProcessService();
            var memoryPriorityService = CreateMemoryPriorityService();
            var engine = CreateEngine([rule], affinity.Object, processService.Object, memoryPriorityService.Object);

            var results = await engine.ApplyMatchingRulesAsync(CreateProcess());

            Assert.Empty(results);
            affinity.Verify(s => s.ApplyAsync(It.IsAny<ProcessModel>(), It.IsAny<long>()), Times.Never);
            processService.Verify(s => s.SetProcessPriority(It.IsAny<ProcessModel>(), It.IsAny<ProcessPriorityClass>()), Times.Never);
            memoryPriorityService.Verify(
                s => s.SetMemoryPriorityAsync(It.IsAny<ProcessModel>(), It.IsAny<ProcessMemoryPriority>()),
                Times.Never);
        }

        [Fact]
        public async Task ApplyMatchingRulesAsync_WithAffinityEnabledButNoAffinityPayload_ReturnsFailure()
        {
            var rule = CreateRule(applyAffinity: true);
            var affinity = CreateAffinityService();
            var processService = CreateProcessService();
            var engine = CreateEngine([rule], affinity.Object, processService.Object, CreateMemoryPriorityService().Object);

            var results = await engine.ApplyMatchingRulesAsync(CreateProcess());

            var result = Assert.Single(results);
            Assert.False(result.Success);
            Assert.False(result.AffinityApplied);
            Assert.False(result.PriorityApplied);
            Assert.False(result.MemoryPriorityApplied);
            Assert.Equal("PersistentRuleMissingAffinity", result.ErrorCode);
            Assert.Equal("This saved rule has no affinity selection to apply.", result.UserMessage);
            affinity.Verify(s => s.ApplyAsync(It.IsAny<ProcessModel>(), It.IsAny<long>()), Times.Never);
            affinity.Verify(s => s.ApplyAsync(It.IsAny<ProcessModel>(), It.IsAny<CpuSelection>()), Times.Never);
            processService.Verify(s => s.SetProcessPriority(It.IsAny<ProcessModel>(), It.IsAny<ProcessPriorityClass>()), Times.Never);
        }

        [Fact]
        public async Task ApplyMatchingRulesAsync_WithPriorityEnabledButNoPriorityPayload_ReturnsFailure()
        {
            var rule = CreateRule(applyPriority: true);
            var affinity = CreateAffinityService();
            var processService = CreateProcessService();
            var engine = CreateEngine([rule], affinity.Object, processService.Object, CreateMemoryPriorityService().Object);

            var results = await engine.ApplyMatchingRulesAsync(CreateProcess());

            var result = Assert.Single(results);
            Assert.False(result.Success);
            Assert.False(result.AffinityApplied);
            Assert.False(result.PriorityApplied);
            Assert.False(result.MemoryPriorityApplied);
            Assert.Equal("PersistentRuleMissingPriority", result.ErrorCode);
            Assert.Equal("This saved rule has no priority value to apply.", result.UserMessage);
            affinity.Verify(s => s.ApplyAsync(It.IsAny<ProcessModel>(), It.IsAny<long>()), Times.Never);
            affinity.Verify(s => s.ApplyAsync(It.IsAny<ProcessModel>(), It.IsAny<CpuSelection>()), Times.Never);
            processService.Verify(s => s.SetProcessPriority(It.IsAny<ProcessModel>(), It.IsAny<ProcessPriorityClass>()), Times.Never);
        }

        [Fact]
        public async Task ApplyMatchingRulesAsync_WithMemoryPriorityEnabledButNoMemoryPriorityPayload_ReturnsFailure()
        {
            var rule = CreateRule(applyMemoryPriority: true);
            var affinity = CreateAffinityService();
            var processService = CreateProcessService();
            var memoryPriorityService = CreateMemoryPriorityService();
            var engine = CreateEngine([rule], affinity.Object, processService.Object, memoryPriorityService.Object);

            var results = await engine.ApplyMatchingRulesAsync(CreateProcess());

            var result = Assert.Single(results);
            Assert.False(result.Success);
            Assert.False(result.AffinityApplied);
            Assert.False(result.PriorityApplied);
            Assert.False(result.MemoryPriorityApplied);
            Assert.Equal("PersistentRuleMissingMemoryPriority", result.ErrorCode);
            Assert.Equal("This saved rule has no memory priority value to apply.", result.UserMessage);
            memoryPriorityService.Verify(
                s => s.SetMemoryPriorityAsync(It.IsAny<ProcessModel>(), It.IsAny<ProcessMemoryPriority>()),
                Times.Never);
        }

        [Fact]
        public async Task ApplyMatchingRulesAsync_WithAffinityPriorityAndMemoryPriority_AppliesAllFlags()
        {
            var rule = CreateRule(
                legacyAffinityMask: 3,
                priority: ProcessPriorityClass.AboveNormal,
                memoryPriority: ProcessMemoryPriority.BelowNormal,
                applyAffinity: true,
                applyPriority: true,
                applyMemoryPriority: true);
            var affinity = CreateAffinityService();
            var processService = CreateProcessService();
            var memoryPriorityService = CreateMemoryPriorityService();
            var engine = CreateEngine([rule], affinity.Object, processService.Object, memoryPriorityService.Object);

            var result = Assert.Single(await engine.ApplyMatchingRulesAsync(CreateProcess()));

            Assert.True(result.Success);
            Assert.True(result.AffinityApplied);
            Assert.True(result.PriorityApplied);
            Assert.True(result.MemoryPriorityApplied);
        }

        [Fact]
        public async Task ApplyMatchingRulesAsync_WithMemoryPriorityAccessDenied_PropagatesAccessDeniedResult()
        {
            var rule = CreateRule(memoryPriority: ProcessMemoryPriority.Low, applyMemoryPriority: true);
            var memoryPriorityService = CreateMemoryPriorityService(ProcessOperationResult.Failed(
                AffinityApplyErrorCodes.AccessDenied,
                ProcessOperationUserMessages.AccessDenied,
                "Access is denied.",
                isAccessDenied: true));
            var engine = CreateEngine(
                [rule],
                CreateAffinityService().Object,
                CreateProcessService().Object,
                memoryPriorityService.Object);

            var result = Assert.Single(await engine.ApplyMatchingRulesAsync(CreateProcess()));

            Assert.False(result.Success);
            Assert.False(result.MemoryPriorityApplied);
            Assert.True(result.IsAccessDenied);
            Assert.Equal(AffinityApplyErrorCodes.AccessDenied, result.ErrorCode);
            Assert.Equal(ProcessOperationUserMessages.AccessDenied, result.UserMessage);
        }

        [Fact]
        public async Task ApplyMatchingRulesAsync_WithNoActions_ReturnsControlledFailure()
        {
            var rule = CreateRule();
            var affinity = CreateAffinityService();
            var processService = CreateProcessService();
            var engine = CreateEngine([rule], affinity.Object, processService.Object, CreateMemoryPriorityService().Object);

            var results = await engine.ApplyMatchingRulesAsync(CreateProcess());

            var result = Assert.Single(results);
            Assert.False(result.Success);
            Assert.False(result.AffinityApplied);
            Assert.False(result.PriorityApplied);
            Assert.False(result.MemoryPriorityApplied);
            Assert.Equal("PersistentRuleNoActions", result.ErrorCode);
            affinity.Verify(s => s.ApplyAsync(It.IsAny<ProcessModel>(), It.IsAny<long>()), Times.Never);
            affinity.Verify(s => s.ApplyAsync(It.IsAny<ProcessModel>(), It.IsAny<CpuSelection>()), Times.Never);
            processService.Verify(s => s.SetProcessPriority(It.IsAny<ProcessModel>(), It.IsAny<ProcessPriorityClass>()), Times.Never);
        }

        [Fact]
        public async Task ApplyMatchingRulesAsync_WithMultipleMatchingRules_ReturnsResultPerRuleWithoutRetry()
        {
            var rules = new[]
            {
                CreateRule(id: "rule-a", legacyAffinityMask: 1, applyAffinity: true),
                CreateRule(id: "rule-b", priority: ProcessPriorityClass.AboveNormal, applyPriority: true),
            };
            var affinity = CreateAffinityService();
            var processService = CreateProcessService();
            var engine = CreateEngine(rules, affinity.Object, processService.Object, CreateMemoryPriorityService().Object);

            var results = await engine.ApplyMatchingRulesAsync(CreateProcess());

            Assert.Equal(2, results.Count);
            Assert.Contains(results, result => result.RuleId == "rule-a");
            Assert.Contains(results, result => result.RuleId == "rule-b");
            affinity.Verify(s => s.ApplyAsync(It.IsAny<ProcessModel>(), It.IsAny<long>()), Times.Once);
            processService.Verify(s => s.SetProcessPriority(It.IsAny<ProcessModel>(), It.IsAny<ProcessPriorityClass>()), Times.Once);
        }

        [Fact]
        public async Task ApplyMatchingRulesAsync_WhenRuleFilterExcludesMatchingRule_DoesNotApplyIt()
        {
            var rules = new[]
            {
                CreateRule(id: "rule-a", legacyAffinityMask: 1, applyAffinity: true),
                CreateRule(id: "rule-b", legacyAffinityMask: 2, applyAffinity: true),
            };
            var affinity = CreateAffinityService();
            var processService = CreateProcessService();
            var engine = CreateEngine(rules, affinity.Object, processService.Object, CreateMemoryPriorityService().Object);

            var results = await engine.ApplyMatchingRulesAsync(
                CreateProcess(),
                rule => rule.Id != "rule-a");

            var result = Assert.Single(results);
            Assert.Equal("rule-b", result.RuleId);
            affinity.Verify(s => s.ApplyAsync(It.IsAny<ProcessModel>(), 1L), Times.Never);
            affinity.Verify(s => s.ApplyAsync(It.IsAny<ProcessModel>(), 2L), Times.Once);
        }

        [Fact]
        public async Task ApplyMatchingRulesAsync_WhenRuleFilterIncludesSelectedRule_AppliesOnlyThatRule()
        {
            var rules = new[]
            {
                CreateRule(id: "rule-a", priority: ProcessPriorityClass.AboveNormal, applyPriority: true),
                CreateRule(id: "rule-b", priority: ProcessPriorityClass.High, applyPriority: true),
            };
            var affinity = CreateAffinityService();
            var processService = CreateProcessService();
            var engine = CreateEngine(rules, affinity.Object, processService.Object, CreateMemoryPriorityService().Object);

            var results = await engine.ApplyMatchingRulesAsync(
                CreateProcess(),
                rule => rule.Id == "rule-b");

            var result = Assert.Single(results);
            Assert.Equal("rule-b", result.RuleId);
            processService.Verify(s => s.SetProcessPriority(It.IsAny<ProcessModel>(), ProcessPriorityClass.AboveNormal), Times.Never);
            processService.Verify(s => s.SetProcessPriority(It.IsAny<ProcessModel>(), ProcessPriorityClass.High), Times.Once);
        }

        [Fact]
        public async Task PriorityWriteSource_IsRecordedForPersistentRule()
        {
            var rule = CreateRule(priority: ProcessPriorityClass.High, applyPriority: true);
            var processService = CreateProcessService();
            var engine = CreateEngine([rule], CreateAffinityService().Object, processService.Object, CreateMemoryPriorityService().Object);
            var process = CreateProcess();

            await engine.ApplyMatchingRulesAsync(process);

            processService.Verify(s => s.SetProcessPriority(process, ProcessPriorityClass.High, ProcessPriorityWriteSource.PersistentRuleInitialApply), Times.Once);
        }

        [Fact]
        public async Task ApplyMatchingRulesAsync_WaitsForTheSharedApplyGate()
        {
            var rule = CreateRule(legacyAffinityMask: 3, applyAffinity: true);
            var affinity = CreateAffinityService();
            var gate = new ProcessPolicyApplyGate();
            var engine = new PersistentRulesEngine(
                new FakePersistentProcessRuleStore([rule]),
                new PersistentProcessRuleMatcher(),
                affinity.Object,
                CreateProcessService().Object,
                CreateMemoryPriorityService().Object,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<PersistentRulesEngine>.Instance,
                applyGate: gate);
            var process = CreateProcess();

            var held = await gate.EnterAsync();
            var apply = engine.ApplyMatchingRulesAsync(process);
            await Task.Delay(50);
            affinity.Verify(s => s.ApplyAsync(It.IsAny<ProcessModel>(), It.IsAny<long>()), Times.Never);

            held.Dispose();
            await apply;
            affinity.Verify(s => s.ApplyAsync(process, 3), Times.Once);
        }

        [Fact]
        public async Task ApplyMatchingRulesAsync_ProtectedProcess_ChangesNothing()
        {
            var rule = CreateRule(legacyAffinityMask: 3, applyAffinity: true);
            var affinity = new Mock<IAffinityApplyService>(MockBehavior.Strict);
            var security = new Mock<ISecurityService>(MockBehavior.Strict);
            security.Setup(s => s.IsProtected(It.IsAny<System.Diagnostics.Process>())).Returns(true);
            var engine = new PersistentRulesEngine(
                new FakePersistentProcessRuleStore([rule]),
                new PersistentProcessRuleMatcher(),
                affinity.Object,
                new Mock<IProcessService>(MockBehavior.Strict).Object,
                new Mock<IProcessMemoryPriorityService>(MockBehavior.Strict).Object,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<PersistentRulesEngine>.Instance,
                securityService: security.Object);
            var process = CreateProcess();
            process.ProcessId = Environment.ProcessId;

            var result = Assert.Single(await engine.ApplyMatchingRulesAsync(process));

            Assert.False(result.Success);
            Assert.Equal("PersistentRuleProtectedProcess", result.ErrorCode);
            security.Verify(s => s.IsProtected(It.IsAny<System.Diagnostics.Process>()), Times.Once);
        }

        private static PersistentRulesEngine CreateEngine(
            IReadOnlyList<PersistentProcessRule> rules,
            IAffinityApplyService affinityApplyService,
            IProcessService processService,
            IProcessMemoryPriorityService memoryPriorityService) =>
            new(
                new FakePersistentProcessRuleStore(rules),
                new PersistentProcessRuleMatcher(),
                affinityApplyService,
                processService,
                memoryPriorityService,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<PersistentRulesEngine>.Instance);

        private static Mock<IAffinityApplyService> CreateAffinityService(AffinityApplyResult? result = null)
        {
            var mock = new Mock<IAffinityApplyService>(MockBehavior.Strict);
            var resolved = result ?? AffinityApplyResult.Succeeded(1, 1);
            mock
                .Setup(s => s.ApplyAsync(It.IsAny<ProcessModel>(), It.IsAny<long>()))
                .ReturnsAsync(resolved);
            mock
                .Setup(s => s.ApplyAsync(It.IsAny<ProcessModel>(), It.IsAny<CpuSelection>()))
                .ReturnsAsync(resolved);
            return mock;
        }

        private static Mock<IProcessService> CreateProcessService()
        {
            var mock = new Mock<IProcessService>(MockBehavior.Strict);
            mock
                .Setup(s => s.SetProcessPriority(It.IsAny<ProcessModel>(), It.IsAny<ProcessPriorityClass>()))
                .Returns<ProcessModel, ProcessPriorityClass>((process, priority) =>
                {
                    process.Priority = priority;
                    return Task.CompletedTask;
                });
            mock
                .Setup(s => s.SetProcessPriority(It.IsAny<ProcessModel>(), It.IsAny<ProcessPriorityClass>(), It.IsAny<ProcessPriorityWriteSource>()))
                .Returns<ProcessModel, ProcessPriorityClass, ProcessPriorityWriteSource>((process, priority, _) =>
                    mock.Object.SetProcessPriority(process, priority));
            mock
                .Setup(s => s.RefreshProcessInfo(It.IsAny<ProcessModel>()))
                .Returns(Task.CompletedTask);
            return mock;
        }

        private static Mock<IProcessMemoryPriorityService> CreateMemoryPriorityService(ProcessOperationResult? result = null)
        {
            var mock = new Mock<IProcessMemoryPriorityService>(MockBehavior.Strict);
            mock
                .Setup(s => s.SetMemoryPriorityAsync(It.IsAny<ProcessModel>(), It.IsAny<ProcessMemoryPriority>()))
                .ReturnsAsync(result ?? ProcessOperationResult.Succeeded(
                    "Memory priority applied.",
                    "Memory priority applied in test."));
            return mock;
        }

        private static PersistentProcessRule CreateRule(
            string id = "rule",
            CpuSelection? cpuSelection = null,
            long? legacyAffinityMask = null,
            ProcessPriorityClass? priority = null,
            ProcessMemoryPriority? memoryPriority = null,
            CpuAssignmentMode cpuAssignmentMode = CpuAssignmentMode.Automatic,
            bool applyAffinity = false,
            bool applyPriority = false,
            bool applyMemoryPriority = false) =>
            new()
            {
                Id = id,
                Name = id,
                IsEnabled = true,
                ProcessName = "game.exe",
                CpuSelection = cpuSelection,
                LegacyAffinityMask = legacyAffinityMask,
                Priority = priority,
                MemoryPriority = memoryPriority,
                CpuAssignmentMode = cpuAssignmentMode,
                ApplyAffinityOnStart = applyAffinity,
                ApplyPriorityOnStart = applyPriority,
                ApplyMemoryPriorityOnStart = applyMemoryPriority,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };

        private static CpuSelection CreateCpuSelection() =>
            new()
            {
                LogicalProcessors = [new ProcessorRef(0, 0, 0)],
                GlobalLogicalProcessorIndexes = [0],
            };

        private static ProcessModel CreateProcess() =>
            new()
            {
                ProcessId = 42,
                Name = "game.exe",
                ExecutablePath = @"C:\Games\Game.exe",
                Priority = ProcessPriorityClass.Normal,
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
