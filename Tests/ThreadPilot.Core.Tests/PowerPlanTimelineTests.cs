/*
 * ThreadPilot - the log of power plan changes, fed by the real monitor manager.
 */
namespace ThreadPilot.Core.Tests
{
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed partial class ProcessMonitorManagerServiceTests
    {
        private const string Balanced = "00000000-0000-0000-0000-0000000000b0";
        private const string Fast = "00000000-0000-0000-0000-0000000000f0";
        private const string Quiet = "00000000-0000-0000-0000-0000000000c0";

        [Fact]
        public async Task Timeline_StartsWithThePlanInUse()
        {
            using var log = new TimelineHarness();
            await log.Timeline.StartAsync();
            await log.Timeline.StartAsync();

            var segment = Assert.Single(log.Timeline.Segments);
            Assert.Equal((Balanced, "Balanced", PowerPlanChangeCause.Opened), (segment.PlanGuid, segment.PlanName, segment.Cause));
            Assert.Null(segment.End);
            Assert.Equal(log.Timeline.StartedAt, segment.Start);
        }

        [Fact]
        public async Task Timeline_NoRuleAtStartup_KeepsTheOpeningSegment()
        {
            using var log = new TimelineHarness();
            await log.StartAsync();

            Assert.Equal(PowerPlanChangeCause.Opened, Assert.Single(log.Timeline.Segments).Cause);
        }

        [Fact]
        public async Task Timeline_ARuleWrite_IsOneSegmentOfThatRule()
        {
            using var log = new TimelineHarness(Rule("a", Fast));
            await log.StartAsync();

            await log.OpenAsync("a");

            Assert.Equal(
                new[] { (Balanced, PowerPlanChangeCause.Opened, (string?)null), (Fast, PowerPlanChangeCause.Rule, "a") },
                log.Read());
            Assert.Equal("a", log.Timeline.Segments[^1].ProgramName);
            Assert.Equal(log.Timeline.Segments[^1].Start, log.Timeline.Segments[0].End);
        }

        [Fact]
        public async Task Timeline_ClosingTheFirstOfTwoRulesWithTheSamePlan_OpensASegmentForTheOther()
        {
            using var log = new TimelineHarness(Rule("a", Fast, 2), Rule("b", Fast, 1));
            await log.StartAsync();
            await log.OpenAsync("a");
            await log.OpenAsync("b");
            Assert.Equal(2, log.Timeline.Segments.Count);

            await log.CloseAsync("a");

            Assert.Equal((Fast, PowerPlanChangeCause.Rule, "b"), log.Read()[^1]);
            Assert.Equal(3, log.Timeline.Segments.Count);
        }

        [Fact]
        public async Task Timeline_APlanChosenByHand_IsTheUsers_UntilARuleConfirmsIt()
        {
            using var log = new TimelineHarness(Rule("a", Fast));
            await log.StartAsync();

            log.Write(Fast);

            Assert.Equal((Fast, PowerPlanChangeCause.User, (string?)null), log.Read()[^1]);

            await log.OpenAsync("a");

            Assert.Equal((Fast, PowerPlanChangeCause.Rule, "a"), log.Read()[^1]);
            Assert.Equal(3, log.Timeline.Segments.Count);
        }

        [Fact]
        public async Task Timeline_WithNothingToDecide_ThePlanChosenByHandStaysTheUsers()
        {
            using var log = new TimelineHarness();
            await log.StartAsync();
            log.Write(Quiet);

            await log.Manager.EvaluateCurrentProcessesAsync();

            Assert.Equal((Quiet, PowerPlanChangeCause.User, (string?)null), log.Read()[^1]);
            Assert.Equal(2, log.Timeline.Segments.Count);
        }

        [Fact]
        public async Task Timeline_TheDefaultPlanAlreadyInUse_EndsTheChoiceByHand()
        {
            using var log = new TimelineHarness { DefaultPlan = Quiet };
            await log.StartAsync();
            log.Write(Balanced);
            log.Write(Quiet);

            await log.Manager.EvaluateCurrentProcessesAsync();

            Assert.Equal((Quiet, PowerPlanChangeCause.NoRule, (string?)null), log.Read()[^1]);
        }

        [Fact]
        public async Task Timeline_ClosingARuleWithoutDefault_ReturnsToThePlanBefore()
        {
            using var log = new TimelineHarness(Rule("a", Fast));
            await log.StartAsync();
            await log.OpenAsync("a");
            Assert.Equal(new ReplacedPowerPlan(Balanced, Fast), log.Manager.ReplacedPlan);

            await log.CloseAsync("a");

            Assert.Equal((Balanced, PowerPlanChangeCause.NoRule, (string?)null), log.Read()[^1]);
            Assert.Null(log.Manager.ReplacedPlan);
        }

        [Fact]
        public async Task Timeline_ClosingARuleAfterAChoiceByHand_LeavesTheChoice()
        {
            using var log = new TimelineHarness(Rule("a", Fast));
            await log.StartAsync();
            await log.OpenAsync("a");
            log.Write(Quiet);

            await log.CloseAsync("a");

            Assert.Equal(Quiet, log.Active);
            Assert.Equal((Quiet, PowerPlanChangeCause.User, (string?)null), log.Read()[^1]);
        }

        [Fact]
        public async Task Manager_ChangingPowerSource_LeavesPlanAndLogAlone()
        {
            using var log = new TimelineHarness(Rule("a", Fast));
            await log.StartAsync();
            await log.OpenAsync("a");
            log.Write(Quiet);
            var before = log.Read();
            var decisions = 0;
            log.Manager.DecisionChanged += (_, _) => decisions++;
            log.Manager.WaitForPowerSourceToSettle = () => Task.CompletedTask;

            await log.Manager.OnPowerSourceChangedAsync();

            Assert.Equal(Quiet, log.Active);
            Assert.Equal(before, log.Read());
            Assert.Equal(0, decisions);
        }

        [Fact]
        public async Task Manager_ReportsEveryDecision_AlsoWhenThePlanDoesNotChange()
        {
            using var log = new TimelineHarness(Rule("a", Balanced));
            await log.StartAsync();
            var decisions = 0;
            log.Manager.DecisionChanged += (_, _) => decisions++;

            await log.OpenAsync("a");
            await log.Manager.EvaluateCurrentProcessesAsync();

            Assert.Equal(2, decisions);
            Assert.Equal(new PowerPlanDecision("a", "a"), log.Manager.LastDecision);
        }

        [Fact]
        public async Task Timeline_ARefusedWrite_ChangesNothing()
        {
            using var log = new TimelineHarness(Rule("a", Fast));
            await log.StartAsync();
            log.Refuse = true;

            await log.OpenAsync("a");

            Assert.Null(log.Manager.LastDecision);
            Assert.Equal(PowerPlanChangeCause.Opened, Assert.Single(log.Timeline.Segments).Cause);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Timeline_WindowsNoticeOfOurWrite_IsNeitherADoubleSegmentNorExternal(bool noticeFirst)
        {
            using var log = new TimelineHarness();
            await log.StartAsync();

            if (noticeFirst)
            {
                log.Notify(Fast);
                log.Clock.Advance(TimeSpan.FromMilliseconds(300));
                log.Write(Fast);
            }
            else
            {
                log.Write(Fast);
                log.Notify(Fast);
            }

            log.Clock.Advance(TimeSpan.FromSeconds(5));

            Assert.Equal(new[] { PowerPlanChangeCause.Opened, PowerPlanChangeCause.User }, log.Timeline.Segments.Select(s => s.Cause));
        }

        [Fact]
        public async Task Timeline_WindowsNoticeBeforeARuleReportsItsWrite_IsNotExternal()
        {
            using var log = new TimelineHarness(Rule("a", Fast)) { NoticeWhileWriting = true };
            await log.StartAsync();

            await log.OpenAsync("a");
            log.Clock.Advance(TimeSpan.FromSeconds(5));

            Assert.Equal(
                new[] { PowerPlanChangeCause.Opened, PowerPlanChangeCause.Rule },
                log.Timeline.Segments.Select(s => s.Cause));
        }

        [Fact]
        public async Task Timeline_ANoticeNobodyClaims_IsExternal_FromTheMomentItArrived()
        {
            using var log = new TimelineHarness();
            await log.StartAsync();
            log.Clock.Advance(TimeSpan.FromMinutes(1));
            var arrived = log.Clock.GetUtcNow();

            log.Notify(Quiet);
            log.Clock.Advance(TimeSpan.FromMilliseconds(500));
            Assert.Single(log.Timeline.Segments);
            log.Clock.Advance(TimeSpan.FromSeconds(1));

            var segment = log.Timeline.Segments[^1];
            Assert.Equal((Quiet, "Quiet", PowerPlanChangeCause.External), (segment.PlanGuid, segment.PlanName, segment.Cause));
            Assert.Equal(arrived, segment.Start);
            Assert.Equal(arrived, log.Timeline.Segments[0].End);
        }

        [Fact]
        public async Task Timeline_AWriteReportedLate_TakesBackTheExternalSegment()
        {
            using var log = new TimelineHarness();
            await log.StartAsync();
            var arrived = log.Clock.GetUtcNow();
            log.Notify(Fast);
            log.Clock.Advance(TimeSpan.FromSeconds(2));

            log.Write(Fast);

            Assert.Equal(new[] { PowerPlanChangeCause.Opened, PowerPlanChangeCause.User }, log.Timeline.Segments.Select(s => s.Cause));
            Assert.Equal(arrived, log.Timeline.Segments[^1].Start);
        }

        [Fact]
        public async Task Timeline_AnExternalChangeTheRulesConfirm_IsKeptBeforeTheConfirmation()
        {
            using var log = new TimelineHarness(Rule("a", Fast));
            await log.StartAsync();
            log.Active = Fast;
            log.Notify(Fast);

            await log.OpenAsync("a");

            Assert.Equal(
                new[] { PowerPlanChangeCause.Opened, PowerPlanChangeCause.External, PowerPlanChangeCause.Rule },
                log.Timeline.Segments.Select(s => s.Cause));
        }

        [Fact]
        public async Task Timeline_KeepsTheLast500Segments()
        {
            using var log = new TimelineHarness();
            await log.StartAsync();
            var changes = 0;
            log.Timeline.Changed += (_, _) => changes++;

            for (var i = 0; i < 600; i++)
            {
                log.Write(i % 2 == 0 ? Fast : Quiet);
            }

            Assert.Equal(500, log.Timeline.Segments.Count);
            Assert.Equal(600, changes);
            Assert.Equal(Quiet, log.Timeline.Segments[^1].PlanGuid);
            Assert.Null(log.Timeline.Segments[^1].End);
        }

        [Fact]
        public async Task Timeline_AnOlderDecisionStillWaiting_IsNotRecordedAfterANewerOne()
        {
            using var log = new TimelineHarness(Rule("a", Fast, 2), Rule("b", Fast, 1)) { DefaultPlan = Fast };
            await log.StartAsync();
            log.Notify(Quiet);
            var name = new TaskCompletionSource<PowerPlanModel?>();
            log.NameOfQuiet = name.Task;

            // The first decision waits for the name of the plan Windows announced; the second does not.
            await log.OpenAsync("b");
            log.NameOfQuiet = null;
            await log.OpenAsync("a");
            name.SetResult(new PowerPlanModel { Guid = Quiet, Name = "Quiet" });
            await Task.Yield();

            Assert.Equal("a", log.Timeline.Segments[^1].AssociationId);
            Assert.DoesNotContain(log.Timeline.Segments, segment => segment.AssociationId == "b");
        }

        [Fact]
        public async Task Timeline_WithoutAPlanAtStartup_StartsAtTheFirstNotice()
        {
            using var log = new TimelineHarness() { Unreadable = true };
            await log.Timeline.StartAsync();
            Assert.Empty(log.Timeline.Segments);

            log.Notify(Quiet);
            log.Clock.Advance(TimeSpan.FromSeconds(2));

            var segment = Assert.Single(log.Timeline.Segments);
            Assert.Equal((Quiet, PowerPlanChangeCause.Opened), (segment.PlanGuid, segment.Cause));
        }

        [Fact]
        public async Task Timeline_WithoutAPlanAtStartup_StartsAtTheFirstReadThatWorks()
        {
            using var log = new TimelineHarness() { Unreadable = true };
            await log.Timeline.StartAsync();

            log.Unreadable = false;
            await log.Manager.StartAsync();

            var segment = Assert.Single(log.Timeline.Segments);
            Assert.Equal((Balanced, PowerPlanChangeCause.Opened), (segment.PlanGuid, segment.Cause));
        }

        private static ProcessPowerPlanAssociation Rule(string program, string plan, int priority = 0) =>
            new(program, plan, program) { Id = program, Priority = priority };

        private sealed class TimelineHarness : IDisposable
        {
            private readonly Dictionary<string, string> names = new() { [Balanced] = "Balanced", [Fast] = "Fast", [Quiet] = "Quiet" };
            private readonly FakeProcessMonitorService monitor = new();
            private readonly ProcessMonitorConfiguration configuration;
            private readonly Mock<IPowerPlanService> plans = CreatePowerPlanService();
            private int nextPid = 100;

            public TimelineHarness(params ProcessPowerPlanAssociation[] rules)
            {
                this.configuration = new ProcessMonitorConfiguration
                {
                    DefaultPowerPlanGuid = string.Empty,
                    PowerPlanChangeDelayMs = 0,
                    Associations = rules.ToList(),
                };
                var associations = CreateAssociationService(this.configuration);
                this.plans.Setup(x => x.GetActivePowerPlan()).ReturnsAsync(() => this.Unreadable ? null : this.Plan(this.Active));
                this.plans.Setup(x => x.GetPowerPlanByGuidAsync(It.IsAny<string>())).Returns((string guid) => guid == Quiet && this.NameOfQuiet is { } waiting
                    ? waiting
                    : Task.FromResult<PowerPlanModel?>(this.Plan(guid)));
                this.plans.Setup(x => x.SetActivePowerPlanByGuidAsync(It.IsAny<string>(), It.IsAny<bool>()))
                    .ReturnsAsync((string guid, bool _) => !this.Refuse && this.Write(guid));
                var processes = CreateProcessService();
                this.Manager = CreateService(
                    this.monitor, associations, this.plans, CreateNotificationService(), processes,
                    CreateCoreMaskService(), CreateAffinityApplyService());
                this.Timeline = new PowerPlanTimeline(this.plans.Object, this.Manager, associations.Object, this.Clock);
            }

            public ManualTimeProvider Clock { get; } = new();

            public ProcessMonitorManagerService Manager { get; }

            public PowerPlanTimeline Timeline { get; }

            public string Active { get; set; } = Balanced;

            public bool Refuse { get; set; }

            public bool Unreadable { get; set; }

            public Task<PowerPlanModel?>? NameOfQuiet { get; set; }

            public bool NoticeWhileWriting { get; init; }

            public string DefaultPlan
            {
                init => this.configuration.DefaultPowerPlanGuid = value;
            }

            public async Task StartAsync()
            {
                // The default plan is applied at startup: begin with it in use, as on a PC already settled.
                if (this.configuration.DefaultPowerPlanGuid.Length > 0)
                {
                    this.Active = this.configuration.DefaultPowerPlanGuid;
                }

                await this.Timeline.StartAsync();
                await this.Manager.StartAsync();
            }

            /// <summary>What PowerPlanService does for every successful switch, whoever asks.</summary>
            public bool Write(string guid)
            {
                this.Clock.Advance(TimeSpan.FromSeconds(3));
                var previous = this.Plan(this.Active);
                this.Active = guid;
                if (this.NoticeWhileWriting)
                {
                    this.Notify(guid);
                }

                this.plans.Raise(x => x.PowerPlanChanged += null, this.plans.Object, new PowerPlanChangedEventArgs(previous, this.Plan(guid), "test"));
                return true;
            }

            public void Notify(string guid) => this.Timeline.NotifyActivePlan(Guid.Parse(guid));

            public Task OpenAsync(string name)
            {
                this.monitor.RunningProcesses.Add(new ProcessModel { Name = name, ProcessId = this.nextPid++ });
                return this.Manager.EvaluateCurrentProcessesAsync();
            }

            public Task CloseAsync(string name)
            {
                this.monitor.RunningProcesses.RemoveAll(process => process.Name == name);
                return this.Manager.EvaluateCurrentProcessesAsync();
            }

            public (string Plan, PowerPlanChangeCause Cause, string? Rule)[] Read() =>
                this.Timeline.Segments.Select(s => (s.PlanGuid, s.Cause, s.AssociationId)).ToArray();

            public void Dispose() => this.Manager.Dispose();

            private PowerPlanModel Plan(string guid) => new() { Guid = guid, Name = this.names[guid] };
        }
    }
}
