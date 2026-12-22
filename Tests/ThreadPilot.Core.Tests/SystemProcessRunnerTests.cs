namespace ThreadPilot.Core.Tests;

using System.Diagnostics;
using ThreadPilot.Services;

public sealed class SystemProcessRunnerTests
{
    private static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");

    [Fact]
    public async Task ReturnsExitCodeAndOutput()
    {
        var result = await new SystemProcessRunner().RunAsync(Cmd, ["/c", "echo hello&exit 3"], TimeSpan.FromSeconds(30));

        Assert.Equal(3, result.ExitCode);
        Assert.Contains("hello", result.StandardOutput);
    }

    [Fact]
    public async Task ChildHoldingTheOutputDoesNotBlockPastTheTimeout()
    {
        var watch = Stopwatch.StartNew();
        var result = await new SystemProcessRunner().RunAsync(Cmd, ["/c", "start /b ping -n 20 127.0.0.1"], TimeSpan.FromSeconds(2));

        Assert.Equal(0, result.ExitCode);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(12), $"Took {watch.Elapsed}");
    }

    [Fact]
    public async Task ReportsATimeout()
    {
        var watch = Stopwatch.StartNew();
        var result = await new SystemProcessRunner().RunAsync(Cmd, ["/c", "ping -n 20 127.0.0.1"], TimeSpan.FromSeconds(1));

        Assert.Equal(-1, result.ExitCode);
        Assert.Contains("timeout", result.StandardError);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(12), $"Took {watch.Elapsed}");
    }
}
