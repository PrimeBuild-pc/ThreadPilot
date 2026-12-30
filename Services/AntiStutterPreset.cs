namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Microsoft.Win32;
    using ThreadPilot.Models;

    /// <summary>The two ready-made power plans of issue #217. They are only ever written to a copy of the active plan.</summary>
    public static class AntiStutterPreset
    {
        public const string PlanName = "ThreadPilot Anti-stutter";
        public const string CStatesOffPlanName = "ThreadPilot Anti-stutter (C-States off)";

        public static readonly Guid ProcessorSubgroup = new("54533251-82be-4824-96c1-47b60b740d00");
        public static readonly Guid IdleDisable = new("5d76a2ca-e8c0-402f-a133-2158492d58ad");
        public static readonly Guid MinProcessorState = new("893dee8e-2bef-41e0-89c6-b55d0929964c");
        public static readonly Guid MinProcessorStateClass1 = new("893dee8e-2bef-41e0-89c6-b55d0929964d");
        public static readonly Guid MaxProcessorState = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
        public static readonly Guid MaxProcessorStateClass1 = new("bc5038f7-23e0-4960-96da-33abaf5935ed");
        public static readonly Guid MinCores = new("0cc5b647-c1df-4637-891a-dec35c318583");
        public static readonly Guid MinCoresClass1 = new("0cc5b647-c1df-4637-891a-dec35c318584");
        public static readonly Guid MaxCores = new("ea062031-0e34-4ff1-9b6d-eb1059334028");
        public static readonly Guid CoolingPolicy = new("94d3a615-a899-4ac5-ae2b-e4d8f634367f");
        public static readonly Guid BoostMode = new("be337238-0d82-4146-a960-4f3749d470c7");

        // Fixed identifiers: creating a preset again rewrites the same plan instead of adding a copy, and the
        // games already bound to it stay bound.
        private static readonly Guid PlanGuid = new("7b1d4c52-2a9e-4f0b-9c61-0f5a8b2e6d17");
        private static readonly Guid CStatesOffPlanGuid = new("c3e8a90f-5d24-4b7a-8e13-9a6f2c4b0d85");

        public static string GuidFor(bool cStatesOff) => (cStatesOff ? CStatesOffPlanGuid : PlanGuid).ToString("D");

        public static string NameFor(bool cStatesOff) => cStatesOff ? CStatesOffPlanName : PlanName;

        public static bool IsAmd(string cpuBrand) => cpuBrand.Contains("AMD", StringComparison.OrdinalIgnoreCase);

        public static bool IsIntel(string cpuBrand) => cpuBrand.Contains("Intel", StringComparison.OrdinalIgnoreCase);

        /// <summary>The processor name Windows reports. The topology signature does not carry it.</summary>
        public static string ReadCpuBrand()
        {
            using var cpu = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return cpu?.GetValue("ProcessorNameString") as string ?? string.Empty;
        }

        /// <summary>The processor settings to write, for both AC and DC.</summary>
        public static IReadOnlyList<(Guid Setting, uint Value)> Values(CpuTopologySnapshot topology, string cpuBrand, bool cStatesOff)
        {
            ArgumentNullException.ThrowIfNull(topology);

            var values = new List<(Guid, uint)>
            {
                (IdleDisable, cStatesOff ? 1u : 0u),
                (MinProcessorState, 100),
                (MaxProcessorState, 100),
                (MinCores, 100),
                (MaxCores, 100),
            };

            if (IsAmd(cpuBrand))
            {
                values.Add((CoolingPolicy, 1)); // Active
                values.Add((BoostMode, 2)); // Aggressive
            }

            // Efficiency class 1, the P-cores on CPUs with two core types, has its own processor state and parking minimum:
            // without the class 1 state only the E-cores are held at 100% (#197, #217). Not covered: CPUs with three classes,
            // where the P-cores are class 2.
            var efficiencyClasses = topology.LogicalProcessors
                .Select(processor => topology.TryGetEfficiencyClass(processor, out var value) ? value : (byte)0)
                .Distinct()
                .Count();
            if (IsIntel(cpuBrand) && efficiencyClasses > 1)
            {
                values.Add((MinProcessorStateClass1, 100));
                values.Add((MaxProcessorStateClass1, 100));
                values.Add((MinCoresClass1, 100));
            }

            return values;
        }
    }
}
