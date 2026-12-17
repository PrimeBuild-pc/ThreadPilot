namespace ThreadPilot.Services
{
    using System;
    using System.Collections.Generic;
    using ThreadPilot.Models;

    /// <summary>
    /// Pure interrupt rules: write guards, suggested layout, game conflicts, RSS base and the hot-core verdict.
    /// No registry or Win32 access here, so every rule is unit tested with fake topologies.
    /// </summary>
    public static class InterruptPolicy
    {
        /// <summary>Whether a mask may be written for this device on this topology.</summary>
        public static InterruptGuardResult CheckAffinity(InterruptDevice device, ulong mask, CpuTopologySnapshot topology) =>
            throw new NotImplementedException();

        /// <summary>Whether MSI may be switched for this device.</summary>
        public static InterruptGuardResult CheckMsi(InterruptDevice device) =>
            throw new NotImplementedException();

        public static InterruptRole? RoleOf(InterruptDevice device) =>
            throw new NotImplementedException();

        /// <summary>Suggested one-core-per-role layout, never CPU 0, outside gameMask, non-V-Cache CCD on asymmetric parts.</summary>
        public static IReadOnlyList<InterruptLayoutRow> PlanLayout(
            CpuTopologySnapshot topology,
            IReadOnlyList<InterruptDevice> devices,
            ulong gameMask) =>
            throw new NotImplementedException();

        /// <summary>Devices with a fixed interrupt affinity that overlaps the game's cores.</summary>
        public static IReadOnlyList<InterruptGameConflict> FindGameConflicts(IReadOnlyList<InterruptDevice> devices, ulong gameMask) =>
            throw new NotImplementedException();

        /// <summary>Suggested RSS base processor: first physical core outside CPU 0 and gameMask within the driver's range, or null.</summary>
        public static int? SuggestRssBase(CpuTopologySnapshot topology, NetworkRssInfo adapter, ulong gameMask) =>
            throw new NotImplementedException();

        /// <summary>The core whose interrupt + DPC share is above 2x the average and above 1%, or null.</summary>
        public static InterruptHotCore? FindHotCore(IReadOnlyList<CpuInterruptLoad> loads) =>
            throw new NotImplementedException();
    }
}
