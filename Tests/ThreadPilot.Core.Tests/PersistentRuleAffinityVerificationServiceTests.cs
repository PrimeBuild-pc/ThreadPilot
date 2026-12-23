namespace ThreadPilot.Core.Tests
{
    using System.Diagnostics;
    using System.Text.Json;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class PersistentRuleAffinityVerificationServiceTests
    {
        private readonly Mock<IPersistentProcessRuleStore> store = new();
        private readonly Mock<IProcessService> processes = new(MockBehavior.Strict);
        private readonly Mock<IAffinityApplyService> affinity = new(MockBehavior.Strict);
        private readonly Mock<IActivityAuditService> audit = new();
        private readonly PersistentProcessRule rule = new()
        {
            IsEnabled = true, ProcessName = "game", ApplyAffinityOnStart = true,
            CpuAssignmentMode = CpuAssignmentMode.AffinityMask, LegacyAffinityMask = 0xFFFC,
        };

        [Fact]
        public void OldJson_UsesNinetySeconds_AndHonorsTheSavedSelection()
        {
            var saved = JsonSerializer.Deserialize<PersistentProcessRule>("""
                {"IsEnabled":true,"ApplyAffinityOnStart":true,"CpuAssignmentMode":1,"LegacyAffinityMask":3,
                 "CpuSelection":{"LogicalProcessors":[{"Group":0,"LogicalProcessorNumber":4,"GlobalIndex":4}]}}
                """)!;
            Assert.True(saved.VerifyAffinityAfterStart);
            Assert.Equal(90, saved.AffinityVerificationDelaySeconds);
            Assert.Equal(16L, PersistentRuleAffinityVerificationService.TargetMask(saved));
            Assert.Null(PersistentRuleAffinityVerificationService.TargetMask(saved with
            {
                CpuSelection = new CpuSelection { LogicalProcessors = [new ProcessorRef(1, 0, 64)] },
            }));
        }

        [Fact]
        public void DoesNotScheduleForDisabledSoftOrInvalidRules()
        {
            foreach (var ignored in new[]
            {
                this.rule with { VerifyAffinityAfterStart = false },
                this.rule with { ApplyAffinityOnStart = false },
                this.rule with { IsEnabled = false },
                this.rule with { CpuAssignmentMode = CpuAssignmentMode.Automatic },
                this.rule with { CpuAssignmentMode = CpuAssignmentMode.CpuSets },
                this.rule with { CpuAssignmentMode = CpuAssignmentMode.IdealProcessor },
                this.rule with { AffinityVerificationDelaySeconds = 0 },
                this.rule with { AffinityVerificationDelaySeconds = 3601 },
                this.rule with { LegacyAffinityMask = 0 },
            })
            {
                Assert.Null(PersistentRuleAffinityVerificationService.TargetMask(ignored));
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ExitOrMonitoringStop_CancelsThePendingCheck(bool exit)
        {
            using var lifetime = new CancellationTokenSource();
            var verifier = this.CreateVerifier();
            var game = new ProcessModel { ProcessId = 42, Name = "game", StartTimeUtc = DateTime.UtcNow };
            var pending = verifier.ScheduleAsync(this.rule, game, null, lifetime.Token);
            Assert.False(pending.IsCompleted);
            if (exit)
            {
                verifier.CancelPending(game.ProcessId);
            }
            else
            {
                lifetime.Cancel();
            }

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(3)));
            this.processes.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task DuplicateStart_OnlyChecksOnce_AndLeavesCorrectMaskAlone()
        {
            var verifier = this.CreateVerifier();
            var game = new ProcessModel { ProcessId = 42, Name = "game", ProcessorAffinity = 0xFFFC, StartTimeUtc = DateTime.UtcNow };
            var fast = this.rule with { AffinityVerificationDelaySeconds = 1 };
            this.processes.Setup(service => service.GetProcessByIdAsync(42)).ReturnsAsync(game);
            this.store.Setup(service => service.LoadAsync()).ReturnsAsync(new[] { fast });
            await Task.WhenAll(
                verifier.ScheduleAsync(fast, game, null, default),
                verifier.ScheduleAsync(fast, game, null, default));
            this.processes.Verify(service => service.GetProcessByIdAsync(42), Times.Once);
            this.affinity.VerifyNoOtherCalls();
            this.audit.Verify(service => service.LogInfoAsync("Rules", It.Is<string>(text => text.Contains("0xFFFC")), null), Times.Once);
        }

        [Fact]
        public async Task OverriddenMask_RestoresTheSavedHardAffinityOnce()
        {
            using var host = Process.GetCurrentProcess();
            var started = host.StartTime.ToUniversalTime();
            var game = new ProcessModel { ProcessId = host.Id, Name = "game", ProcessorAffinity = 0xFFFF, StartTimeUtc = started };
            var verifier = this.CreateVerifier();
            this.processes.Setup(service => service.GetProcessByIdAsync(game.ProcessId)).ReturnsAsync(game);
            this.affinity.Setup(service => service.ApplyAsync(game, 0xFFFC, CpuAssignmentMode.AffinityMask))
                .ReturnsAsync(AffinityApplyResult.Succeeded(0xFFFC, 0xFFFC));

            // The deadline is relative to the test host's real start time. Only the mock sees the write.
            var delay = (int)(DateTime.UtcNow - started).TotalSeconds + 2;
            var fast = this.rule with { AffinityVerificationDelaySeconds = delay };
            this.store.Setup(service => service.LoadAsync()).ReturnsAsync(new[] { fast });
            await verifier.ScheduleAsync(fast, game, null, default);

            this.affinity.Verify(service => service.ApplyAsync(game, 0xFFFC, CpuAssignmentMode.AffinityMask), Times.Once);
            this.audit.Verify(service => service.LogSuccessAsync("Rules", It.Is<string>(text => text.Contains("0xFFFF -> 0xFFFC")), null), Times.Once);
        }

        [Fact]
        public async Task ManualChange_CancelsThePendingCheck()
        {
            var verifier = this.CreateVerifier();
            var coordinator = new ProcessAffinityApplyCoordinator(
                Mock.Of<IAffinityApplyService>(), null, new CpuSelectionMigrationService(),
                NullLogger<ProcessAffinityApplyCoordinator>.Instance, verifier);
            var game = new ProcessModel { ProcessId = 42, Name = "game", StartTimeUtc = DateTime.UtcNow };
            var pending = verifier.ScheduleAsync(this.rule, game, null, default);

            await coordinator.ApplyCoreSelectionAsync(game, [true, true], "manual", CpuAssignmentMode.AffinityMask);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(3)));
            this.processes.VerifyNoOtherCalls();
            this.affinity.VerifyNoOtherCalls();
        }

        private PersistentRuleAffinityVerificationService CreateVerifier()
        {
            var settings = new Mock<IApplicationSettingsService>();
            settings.SetupGet(service => service.Settings).Returns(new ApplicationSettingsModel());
            return new PersistentRuleAffinityVerificationService(
                this.store.Object, new PersistentProcessRuleMatcher(), settings.Object, this.processes.Object,
                this.affinity.Object, Mock.Of<ISecurityService>(), new ProcessPolicyApplyGate(), this.audit.Object);
        }
    }
}
