namespace ThreadPilot.Core.Tests
{
    using ThreadPilot.Services;

    public class StutterAttributionTests
    {
        private const int Game = 100, Other = 200;
        private const byte Waiting = 5, Ready = 1;
        private const ulong Routine = 42;

        // 1000 ticks per second: one tick is one millisecond. Thread 1 is the game's, thread 2 another process's.
        private static CpuWaitAccumulator Create()
        {
            var trace = new CpuWaitAccumulator(Game, 1000);
            trace.Thread(1, Game);
            trace.Thread(2, Other);
            trace.Switch(0, 1, newThread: 1, oldThread: 0, Waiting);
            return trace;
        }

        // Frames of 10 ms back to back from tick 10; the given ones last 40 ms.
        private static List<CapturedFrame> Frames(int count, params int[] slow)
        {
            var frames = new List<CapturedFrame>();
            long end = 10;
            for (var i = 0; i < count; i++)
            {
                var ms = slow.Contains(i) ? 40 : 10;
                end += ms;
                frames.Add(new(end, ms));
            }

            return frames;
        }

        // The other process takes the CPU from the game for this long.
        private static void Preempt(CpuWaitAccumulator trace, long from, long ms)
        {
            trace.Switch(0, from, newThread: 2, oldThread: 1, Ready);
            trace.Switch(0, from + ms, newThread: 1, oldThread: 2, Waiting);
        }

        private static void Finish(CpuWaitAccumulator trace, long at) => trace.Switch(0, at, newThread: 0, oldThread: 1, Waiting);

        private static StutterReport Analyze(List<CapturedFrame> frames, CpuWaitAccumulator trace, long lost = 0) =>
            StutterAttribution.Analyze(frames, trace, new Dictionary<int, string> { [Other] = "other.exe" },
                _ => "driver.sys", 1000, lost)!;

        [Fact]
        public void SlowFrameWhileAnotherProcessHadTheCpu_IsNamed()
        {
            var trace = Create();
            var frames = Frames(10, slow: 5); // frame 5 spans 60-100
            Preempt(trace, 65, 30);
            Finish(trace, 1000);

            var report = Analyze(frames, trace);

            Assert.Equal((1, 1, 0, 0), (report.Slow, report.Assessed, report.GameRunning, report.GameWaiting));
            Assert.Equal(new StutterCulprit("other.exe", false, 1, 30, 0), Assert.Single(report.Culprits));
        }

        [Fact]
        public void ProcessThatRunsInNormalFramesToo_IsNotNamed()
        {
            var trace = Create();
            var frames = Frames(10, slow: 9); // nine normal frames from 10 to 100, the slow one 100-140
            for (var at = 11; at < 100; at += 10) Preempt(trace, at, 8);
            Preempt(trace, 101, 8);
            Finish(trace, 1000);

            Assert.Empty(Analyze(frames, trace).Culprits);
        }

        [Fact]
        public void SlowFrameWithNothingTakingTheCpu_SaysWhetherTheGameRanOrWaited()
        {
            var running = Create();
            Finish(running, 1000);
            Assert.Equal(1, Analyze(Frames(10, slow: 5), running).GameRunning);

            var waiting = Create();
            waiting.Switch(0, 62, newThread: 0, oldThread: 1, Waiting); // blocked for the whole slow frame
            waiting.Switch(0, 99, newThread: 1, oldThread: 0, Waiting);
            Finish(waiting, 1000);
            Assert.Equal(1, Analyze(Frames(10, slow: 5), waiting).GameWaiting);
        }

        [Fact]
        public void InterruptOnTheGamesCpu_IsNamedAsADriver()
        {
            var trace = Create();
            trace.Interrupt(0, 70, 80, Routine);
            trace.Interrupt(1, 70, 90, Routine); // no game thread on that CPU
            Finish(trace, 1000);

            Assert.Equal(new StutterCulprit("driver.sys", true, 1, 10, 0), Assert.Single(Analyze(Frames(10, slow: 5), trace).Culprits));
        }

        [Fact]
        public void GameRunTime_IsSummedByMillisecondWithoutKeepingEverySwitch()
        {
            var trace = new CpuWaitAccumulator(Game, 10_000); // 10 ticks per millisecond
            trace.Thread(1, Game);
            trace.Switch(0, 100, newThread: 1, oldThread: 0, Waiting);
            Finish(trace, 135);

            Assert.Equal((1, 35L), Assert.Single(trace.RunTotals()));
            Assert.Equal(10, trace.Ran(1, 110, 120));
            Assert.Equal(5, trace.Ran(1, 130, 200));
            Assert.Equal(0, trace.Ran(1, 200, 300));
            Assert.False(trace.Truncated);
        }

        [Fact]
        public void LostEvents_NameNothing()
        {
            var trace = Create();
            Preempt(trace, 65, 30);
            Finish(trace, 1000);

            var report = Analyze(Frames(10, slow: 5), trace, lost: 1);

            Assert.Empty(report.Culprits);
            Assert.Equal((1, 0, 0), (report.Slow, report.Assessed, report.GameWaiting));
        }

        [Fact]
        public void Description_NamesTheCulpritAndSaysItIsNotProof()
        {
            var report = new StutterReport(100, 30, 30, 20, [new("x.exe", false, 12, 80, 0.01)], 3, 15, 0);

            var lines = StutterAttribution.Describe(report, (key, args) => $"{key} {string.Join('|', args)}");

            Assert.Equal(
                [
                    "CaptureComparison_StutterCount 30|20|100",
                    "CaptureComparison_StutterProcess x.exe|12|30|80|1",
                    "CaptureComparison_StutterRunning 3",
                    "CaptureComparison_StutterWaiting 15",
                    "CaptureComparison_StutterCaveat ",
                ],
                lines);
        }
    }
}
