namespace ThreadPilot.Services.Cli
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading.Tasks;
    using ThreadPilot.Cli.Protocol;
    using ThreadPilot.Models;

    public sealed record CpuCoreDto(int Id, int Physical, int Socket, string Type, int? Ccd, int? SmtSibling, string Label);

    public sealed record AffinityPresetDto(string Name, string Affinity, bool Available, string? Reason);

    public sealed record TopologyDto(
        string Cpu,
        int LogicalCores,
        int PhysicalCores,
        int Sockets,
        bool Hybrid,
        bool Smt,
        IReadOnlyList<int> Ccds,
        IReadOnlyList<CpuCoreDto> Cores,
        IReadOnlyList<AffinityPresetDto> Presets);

    public sealed record MaskRowDto(string Id, string Name, int Cores, string Affinity, bool Default, bool Enabled);

    public sealed record MaskDetailDto(
        string Id,
        string Name,
        string Description,
        IReadOnlyList<int> Cores,
        string Affinity,
        bool Default,
        bool Enabled,
        DateTime CreatedAt,
        DateTime UpdatedAt,
        CpuSelection? CpuSelection,
        string? Color);

    /// <summary>The "topology" and "mask" groups, read side.</summary>
    public static class TopologyCliCommands
    {
        public static void Register(CliCommandDispatcher dispatcher, ICpuTopologyService topology, ICoreMaskService masks, Func<Func<Task>, Task>? onUi = null)
        {
            dispatcher.Register("topology.show", CliAccess.Read, async (_, _) =>
            {
                var t = topology.CurrentTopology ?? await topology.DetectTopologyAsync().ConfigureAwait(false);
                return new TopologyDto(
                    t.CpuBrand,
                    t.TotalLogicalCores,
                    t.TotalPhysicalCores,
                    t.TotalSockets,
                    t.HasIntelHybrid,
                    t.HasHyperThreading,
                    t.AvailableCcds.ToList(),
                    t.LogicalCores.OrderBy(c => c.LogicalCoreId)
                        .Select(c => new CpuCoreDto(c.LogicalCoreId, c.PhysicalCoreId, c.SocketId, c.CoreType.ToString(), c.CcdId, c.HyperThreadSibling, c.Label))
                        .ToList(),
                    topology.GetAffinityPresets()
                        .Select(p => new AffinityPresetDto(p.Name, ProcessCliCommands.Hex(p.AffinityMask), p.IsAvailable, string.IsNullOrEmpty(p.UnavailableReason) ? null : p.UnavailableReason))
                        .ToList());
            });

            dispatcher.Register("mask.list", CliAccess.Read, (_, _) => OnUi<object?>(onUi, () => Task.FromResult<object?>(
                masks.AvailableMasks
                    .Select(m => new MaskRowDto(m.Id, m.Name, m.SelectedCoreCount, ProcessCliCommands.Hex(m.ToProcessorAffinity()), m.IsDefault, m.IsEnabled))
                    .ToList())));

            dispatcher.Register("mask.show", CliAccess.Read, (args, _) => OnUi<object?>(onUi, () =>
            {
                var m = Find(masks, CliArgs.Required(args, "mask"));
                return Task.FromResult<object?>(new MaskDetailDto(
                    m.Id,
                    m.Name,
                    m.Description,
                    m.BoolMask.Select((on, i) => (on, i)).Where(x => x.on).Select(x => x.i).ToList(),
                    ProcessCliCommands.Hex(m.ToProcessorAffinity()),
                    m.IsDefault,
                    m.IsEnabled,
                    m.CreatedAt,
                    m.UpdatedAt,
                    m.CpuSelection,
                    m.Color));
            }));
        }

        /// <summary>Runs work on the UI thread when the host gave a marshaller (the mask collection belongs to the GUI), else inline.</summary>
        internal static async Task<T> OnUi<T>(Func<Func<Task>, Task>? onUi, Func<Task<T>> work)
        {
            if (onUi is null)
            {
                return await work().ConfigureAwait(false);
            }

            T result = default!;
            await onUi(async () => result = await work()).ConfigureAwait(false);
            return result;
        }

        /// <summary>By ID, else by name (case-insensitive, as names are shown to people).</summary>
        internal static CoreMask Find(ICoreMaskService masks, string idOrName) =>
            masks.GetMaskById(idOrName)
            ?? masks.AvailableMasks.FirstOrDefault(m => string.Equals(m.Name, idOrName, StringComparison.OrdinalIgnoreCase))
            ?? throw new CliCommandException(CliErrorCodes.NotFound, $"No mask named '{idOrName}'. See 'tp mask list'.");
    }
}
