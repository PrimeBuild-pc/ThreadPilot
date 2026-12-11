namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;

    internal sealed class ProcessCpuUsageSampler
    {
        private readonly Dictionary<int, CpuSample> samples = new();
        private readonly object sync = new();

        internal double? Sample(
            int processId,
            DateTime? processStartTimeUtc,
            DateTime timestampUtc,
            Func<TimeSpan> readTotalProcessorTime,
            Action<Exception> onReadFailure)
        {
            ArgumentNullException.ThrowIfNull(readTotalProcessorTime);
            ArgumentNullException.ThrowIfNull(onReadFailure);

            lock (this.sync)
            {
                if (!processStartTimeUtc.HasValue)
                {
                    this.samples.Remove(processId);
                    return null;
                }

                var hasPrevious = this.samples.TryGetValue(processId, out var previous);
                if (hasPrevious && previous!.ProcessStartTimeUtc != processStartTimeUtc.Value)
                {
                    this.samples.Remove(processId);
                    hasPrevious = false;
                }

                TimeSpan totalProcessorTime;
                try
                {
                    totalProcessorTime = readTotalProcessorTime();
                }
                catch (Exception ex)
                {
                    this.samples.Remove(processId);
                    onReadFailure(ex);
                    return null;
                }

                if (!hasPrevious)
                {
                    this.samples[processId] = new CpuSample(processStartTimeUtc.Value, totalProcessorTime, timestampUtc);
                    return null;
                }

                var cpuDeltaMs = (totalProcessorTime - previous!.TotalProcessorTime).TotalMilliseconds;
                var timeDeltaMs = (timestampUtc - previous.TimestampUtc).TotalMilliseconds;
                this.samples[processId] = new CpuSample(processStartTimeUtc.Value, totalProcessorTime, timestampUtc);

                if (timeDeltaMs <= 0 || cpuDeltaMs < 0)
                {
                    return null;
                }

                var usage = (cpuDeltaMs / (timeDeltaMs * Environment.ProcessorCount)) * 100.0;
                return Math.Clamp(usage, 0, 100);
            }
        }

        internal void Invalidate(int processId)
        {
            lock (this.sync)
            {
                this.samples.Remove(processId);
            }
        }

        internal void RemoveSamplesForMissingProcesses(IReadOnlySet<int> liveProcessIds)
        {
            ArgumentNullException.ThrowIfNull(liveProcessIds);

            lock (this.sync)
            {
                foreach (var processId in new List<int>(this.samples.Keys))
                {
                    if (!liveProcessIds.Contains(processId))
                    {
                        this.samples.Remove(processId);
                    }
                }
            }
        }

        private sealed record CpuSample(DateTime ProcessStartTimeUtc, TimeSpan TotalProcessorTime, DateTime TimestampUtc);
    }
}
