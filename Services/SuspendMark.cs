namespace ThreadPilot.Services;

using System.Runtime.InteropServices;

/// <summary>Tells whether the PC slept or hibernated since a point in time.</summary>
internal readonly record struct SuspendMark(long ElapsedMs, ulong Awake100Ns)
{
    // The tick count includes the time asleep, the unbiased interrupt time does not.
    internal static SuspendMark Now()
    {
        QueryUnbiasedInterruptTime(out var awake);
        return new(Environment.TickCount64, awake);
    }

    internal bool Slept => SleptBetween(this, Now());

    internal static bool SleptBetween(SuspendMark from, SuspendMark to) =>
        to.ElapsedMs - from.ElapsedMs - (long)((to.Awake100Ns - from.Awake100Ns) / TimeSpan.TicksPerMillisecond) > 1000;

    [DllImport("kernel32.dll")]
    private static extern bool QueryUnbiasedInterruptTime(out ulong time);
}
