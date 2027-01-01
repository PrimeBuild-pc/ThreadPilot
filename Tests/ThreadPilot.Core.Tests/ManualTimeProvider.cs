namespace ThreadPilot.Core.Tests
{
    /// <summary>A clock that moves only when a test says so; its one-shot timers run while it is advanced.</summary>
    internal sealed class ManualTimeProvider : TimeProvider
    {
        private readonly List<ManualTimer> timers = new();
        private DateTimeOffset now = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => this.now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, () => callback(state));
            this.timers.Add(timer);
            timer.Change(dueTime, period);
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            this.now += by;
            foreach (var timer in this.timers.Where(t => t.Due <= this.now).ToList())
            {
                timer.Due = null;
                timer.Run();
            }
        }

        private sealed class ManualTimer(ManualTimeProvider clock, Action run) : ITimer
        {
            public DateTimeOffset? Due { get; set; }

            public Action Run { get; } = run;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                this.Due = dueTime == Timeout.InfiniteTimeSpan ? null : clock.now + dueTime;
                return true;
            }

            public void Dispose()
            {
                this.Due = null;
                clock.timers.Remove(this);
            }

            public ValueTask DisposeAsync()
            {
                this.Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
