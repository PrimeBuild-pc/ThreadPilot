/*
 * ThreadPilot - persistent process rule models.
 */
namespace ThreadPilot.Models
{
    using System;
    using System.Diagnostics;

    public sealed record PersistentProcessRule
    {
        public const int DefaultAffinityVerificationDelaySeconds = 90;
        public const int MinAffinityVerificationDelaySeconds = 1;
        public const int MaxAffinityVerificationDelaySeconds = 3600;

        public string Id { get; init; } = Guid.NewGuid().ToString("N");

        public string Name { get; init; } = string.Empty;

        public bool IsEnabled { get; init; }

        /// <summary>One rule for every recognized game; ProcessName and ExecutablePath are then unused.</summary>
        public bool AppliesToAllGames { get; init; }

        public string? ProcessName { get; init; }

        public string? ExecutablePath { get; init; }

        /// <summary>Optional "#RRGGBB" tag for the processes this rule matches.</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? Color { get; init; }

        public CpuSelection? CpuSelection { get; init; }

        public long? LegacyAffinityMask { get; init; }

        public CpuAssignmentMode CpuAssignmentMode { get; init; } = CpuAssignmentMode.Automatic;

        public ProcessPriorityClass? Priority { get; init; }

        public ProcessMemoryPriority? MemoryPriority { get; init; }

        public ProcessIoPriority? IoPriority { get; init; }

        public ProcessEfficiencyMode? EfficiencyMode { get; init; }

        public bool ApplyAffinityOnStart { get; init; }

        /// <summary>Check the applied hard affinity mask once and restore it if the process changed it.</summary>
        public bool VerifyAffinityAfterStart { get; init; } = true;

        /// <summary>Seconds from process creation to the one-time affinity check.</summary>
        public int AffinityVerificationDelaySeconds { get; init; } = DefaultAffinityVerificationDelaySeconds;

        public bool ApplyPriorityOnStart { get; init; }

        public bool ApplyMemoryPriorityOnStart { get; init; }

        public bool ApplyIoPriorityOnStart { get; init; }

        public bool ApplyEfficiencyModeOnStart { get; init; }

        public bool PreventSystemSleepWhileRunning { get; init; }

        /// <summary>
        /// Opt-in: Windows applies the CPU and I/O priority itself (IFEO PerfOptions) to every program with this
        /// executable name, also when ThreadPilot is closed.
        /// </summary>
        public bool ApplyPriorityViaWindows { get; init; }

        /// <summary>When set, Priority is written only under sustained CPU load, never at process start.</summary>
        public CpuLoadCondition? CpuLoad { get; init; }

        public DateTime CreatedAt { get; init; } = DateTime.UtcNow;

        public DateTime UpdatedAt { get; init; } = DateTime.UtcNow;

        public string? Description { get; init; }
    }

    /// <summary>Sustained CPU load of one process, as a share of all logical processors.</summary>
    public sealed record CpuLoadCondition
    {
        public const int DefaultSeconds = 60;
        public const int MinSeconds = 10;
        public const int MaxSeconds = 3600;

        public int AbovePercent { get; init; }

        /// <summary>How long the load stays at or above the threshold to apply, and below it to restore.</summary>
        public int Seconds { get; init; } = DefaultSeconds;

        /// <summary>Only record when the rule would act. Writing is the opt-in.</summary>
        public bool PreviewOnly { get; init; } = true;
    }

    public sealed record PersistentRuleApplyResult
    {
        public bool Success { get; init; }

        public string RuleId { get; init; } = string.Empty;

        public int ProcessId { get; init; }

        public string ProcessName { get; init; } = string.Empty;

        public bool AffinityApplied { get; init; }

        public bool PriorityApplied { get; init; }

        public ProcessPriorityClass? RequestedPriority { get; init; }

        public ProcessPriorityClass? ObservedPriority { get; init; }

        public bool PriorityVerified { get; init; }

        public bool PriorityVerificationUnavailable { get; init; }

        public string? PriorityVerificationPhase { get; init; }

        public bool MemoryPriorityApplied { get; init; }

        public bool IoPriorityApplied { get; init; }

        public bool EfficiencyModeApplied { get; init; }

        public bool PreventSleepApplied { get; init; }

        public string? ErrorCode { get; init; }

        public string UserMessage { get; init; } = string.Empty;

        public string TechnicalMessage { get; init; } = string.Empty;

        public bool IsAccessDenied { get; init; }

        public bool IsAntiCheatLikely { get; init; }

        public bool IsProcessExited { get; init; }
    }
}
