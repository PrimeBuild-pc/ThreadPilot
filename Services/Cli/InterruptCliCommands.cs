namespace ThreadPilot.Services.Cli
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading.Tasks;
    using ThreadPilot.Models;

    public sealed record InterruptDeviceDto(
        string InstanceId,
        string Name,
        string Class,
        bool Working,
        bool MsiCapable,
        bool MsiEnabled,
        int? MessageLimit,
        int Policy,
        string? Affinity,
        bool HdAudio,
        bool AudioInUse,
        bool? Connected,
        string? HardwareInterrupts,
        int? HardwareMaxMessages);

    public sealed record LatencyDto(
        double Seconds,
        IReadOnlyList<CpuInterruptLoad> Cpus,
        InterruptHotCore? HotCore,
        IReadOnlyList<InterruptDeviceDto> Devices,
        IReadOnlyList<NetworkRssInfo> Network);

    /// <summary>The "latency" command: per-CPU driver load, PCI interrupt settings and RSS, read only.</summary>
    public static class InterruptCliCommands
    {
        public static void Register(CliCommandDispatcher dispatcher, IInterruptDiagnosticsService diagnostics)
        {
            dispatcher.Register("latency.show", CliAccess.Read, async (args, ct) =>
            {
                // Interrupt and DPC time advance in clock ticks (15.6 ms): 1 s gives 1.6% steps per CPU, 2 s halves them.
                var seconds = CliArgs.Int(args, "seconds", 1, 10) ?? 2;
                var devices = diagnostics.GetDevicesAsync(ct);
                var network = diagnostics.GetNetworkRssAsync(ct);
                var loads = await diagnostics.SampleLoadAsync(TimeSpan.FromSeconds(seconds), ct).ConfigureAwait(false);
                return new LatencyDto(
                    seconds,
                    loads.Select(l => l with
                    {
                        BusyPercent = Math.Round(l.BusyPercent, 1),
                        InterruptDpcPercent = Math.Round(l.InterruptDpcPercent, 2),
                        InterruptsPerSecond = Math.Round(l.InterruptsPerSecond),
                    }).ToList(),
                    InterruptPolicy.FindHotCore(loads) is { } hot
                        ? new InterruptHotCore(hot.Cpu, Math.Round(hot.InterruptDpcPercent, 2), Math.Round(hot.AverageInterruptDpcPercent, 2))
                        : null,
                    (await devices.ConfigureAwait(false)).Select(Device).ToList(),
                    await network.ConfigureAwait(false));
            });
        }

        internal static InterruptDeviceDto Device(InterruptDevice d) => new(
            d.InstanceId,
            d.Name,
            d.DeviceClass,
            d.Working,
            d.MsiCapable,
            d.MsiEnabled,
            d.MessageLimit,
            d.Policy,
            d.AffinityMask == 0 ? null : ProcessCliCommands.Hex(unchecked((long)d.AffinityMask)),
            d.IsHdAudio,
            d.AudioInUse,
            d.NetConnected,
            d.HardwareSupport?.ToString(),
            d.HardwareMaxMessages);
    }
}
