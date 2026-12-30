namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Microsoft.Win32;
    using ThreadPilot.Models;

    /// <summary>One value written to a power plan, the same for AC and DC.</summary>
    public readonly record struct PlanValue(Guid Subgroup, Guid Setting, uint Value);

    /// <summary>The two ready-made power plans of issue #217. They are only ever written to a copy of the active plan.</summary>
    public static class AntiStutterPreset
    {
        public const string PlanName = "ThreadPilot Anti-stutter";
        public const string CStatesOffPlanName = "ThreadPilot Anti-stutter (C-States off)";

        public static readonly Guid ProcessorSubgroup = new("54533251-82be-4824-96c1-47b60b740d00");
        public static readonly Guid IdleDisable = new("5d76a2ca-e8c0-402f-a133-2158492d58ad");
        public static readonly Guid MinProcessorState = new("893dee8e-2bef-41e0-89c6-b55d0929964c");
        public static readonly Guid MinProcessorStateClass1 = new("893dee8e-2bef-41e0-89c6-b55d0929964d");
        public static readonly Guid MinProcessorStateClass2 = new("893dee8e-2bef-41e0-89c6-b55d0929964e");
        public static readonly Guid MaxProcessorState = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
        public static readonly Guid MaxProcessorStateClass1 = new("bc5038f7-23e0-4960-96da-33abaf5935ed");
        public static readonly Guid MaxProcessorStateClass2 = new("bc5038f7-23e0-4960-96da-33abaf5935ee");
        public static readonly Guid MinCores = new("0cc5b647-c1df-4637-891a-dec35c318583");
        public static readonly Guid MinCoresClass1 = new("0cc5b647-c1df-4637-891a-dec35c318584");
        public static readonly Guid MaxCores = new("ea062031-0e34-4ff1-9b6d-eb1059334028");
        public static readonly Guid CoolingPolicy = new("94d3a615-a899-4ac5-ae2b-e4d8f634367f");
        public static readonly Guid BoostMode = new("be337238-0d82-4146-a960-4f3749d470c7");
        public static readonly Guid EnergyPerformance = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");
        public static readonly Guid EnergyPerformanceClass1 = new("36687f9e-e3a5-4dbf-b1dc-15eb381c6864");

        public static readonly Guid NoSubgroup = new("fea3413e-7e05-4911-9a71-700331f1c294");
        public static readonly Guid DiskSubgroup = new("0012ee47-9041-4b5d-9b77-535fba8b1442");
        public static readonly Guid SleepSubgroup = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
        public static readonly Guid DisplaySubgroup = new("7516b95f-f776-4464-8c53-06167f40cc99");
        public static readonly Guid UsbSubgroup = new("2a737441-1930-4402-8d77-b2bebba308a3");
        public static readonly Guid PciExpressSubgroup = new("501a4d13-42af-4429-9fd1-a8218c268e20");
        public static readonly Guid WirelessSubgroup = new("19cbb8fa-5279-450e-9fac-8a3d5fedd0c1");
        public static readonly Guid EnergySaverSubgroup = new("de830923-a562-41af-a086-e3a2c6bad2da");

        /// <summary>The power saving of everything but the processor, all switched off. The same on every PC.</summary>
        public static readonly IReadOnlyList<PlanValue> DeviceValues =
        [
            new(NoSubgroup, new("4faab71a-92e5-4726-b531-224559672d19"), 0), // Device idle policy: Performance
            new(DiskSubgroup, new("6738e2c4-e8a5-4a42-b16a-e040e769756e"), 0), // Turn off hard disk after: never
            new(DiskSubgroup, new("0b2d69d7-a2a1-449c-9680-f91c70521c60"), 0), // SATA link power management: Active
            new(SleepSubgroup, new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da"), 0), // Sleep after: never
            new(SleepSubgroup, new("9d7815a6-7ee4-497e-8888-515a05f02364"), 0), // Hibernate after: never
            new(DisplaySubgroup, new("17aaa29b-8b43-4b94-aafe-35f64daaf1ee"), 0), // Dim display after: never
            new(DisplaySubgroup, new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e"), 0), // Turn off display after: never
            new(UsbSubgroup, new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226"), 0), // USB selective suspend: off
            new(UsbSubgroup, new("d4e98f31-5ffe-4ce1-be31-1b38b384c009"), 0), // USB 3 link power management: off
            new(PciExpressSubgroup, new("ee12f906-d277-404b-b6da-e5fa1a576df5"), 0), // PCIe link state power management: off
            new(WirelessSubgroup, new("12bbebe6-58d6-4636-95bb-3217ef867c1a"), 0), // Wireless adapter: maximum performance
            new(EnergySaverSubgroup, new("e69653ca-cf7f-4f05-aa73-cb833fa90ad4"), 0), // Energy saver never starts on its own
        ];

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

        /// <summary>Settings every Windows has: a plan that cannot take them is not created. Any other is skipped where the PC lacks it.</summary>
        public static bool IsRequired(Guid setting) =>
            setting == IdleDisable || setting == MinProcessorState || setting == MaxProcessorState;

        /// <summary>The settings to write, for both AC and DC.</summary>
        public static IReadOnlyList<PlanValue> Values(CpuTopologySnapshot topology, string cpuBrand, bool cStatesOff)
        {
            ArgumentNullException.ThrowIfNull(topology);

            var values = new List<PlanValue>(DeviceValues)
            {
                Processor(IdleDisable, cStatesOff ? 1u : 0u),
                Processor(MinProcessorState, 100),
                Processor(MaxProcessorState, 100),
                Processor(MinCores, 100),
                Processor(MaxCores, 100),
                Processor(EnergyPerformance, 0), // favour performance
                Processor(CoolingPolicy, 1), // Active: the fan speeds up before the processor slows down
            };

            if (IsAmd(cpuBrand))
            {
                values.Add(Processor(BoostMode, 2)); // Aggressive
            }

            // Efficiency class 1, the P-cores on CPUs with two core types, has its own processor state and parking minimum:
            // without the class 1 state only the E-cores are held at 100% (#197, #217). With three core types the P-cores are
            // class 2; that part follows Windows' description of the settings and was not measured on such a CPU.
            var efficiencyClasses = topology.LogicalProcessors
                .Select(processor => topology.TryGetEfficiencyClass(processor, out var value) ? value : (byte)0)
                .Distinct()
                .Count();
            if (IsIntel(cpuBrand) && efficiencyClasses > 1)
            {
                values.Add(Processor(MinProcessorStateClass1, 100));
                values.Add(Processor(MaxProcessorStateClass1, 100));
                values.Add(Processor(MinCoresClass1, 100));
                values.Add(Processor(EnergyPerformanceClass1, 0));
            }

            if (IsIntel(cpuBrand) && efficiencyClasses > 2)
            {
                values.Add(Processor(MinProcessorStateClass2, 100));
                values.Add(Processor(MaxProcessorStateClass2, 100));
            }

            return values;
        }

        private static PlanValue Processor(Guid setting, uint value) => new(ProcessorSubgroup, setting, value);
    }
}
