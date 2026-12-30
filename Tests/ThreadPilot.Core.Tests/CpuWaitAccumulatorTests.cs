namespace ThreadPilot.Core.Tests
{
    using ThreadPilot.Services;

    public class CpuWaitAccumulatorTests
    {
        private const int Game = 100, Other = 200;
        private const byte Waiting = 5, Ready = 1;

        // 1000 ticks per second: one tick is one millisecond. Threads 1 (game) and 2 (other).
        private static CpuWaitAccumulator Create()
        {
            var accumulator = new CpuWaitAccumulator(Game, 1000);
            accumulator.Thread(1, Game);
            accumulator.Thread(2, Other);
            return accumulator;
        }

        private static ProcessWait[] Top(CpuWaitAccumulator accumulator) =>
            accumulator.Top(new Dictionary<int, string> { [Other] = "other.exe" }, 5);

        [Fact]
        public void PreemptedGameThread_CountsTheTimeTheOtherProcessRan()
        {
            var accumulator = Create();
            accumulator.Switch(0, 10, newThread: 1, oldThread: 0, Waiting);
            accumulator.Switch(0, 20, newThread: 2, oldThread: 1, Ready);   // preempted at 20
            accumulator.Switch(0, 50, newThread: 1, oldThread: 2, Waiting); // runs again at 50

            Assert.Equal(new ProcessWait("other.exe", 30), Assert.Single(Top(accumulator)));
        }

        [Fact]
        public void WokenGameThread_CountsOnlyFromTheWakeUp()
        {
            var accumulator = Create();
            accumulator.Switch(0, 10, newThread: 2, oldThread: 0, Waiting);
            accumulator.Ready(25, 1);
            accumulator.Switch(0, 40, newThread: 1, oldThread: 2, Waiting);

            Assert.Equal(15, Assert.Single(Top(accumulator)).Ms);
        }

        [Fact]
        public void GameThreadThatGaveUpTheCpu_IsNotWaitingForIt()
        {
            var accumulator = Create();
            accumulator.Switch(0, 10, newThread: 1, oldThread: 0, Waiting);
            accumulator.Switch(0, 20, newThread: 2, oldThread: 1, Waiting);
            accumulator.Switch(0, 50, newThread: 1, oldThread: 2, Waiting);

            Assert.Empty(Top(accumulator));
        }
    }
}
