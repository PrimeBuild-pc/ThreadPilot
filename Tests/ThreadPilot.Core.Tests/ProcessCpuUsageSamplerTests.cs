namespace ThreadPilot.Core.Tests
{
    using System;
    using System.Collections.Generic;
    using ThreadPilot.Services;

    public sealed class ProcessCpuUsageSamplerTests
    {
        private static readonly DateTime ProcessStartTimeUtc = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime TimestampUtc = new(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void Sample_FirstValueIsUnavailable_AndMeasuredZeroRemainsZero()
        {
            var sampler = new ProcessCpuUsageSampler();

            var firstSample = sampler.Sample(42, ProcessStartTimeUtc, TimestampUtc, () => TimeSpan.FromSeconds(2), _ => { });
            var zeroUsage = sampler.Sample(42, ProcessStartTimeUtc, TimestampUtc.AddSeconds(1), () => TimeSpan.FromSeconds(2), _ => { });

            Assert.Null(firstSample);
            Assert.Equal(0d, zeroUsage!.Value);
        }

        [Fact]
        public void Sample_AccessDeniedReadInvalidatesBaseline_AndRecoveryRequiresFreshInterval()
        {
            var sampler = new ProcessCpuUsageSampler();
            sampler.Sample(42, ProcessStartTimeUtc, TimestampUtc, () => TimeSpan.FromSeconds(1), _ => { });
            Exception? reportedFailure = null;

            var failedSample = sampler.Sample(
                42,
                ProcessStartTimeUtc,
                TimestampUtc.AddSeconds(1),
                () => throw new UnauthorizedAccessException("Access denied"),
                ex => reportedFailure = ex);
            var firstSuccessfulReadAfterFailure = sampler.Sample(
                42,
                ProcessStartTimeUtc,
                TimestampUtc.AddSeconds(2),
                () => TimeSpan.FromSeconds(2),
                _ => { });
            var recoveredSample = sampler.Sample(
                42,
                ProcessStartTimeUtc,
                TimestampUtc.AddSeconds(3),
                () => TimeSpan.FromSeconds(2.5),
                _ => { });

            Assert.Null(failedSample);
            Assert.IsType<UnauthorizedAccessException>(reportedFailure);
            Assert.Null(firstSuccessfulReadAfterFailure);
            Assert.Equal(50d / Environment.ProcessorCount, recoveredSample!.Value, precision: 8);
        }

        [Fact]
        public void Sample_TerminatedProcessReadIsUnavailable()
        {
            var sampler = new ProcessCpuUsageSampler();
            sampler.Sample(42, ProcessStartTimeUtc, TimestampUtc, () => TimeSpan.FromSeconds(1), _ => { });

            var usage = sampler.Sample(
                42,
                ProcessStartTimeUtc,
                TimestampUtc.AddSeconds(1),
                () => throw new InvalidOperationException("Process has exited"),
                _ => { });
            var firstSampleAfterTermination = sampler.Sample(
                42,
                ProcessStartTimeUtc,
                TimestampUtc.AddSeconds(2),
                () => TimeSpan.FromSeconds(2),
                _ => { });

            Assert.Null(usage);
            Assert.Null(firstSampleAfterTermination);
        }

        [Fact]
        public void Sample_PidReuseStartsANewMeasurementInterval()
        {
            var sampler = new ProcessCpuUsageSampler();
            var replacementStartTime = ProcessStartTimeUtc.AddMinutes(1);
            sampler.Sample(42, ProcessStartTimeUtc, TimestampUtc, () => TimeSpan.FromHours(1), _ => { });

            var replacementFirstSample = sampler.Sample(
                42,
                replacementStartTime,
                TimestampUtc.AddSeconds(1),
                () => TimeSpan.FromMilliseconds(10),
                _ => { });
            var replacementMeasuredUsage = sampler.Sample(
                42,
                replacementStartTime,
                TimestampUtc.AddSeconds(2),
                () => TimeSpan.FromMilliseconds(1010),
                _ => { });

            Assert.Null(replacementFirstSample);
            Assert.Equal(100d / Environment.ProcessorCount, replacementMeasuredUsage!.Value, precision: 8);
        }

        [Fact]
        public void Sample_MissingProcessIdentityInvalidatesThePreviousSample()
        {
            var sampler = new ProcessCpuUsageSampler();
            sampler.Sample(42, ProcessStartTimeUtc, TimestampUtc, () => TimeSpan.FromSeconds(1), _ => { });

            var unavailable = sampler.Sample(42, null, TimestampUtc.AddSeconds(1), () => TimeSpan.FromSeconds(2), _ => { });
            var firstAfterIdentityReturns = sampler.Sample(
                42,
                ProcessStartTimeUtc,
                TimestampUtc.AddSeconds(2),
                () => TimeSpan.FromSeconds(2),
                _ => { });

            Assert.Null(unavailable);
            Assert.Null(firstAfterIdentityReturns);
        }

        [Fact]
        public void Sample_InvalidTimestampAndNegativeCpuDeltaDoNotProduceUsage()
        {
            var sampler = new ProcessCpuUsageSampler();
            sampler.Sample(42, ProcessStartTimeUtc, TimestampUtc, () => TimeSpan.FromSeconds(1), _ => { });

            var zeroInterval = sampler.Sample(
                42,
                ProcessStartTimeUtc,
                TimestampUtc,
                () => TimeSpan.FromSeconds(2),
                _ => { });
            var afterZeroInterval = sampler.Sample(
                42,
                ProcessStartTimeUtc,
                TimestampUtc.AddSeconds(1),
                () => TimeSpan.FromSeconds(3),
                _ => { });
            var negativeCpuDelta = sampler.Sample(
                42,
                ProcessStartTimeUtc,
                TimestampUtc.AddSeconds(2),
                () => TimeSpan.FromSeconds(2.5),
                _ => { });
            var afterNegativeCpuDelta = sampler.Sample(
                42,
                ProcessStartTimeUtc,
                TimestampUtc.AddSeconds(3),
                () => TimeSpan.FromSeconds(3.5),
                _ => { });

            Assert.Null(zeroInterval);
            Assert.Equal(100d / Environment.ProcessorCount, afterZeroInterval!.Value, precision: 8);
            Assert.Null(negativeCpuDelta);
            Assert.Equal(100d / Environment.ProcessorCount, afterNegativeCpuDelta!.Value, precision: 8);
        }

        [Fact]
        public void RemoveSamplesForMissingProcesses_ReclaimsTerminatedProcessSamples()
        {
            var sampler = new ProcessCpuUsageSampler();
            sampler.Sample(42, ProcessStartTimeUtc, TimestampUtc, () => TimeSpan.FromSeconds(1), _ => { });

            sampler.RemoveSamplesForMissingProcesses(new HashSet<int>());

            var firstSampleAfterPrune = sampler.Sample(
                42,
                ProcessStartTimeUtc,
                TimestampUtc.AddSeconds(1),
                () => TimeSpan.FromSeconds(2),
                _ => { });

            Assert.Null(firstSampleAfterPrune);
        }

        [Fact]
        public void Sample_SmallPositiveUsageRemainsPositive()
        {
            var sampler = new ProcessCpuUsageSampler();
            var cpuDeltaMs = 0.02 / 100 * 1000 * Environment.ProcessorCount;
            sampler.Sample(42, ProcessStartTimeUtc, TimestampUtc, () => TimeSpan.Zero, _ => { });

            var usage = sampler.Sample(
                42,
                ProcessStartTimeUtc,
                TimestampUtc.AddSeconds(1),
                () => TimeSpan.FromMilliseconds(cpuDeltaMs),
                _ => { });

            Assert.NotNull(usage);
            Assert.InRange(usage.Value, 0.019, 0.021);
        }
    }
}
