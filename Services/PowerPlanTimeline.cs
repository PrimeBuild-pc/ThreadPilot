namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;

    public enum PowerPlanChangeCause
    {
        Opened,
        Rule,
        NoRule,
        User,
        External,
    }

    /// <summary>A stretch of time with one plan, decided by one thing; <see cref="End"/> is null for the one going on.</summary>
    public sealed record PowerPlanSegment(
        string PlanGuid, string PlanName, DateTimeOffset Start, DateTimeOffset? End, PowerPlanChangeCause Cause, string? ProgramName, string? AssociationId);

    /// <summary>
    /// The power plan changes since ThreadPilot started, in memory. The plan was chosen by hand when the last segment's
    /// cause is <see cref="PowerPlanChangeCause.User"/> or <see cref="PowerPlanChangeCause.External"/>.
    /// </summary>
    public interface IPowerPlanTimeline
    {
        DateTimeOffset StartedAt { get; }

        /// <summary>Gets a copy of the segments, oldest first.</summary>
        IReadOnlyList<PowerPlanSegment> Segments { get; }

        /// <summary>Raised on any thread.</summary>
        event EventHandler? Changed;

        Task StartAsync();

        /// <summary>Windows says this plan is active now.</summary>
        void NotifyActivePlan(Guid plan);
    }

    public sealed class PowerPlanTimeline : IPowerPlanTimeline, IDisposable
    {
        private const int MaxSegments = 500;

        // How long one of our own writes has to announce itself before a notice from Windows counts as someone else's.
        private static readonly TimeSpan NoticeGrace = TimeSpan.FromSeconds(1);

        // A write slower than that still takes back the segment the notice opened.
        private static readonly TimeSpan LateWrite = TimeSpan.FromSeconds(10);

        private readonly IPowerPlanService powerPlanService;
        private readonly IProcessMonitorManagerService monitor;
        private readonly IProcessPowerPlanAssociationService associationService;
        private readonly TimeProvider timeProvider;
        private readonly ILogger<PowerPlanTimeline>? logger;
        private readonly object gate = new();
        private readonly List<PowerPlanSegment> segments = new();

        // A plan the rules wrote, waiting for the decision that tells which rule.
        private (string Guid, string Name)? ruleWrite;

        // A notice from Windows that none of our writes has claimed yet.
        private (string Guid, DateTimeOffset At)? notice;
        private ITimer? noticeTimer;
        private bool started;

        // Decisions in the order they came, and the last one logged: one still waiting must not follow a newer one.
        private long decisions;
        private long logged;

        public PowerPlanTimeline(
            IPowerPlanService powerPlanService,
            IProcessMonitorManagerService monitor,
            IProcessPowerPlanAssociationService associationService,
            TimeProvider timeProvider,
            ILogger<PowerPlanTimeline>? logger = null)
        {
            this.powerPlanService = powerPlanService;
            this.monitor = monitor;
            this.associationService = associationService;
            this.timeProvider = timeProvider;
            this.logger = logger;
            this.StartedAt = timeProvider.GetUtcNow();
        }

        public event EventHandler? Changed;

        public DateTimeOffset StartedAt { get; private set; }

        public IReadOnlyList<PowerPlanSegment> Segments
        {
            get
            {
                lock (this.gate)
                {
                    return this.segments.ToArray();
                }
            }
        }

        public async Task StartAsync()
        {
            lock (this.gate)
            {
                if (this.started)
                {
                    return;
                }

                this.started = true;
                this.StartedAt = this.timeProvider.GetUtcNow();
                this.powerPlanService.PowerPlanChanged += this.OnPowerPlanChanged;
                this.monitor.DecisionChanged += this.OnDecisionChanged;
            }

            await this.OpenAsync(this.StartedAt).ConfigureAwait(false);
        }

        public void NotifyActivePlan(Guid plan)
        {
            var guid = plan.ToString("D");
            lock (this.gate)
            {
                if (this.IsCurrent(guid) || Same(guid, this.ruleWrite?.Guid))
                {
                    this.DropNotice();
                    return;
                }

                this.notice = (guid, this.timeProvider.GetUtcNow());
                this.noticeTimer?.Dispose();
                this.noticeTimer = this.timeProvider.CreateTimer(
                    _ => TaskSafety.FireAndForget(this.CommitNoticeAsync(), ex => this.logger?.LogWarning(ex, "Power plan change not logged")),
                    null,
                    NoticeGrace,
                    Timeout.InfiniteTimeSpan);
            }
        }

        public void Dispose()
        {
            this.powerPlanService.PowerPlanChanged -= this.OnPowerPlanChanged;
            this.monitor.DecisionChanged -= this.OnDecisionChanged;
            lock (this.gate)
            {
                this.DropNotice();
            }
        }

        private static bool Same(string left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

        private void OnPowerPlanChanged(object? sender, PowerPlanChangedEventArgs e)
        {
            if (e.NewPowerPlan is not { } plan)
            {
                return;
            }

            var changed = false;
            lock (this.gate)
            {
                this.DropNotice();
                if (ProcessMonitorManagerService.IsWritingPlan)
                {
                    this.ruleWrite = (plan.Guid, plan.Name);
                }
                else
                {
                    // Choosing the plan already in use changes nothing.
                    changed = this.TakeBackExternal(plan.Guid, PowerPlanChangeCause.User, null, null)
                        || (!(this.segments.Count > 0 && Same(plan.Guid, this.segments[^1].PlanGuid))
                            && this.Append(plan.Guid, plan.Name, PowerPlanChangeCause.User, null, null));
                }
            }

            if (changed)
            {
                this.OnChanged();
            }
        }

        private void OnDecisionChanged(object? sender, EventArgs e)
        {
            var decision = this.monitor.LastDecision;
            long order;
            bool unwritten;
            var changed = false;
            lock (this.gate)
            {
                // Read and cleared together: a write belongs to the decision that follows it, not to a later one.
                var written = this.ruleWrite;
                this.ruleWrite = null;
                if (decision == null)
                {
                    return;
                }

                order = ++this.decisions;
                unwritten = written == null;
                if (!unwritten)
                {
                    this.logged = order;
                    changed = this.Record(decision, written);
                }
            }

            if (unwritten)
            {
                TaskSafety.FireAndForget(
                    this.RecordUnwrittenAsync(decision, order), ex => this.logger?.LogWarning(ex, "Power plan change not logged"));
            }
            else if (changed)
            {
                this.OnChanged();
            }
        }

        // A notice still waiting was not our write: it came before this decision.
        private async Task RecordUnwrittenAsync(PowerPlanDecision decision, long order)
        {
            await this.CommitNoticeAsync().ConfigureAwait(false);
            await this.OpenAsync(this.timeProvider.GetUtcNow()).ConfigureAwait(false);
            bool changed;
            lock (this.gate)
            {
                if (order < this.logged)
                {
                    return;
                }

                this.logged = order;
                changed = this.Record(decision, null);
            }

            if (changed)
            {
                this.OnChanged();
            }
        }

        /// <summary>Starts the log with the plan in use; does nothing once it has started, or if Windows does not say.</summary>
        private async Task OpenAsync(DateTimeOffset at)
        {
            lock (this.gate)
            {
                if (this.segments.Count > 0)
                {
                    return;
                }
            }

            var active = await this.powerPlanService.GetActivePowerPlan().ConfigureAwait(false);
            lock (this.gate)
            {
                // A change reported while reading is newer than what was read.
                if (active == null || this.segments.Count > 0)
                {
                    return;
                }

                this.Append(active.Guid, active.Name, PowerPlanChangeCause.Opened, null, null, at);
            }

            this.OnChanged();
        }

        // Call with the gate held.
        private bool Record(PowerPlanDecision decision, (string Guid, string Name)? written)
        {
            var cause = decision.AssociationId == null ? PowerPlanChangeCause.NoRule : PowerPlanChangeCause.Rule;
            var program = decision.AssociationId == null ? null : decision.ProgramName;
            if (written is { } plan)
            {
                return this.TakeBackExternal(plan.Guid, cause, program, decision.AssociationId)
                    || this.Append(plan.Guid, plan.Name, cause, program, decision.AssociationId);
            }

            if (this.segments.Count == 0)
            {
                return false;
            }

            var last = this.segments[^1];

            // With no rule and no default plan there is nothing to decide: a plan chosen by hand stays the user's.
            if (last.Cause is PowerPlanChangeCause.User or PowerPlanChangeCause.External
                && decision.AssociationId == null
                && string.IsNullOrEmpty(this.associationService.Configuration.DefaultPowerPlanGuid))
            {
                return false;
            }

            return this.Append(last.PlanGuid, last.PlanName, cause, program, decision.AssociationId);
        }

        private async Task CommitNoticeAsync()
        {
            (string Guid, DateTimeOffset At) pending;
            lock (this.gate)
            {
                if (this.notice is not { } current)
                {
                    return;
                }

                pending = current;
            }

            var plan = await this.powerPlanService.GetPowerPlanByGuidAsync(pending.Guid).ConfigureAwait(false);
            bool changed;
            lock (this.gate)
            {
                // One of our writes, or a later notice, may have arrived while the name was being read.
                if (this.notice != pending)
                {
                    return;
                }

                this.DropNotice();

                // Windows also announces the plan already in use, as when the app starts watching.
                changed = !this.IsCurrent(pending.Guid)
                    && this.Append(
                        pending.Guid,
                        plan?.Name ?? pending.Guid,
                        this.segments.Count == 0 ? PowerPlanChangeCause.Opened : PowerPlanChangeCause.External,
                        null,
                        null,
                        pending.At);
            }

            if (changed)
            {
                this.OnChanged();
            }
        }

        private bool IsCurrent(string planGuid) => this.segments.Count > 0 && Same(planGuid, this.segments[^1].PlanGuid);

        private void DropNotice()
        {
            this.notice = null;
            this.noticeTimer?.Dispose();
            this.noticeTimer = null;
        }

        private bool TakeBackExternal(string planGuid, PowerPlanChangeCause cause, string? program, string? associationId)
        {
            if (this.segments.Count == 0 || this.segments[^1] is not { Cause: PowerPlanChangeCause.External } last
                || !Same(planGuid, last.PlanGuid) || this.timeProvider.GetUtcNow() - last.Start > LateWrite)
            {
                return false;
            }

            this.segments[^1] = last with { Cause = cause, ProgramName = program, AssociationId = associationId };
            return true;
        }

        /// <summary>Starts a segment when the plan or what decides it changes; false when neither does.</summary>
        private bool Append(
            string planGuid, string planName, PowerPlanChangeCause cause, string? program, string? associationId, DateTimeOffset? at = null)
        {
            var start = at ?? this.timeProvider.GetUtcNow();
            if (this.segments.Count > 0)
            {
                var last = this.segments[^1];
                if (Same(planGuid, last.PlanGuid)
                    && ((last.Cause == cause && last.AssociationId == associationId)
                        || (last.Cause == PowerPlanChangeCause.Opened && cause == PowerPlanChangeCause.NoRule)))
                {
                    return false;
                }

                this.segments[^1] = last with { End = start };
            }

            this.segments.Add(new PowerPlanSegment(planGuid, planName, start, null, cause, program, associationId));
            if (this.segments.Count > MaxSegments)
            {
                this.segments.RemoveAt(0);
            }

            return true;
        }

        private void OnChanged() => this.Changed?.Invoke(this, EventArgs.Empty);
    }
}
