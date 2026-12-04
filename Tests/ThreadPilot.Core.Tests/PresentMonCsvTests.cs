namespace ThreadPilot.Core.Tests;

using ThreadPilot.Services;

public class PresentMonCsvTests
{
    [Fact]
    public void RepeatabilityRequiresIndependentPairsAndSeparatedRanges()
    {
        static CaptureResult Run(int pid, double p99) => new(new("game.exe", pid, "1"), 3000, 0, 40, 13, p99, 2, [p99]);
        var runs = new CapturePairs();
        var a = Run(1, 26);
        var b = Run(2, 20);
        runs.Add(a, b);
        Assert.Throws<InvalidOperationException>(() => runs.Add(b, a));
        Assert.Throws<InvalidOperationException>(() => runs.Add(a with { Seconds = 1 }, Run(9, 21)));
        runs.Add(Run(3, 24), Run(4, 19));
        Assert.False(runs.Supported);
        Assert.Equal("B", runs.Add(Run(5, 25), Run(6, 21)).Winner);
        Assert.True(runs.Supported);
        runs.Add(Run(7, 20), Run(8, 22));
        Assert.False(runs.Supported);
        runs.Clear();
        Assert.Null(runs.Game);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(100000)]
    public void ImportSeparatesStreamsAndPreservesPeaks(int count)
    {
        var path = Path.GetTempFileName();
        try
        {
            using (var writer = File.CreateText(path))
            {
                writer.WriteLine("Application,ProcessID,SwapChainAddress,msBetweenPresents,Dropped");
                for (int i = 0; i < count; i++) writer.WriteLine("\"game, one\",2,0x1,10,0");
                writer.WriteLine("\"game, one\",2,0x1,200,1");
                writer.WriteLine("\"game, one\",2,0x2,20,0");
            }

            var groups = PresentMonCsv.Read(path, default);
            Assert.Equal(2, groups.Length);
            var a = groups.Single(g => g.Stream.Chain == "0x1");
            Assert.Equal(10, a.Median);
            Assert.Equal(200, a.Peaks.Max());
            Assert.Equal(1, a.Dropped);
            Assert.InRange(a.Peaks.Length, 1, 240);
            Assert.Throws<InvalidOperationException>(() => new CapturePairs().Add(groups[0] with { Seconds = 40 }, groups[1] with { Seconds = 40 }));
            var again = PresentMonCsv.Read(path, default);
            Assert.Throws<InvalidOperationException>(() => new CapturePairs().Add(groups[0] with { Seconds = 40 }, again.Single(g => g.Stream != groups[0].Stream) with { Seconds = 40 }));
            Assert.Throws<OperationCanceledException>(() => PresentMonCsv.Read(path, new CancellationToken(true)));
            File.AppendAllText(path, "bad,row");
            Assert.Throws<InvalidDataException>(() => PresentMonCsv.Read(path, default));
        }
        finally { File.Delete(path); }
    }
}
