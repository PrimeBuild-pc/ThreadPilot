namespace ThreadPilot.Services
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;
    using Microsoft.Extensions.Logging;
    using Microsoft.Win32;
    using ThreadPilot.Models;
    using ThreadPilot.Helpers;

    /// <summary>HKLM access of InterruptTweakService, behind a seam so its rules are tested without touching the registry.</summary>
    internal interface IInterruptRegistry
    {
        DateTime LastBootUtc { get; }

        bool KeyExists(string path);

        RegistryValueKind? GetValueKind(string path, string name);

        RegistryTweakHistory.RegistryValue Read(string path, string name);

        /// <summary>Tracked write (RegistryTweakHistory.Write); a null value deletes.</summary>
        void Write(string path, string name, object? value, RegistryValueKind kind);

        /// <summary>Write that leaves the recorded original and written values as they are.</summary>
        void WriteUntracked(string path, string name, RegistryTweakHistory.RegistryValue value);

        IReadOnlyList<RegistryTweakHistory.TrackedEntry> GetTracked(Func<string, string, bool> filter);

        void Restore(Func<string, string, bool> filter, List<string> residuals, List<string> failures);
    }

    internal sealed class WindowsInterruptRegistry : IInterruptRegistry
    {
        public DateTime LastBootUtc => DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

        public bool KeyExists(string path)
        {
            using var key = Registry.LocalMachine.OpenSubKey(path);
            return key != null;
        }

        public RegistryValueKind? GetValueKind(string path, string name)
        {
            using var key = Registry.LocalMachine.OpenSubKey(path);
            return key?.GetValue(name) == null ? null : key.GetValueKind(name);
        }

        public RegistryTweakHistory.RegistryValue Read(string path, string name) =>
            RegistryTweakHistory.Read(Registry.LocalMachine, path, name);

        public void Write(string path, string name, object? value, RegistryValueKind kind) =>
            RegistryTweakHistory.Write(Registry.LocalMachine, path, name, value, kind);

        public void WriteUntracked(string path, string name, RegistryTweakHistory.RegistryValue value) =>
            RegistryTweakHistory.WriteUntracked(Registry.LocalMachine, path, name, value);

        public IReadOnlyList<RegistryTweakHistory.TrackedEntry> GetTracked(Func<string, string, bool> filter) =>
            RegistryTweakHistory.GetTracked(filter);

        public void Restore(Func<string, string, bool> filter, List<string> residuals, List<string> failures) =>
            RegistryTweakHistory.Restore(residuals, failures, filter);
    }

    /// <summary>Per-device interrupt affinity, MSI and network RSS writes, all tracked by RegistryTweakHistory.</summary>
    public sealed class InterruptTweakService : IInterruptTweakService
    {
        internal const string EnumPath = @"SYSTEM\CurrentControlSet\Enum\";
        internal const string InterruptManagement = @"\Device Parameters\Interrupt Management\";
        internal const string ClassPath = @"SYSTEM\CurrentControlSet\Control\Class\";
        internal const string RssBaseName = "*RssBaseProcNumber";
        internal const string RssMaxName = "*MaxRssProcessors";

        private readonly ILogger<InterruptTweakService> logger;
        private readonly IElevationService elevationService;
        private readonly ICpuTopologyProvider topologyProvider;
        private readonly IInterruptRegistry registry;
        private readonly string statePath;
        private readonly SemaphoreSlim gate = new(1, 1);

        public InterruptTweakService(
            ILogger<InterruptTweakService> logger,
            IElevationService elevationService,
            ICpuTopologyProvider topologyProvider)
            : this(logger, elevationService, topologyProvider, new WindowsInterruptRegistry(),
                Path.Combine(StoragePaths.AppDataRoot, "interrupt_tweaks.json"))
        {
        }

        internal InterruptTweakService(
            ILogger<InterruptTweakService> logger,
            IElevationService elevationService,
            ICpuTopologyProvider topologyProvider,
            IInterruptRegistry registry,
            string statePath)
        {
            this.logger = logger;
            this.elevationService = elevationService;
            this.topologyProvider = topologyProvider;
            this.registry = registry;
            this.statePath = statePath;
        }

        private string UndoJournalPath => Path.Combine(Path.GetDirectoryName(this.statePath)!, "interrupt_journal.json");

        private string UndoScriptPath => Path.Combine(Path.GetDirectoryName(this.statePath)!, "undo-interrupts.ps1");

        public bool RestartPending => IsRestartPending(this.LoadState().LastWriteUtc, this.registry.LastBootUtc);

        internal static bool IsRestartPending(DateTime? lastWriteUtc, DateTime lastBootUtc) => lastWriteUtc > lastBootUtc;

        /// <summary>KAFFINITY as AssignmentSetOverride expects it: 8 bytes, little endian.</summary>
        internal static byte[] MaskToBytes(ulong mask)
        {
            var bytes = new byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(bytes, mask);
            return bytes;
        }

        internal static string AffinityPolicyPath(string instanceId) => EnumPath + instanceId + InterruptManagement + "Affinity Policy";

        internal static string MsiPath(string instanceId) => EnumPath + instanceId + InterruptManagement + "MessageSignaledInterruptProperties";

        public async Task<InterruptWriteResult> ApplyAsync(IReadOnlyList<InterruptChange> changes)
        {
            if (!this.elevationService.IsRunningAsAdministrator())
            {
                return NotAdministrator();
            }

            var topology = changes.Any(change => change.AffinityMask is > 0)
                ? await this.topologyProvider.GetTopologySnapshotAsync().ConfigureAwait(false)
                : null;
            var failures = new List<string>();
            var writes = new List<PendingWrite>();
            foreach (var change in changes)
            {
                var device = change.Device;
                if (change.AffinityMask is ulong mask)
                {
                    var path = AffinityPolicyPath(device.InstanceId);
                    if (mask == 0)
                    {
                        // Reset puts back what ThreadPilot replaced; values set by others are not ours to delete.
                        var mine = this.registry.GetTracked((p, _) => p.Equals(path, StringComparison.OrdinalIgnoreCase))
                            .Where(entry => entry.Current == entry.Written && entry.Original != entry.Written)
                            .ToList();
                        if (mine.Count == 0 && device.HasAffinity)
                        {
                            failures.Add(UiText.Text("Msg_InterruptTweak_TheAffinityWasSetOutside", "{0}: the affinity was set outside ThreadPilot and was left as is.", device.Name));
                        }

                        writes.AddRange(mine.Select(entry => new PendingWrite(device.InstanceId, device.Name, path, entry.Name, entry.Original.ToObject(), entry.Original.Kind)));
                    }
                    else if (InterruptPolicy.CheckAffinity(device, mask, topology!) is var guard and not InterruptGuardResult.Allowed)
                    {
                        failures.Add($"{device.Name}: {Describe(guard)}");
                    }
                    else
                    {
                        writes.Add(new PendingWrite(device.InstanceId, device.Name, path, "DevicePolicy", InterruptDevice.SpecifiedProcessorsPolicy, RegistryValueKind.DWord));
                        writes.Add(new PendingWrite(device.InstanceId, device.Name, path, "AssignmentSetOverride", MaskToBytes(mask), RegistryValueKind.Binary));
                    }
                }

                if (change.EnableMsi is bool enable)
                {
                    var path = MsiPath(device.InstanceId);
                    var guard = this.CheckMsi(device, enable);
                    if (guard != InterruptGuardResult.Allowed)
                    {
                        failures.Add($"{device.Name}: {Describe(guard)}");
                    }
                    else
                    {
                        writes.Add(new PendingWrite(device.InstanceId, device.Name, path, "MSISupported", enable ? 1 : 0, RegistryValueKind.DWord));
                    }
                }
            }

            return failures.Count > 0 ? new InterruptWriteResult(false, failures) : await this.WriteAllAsync(writes, null).ConfigureAwait(false);
        }

        public async Task<InterruptWriteResult> ApplyRssAsync(IReadOnlyList<RssChange> changes)
        {
            if (!this.elevationService.IsRunningAsAdministrator())
            {
                return NotAdministrator();
            }

            var failures = new List<string>();
            var writes = new List<PendingWrite>();
            foreach (var (adapter, baseProcessor, maxProcessors) in changes)
            {
                this.PlanRss(adapter, baseProcessor, maxProcessors, writes, failures);
            }

            if (failures.Count > 0)
            {
                return new InterruptWriteResult(false, failures);
            }

            return await this.WriteAllAsync(writes, changes.Select(change => change.Adapter).ToList()).ConfigureAwait(false);
        }

        public async Task<InterruptWriteResult> ReapplyAsync(IReadOnlyList<InterruptDevice> devices, IReadOnlyList<NetworkRssInfo> adapters)
        {
            if (!this.elevationService.IsRunningAsAdministrator())
            {
                return NotAdministrator();
            }

            var topology = await this.topologyProvider.GetTopologySnapshotAsync().ConfigureAwait(false);
            var rss = this.LoadState().RssAdapters;
            var tracked = this.registry.GetTracked(IsManagedEntry);
            var notes = new List<string>();
            var writes = new List<PendingWrite>();
            var rssAdapters = new List<NetworkRssInfo>();
            foreach (var group in tracked.Where(IsReset).GroupBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase))
            {
                if (this.InstanceIdOf(group.Key, group.First().Name, rss) is not { } id)
                {
                    continue;
                }

                var device = devices.FirstOrDefault(item => item.InstanceId.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (group.Key.StartsWith(ClassPath, StringComparison.OrdinalIgnoreCase))
                {
                    var adapter = adapters.FirstOrDefault(item => item.InstanceId.Equals(id, StringComparison.OrdinalIgnoreCase));
                    if (adapter == null)
                    {
                        notes.Add(NotPresent(device?.Name ?? id));
                        continue;
                    }

                    int? WrittenRss(string name) =>
                        int.TryParse(group.FirstOrDefault(entry => entry.Name == name)?.Written.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

                    var baseProcessor = WrittenRss(RssBaseName);
                    if (baseProcessor is int cpu && topology.LogicalProcessors.All(processor => processor.GlobalIndex != cpu))
                    {
                        notes.Add($"{adapter.AdapterName}: {Describe(InterruptGuardResult.MaskOutsideProcessors)}");
                        continue;
                    }

                    var planned = writes.Count;
                    this.PlanRss(adapter, baseProcessor, WrittenRss(RssMaxName), writes, notes);
                    if (writes.Count > planned)
                    {
                        rssAdapters.Add(adapter);
                    }
                }
                else if (device == null)
                {
                    notes.Add(NotPresent(id));
                }
                else if (group.Key.Equals(MsiPath(id), StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var entry in group)
                    {
                        var guard = this.CheckMsi(device, entry.Written.Text == "1");
                        if (guard == InterruptGuardResult.Allowed)
                        {
                            writes.Add(new PendingWrite(device.InstanceId, device.Name, entry.Path, entry.Name, entry.Written.ToObject(), entry.Written.Kind));
                        }
                        else
                        {
                            notes.Add($"{device.Name}: {Describe(guard)}");
                        }
                    }
                }
                else
                {
                    // Policy and mask only work together. The mask has no entry of its own when it already had the chosen value.
                    var mask = tracked.FirstOrDefault(entry => entry.Name == "AssignmentSetOverride" && entry.Path.Equals(group.Key, StringComparison.OrdinalIgnoreCase))
                        ?.Written ?? this.registry.Read(group.Key, "AssignmentSetOverride");
                    var bits = mask.ToObject() is byte[] { Length: 8 } bytes ? BinaryPrimitives.ReadUInt64LittleEndian(bytes) : 0;
                    var guard = bits == 0 ? InterruptGuardResult.EmptyMask : InterruptPolicy.CheckAffinity(device, bits, topology);
                    if (guard == InterruptGuardResult.Allowed)
                    {
                        writes.Add(new PendingWrite(device.InstanceId, device.Name, group.Key, "DevicePolicy", InterruptDevice.SpecifiedProcessorsPolicy, RegistryValueKind.DWord));
                        writes.Add(new PendingWrite(device.InstanceId, device.Name, group.Key, "AssignmentSetOverride", mask.ToObject(), RegistryValueKind.Binary));
                    }
                    else
                    {
                        notes.Add($"{device.Name}: {Describe(guard)}");
                    }
                }
            }

            if (writes.Count == 0)
            {
                return new InterruptWriteResult(false, notes);
            }

            var written = tracked.ToDictionary(entry => (entry.Path, entry.Name), entry => entry.Written);
            var result = await this.WriteAllAsync(
                writes.Select(write => write with
                {
                    KeepHistory = written.TryGetValue((write.Path, write.Name), out var value)
                        && value == RegistryTweakHistory.RegistryValue.From(write.Value, write.Kind),
                }).ToList(),
                rssAdapters).ConfigureAwait(false);
            return result with { Failures = [.. result.Failures, .. notes] };

            static string NotPresent(string name) =>
                UiText.Text("Msg_InterruptTweak_NotPresent", "{0}: not present, its settings were left as they are.", name);
        }

        private InterruptGuardResult CheckMsi(InterruptDevice device, bool enable)
        {
            var guard = InterruptPolicy.CheckMsi(device, enable);
            return guard == InterruptGuardResult.Allowed && !this.registry.KeyExists(MsiPath(device.InstanceId))
                ? InterruptGuardResult.MsiNotExposedByDriver
                : guard;
        }

        /// <summary>Adds the RSS writes of one adapter, or the reason they cannot be done; a null value is not written.</summary>
        private void PlanRss(NetworkRssInfo adapter, int? baseProcessor, int? maxProcessors, List<PendingWrite> writes, List<string> failures)
        {
            if (!adapter.Connected)
            {
                failures.Add($"{adapter.AdapterName}: {Describe(InterruptGuardResult.NetworkWithoutLink)}");
                return;
            }

            if (baseProcessor < (adapter.BaseProcessorMin ?? 0) || baseProcessor > (adapter.BaseProcessorMax ?? int.MaxValue))
            {
                failures.Add(UiText.Text("Msg_InterruptTweak_CpuIsOutsideTheRange", "{0}: CPU {1} is outside the range the driver accepts.", adapter.AdapterName, baseProcessor));
                return;
            }

            if (maxProcessors is < 1)
            {
                failures.Add(UiText.Text("Msg_InterruptTweak_AtLeastOneRssProcessor", "{0}: at least one RSS processor is needed.", adapter.AdapterName));
                return;
            }

            foreach (var (name, number) in new[] { (RssBaseName, baseProcessor), (RssMaxName, maxProcessors) })
            {
                if (number is not int value)
                {
                    continue;
                }

                // Keep the driver's own value type: many NICs store RSS keywords as REG_SZ.
                var kind = this.registry.GetValueKind(adapter.ClassKeyPath, name);
                object? data = kind switch
                {
                    RegistryValueKind.String => value.ToString(CultureInfo.InvariantCulture),
                    RegistryValueKind.DWord => value,
                    RegistryValueKind.QWord => (long)value,
                    _ => null,
                };
                if (data == null)
                {
                    failures.Add(UiText.Text("Msg_InterruptTweak_TheDriverDoesNotExpose", "{0}: the driver does not expose {1}.", adapter.AdapterName, name));
                    continue;
                }

                writes.Add(new PendingWrite(adapter.InstanceId, adapter.AdapterName, adapter.ClassKeyPath, name, data, kind!.Value));
            }
        }

        public Task<InterruptWriteResult> RestoreAsync(IReadOnlyCollection<string> instanceIds)
        {
            var ids = new HashSet<string>(instanceIds, StringComparer.OrdinalIgnoreCase);
            var rss = this.LoadState().RssAdapters;
            return this.RestoreAsync((path, name) => this.InstanceIdOf(path, name, rss) is string id && ids.Contains(id));
        }

        public Task<InterruptWriteResult> RestoreAllAsync() => this.RestoreAsync(IsManagedEntry);

        public IReadOnlyCollection<string> GetManagedInstanceIds() =>
            this.InstanceIds(entry => entry.Current == entry.Written);

        public IReadOnlyCollection<string> GetResetInstanceIds() => this.InstanceIds(IsReset);

        /// <summary>A value ThreadPilot wrote that is no longer there. Entries it put back to the original itself do not count.</summary>
        private static bool IsReset(RegistryTweakHistory.TrackedEntry entry) =>
            entry.Original != entry.Written && entry.Current != entry.Written;

        internal static bool IsManagedEntry(string path, string name) =>
            (path.StartsWith(EnumPath, StringComparison.OrdinalIgnoreCase) && path.Contains(InterruptManagement, StringComparison.OrdinalIgnoreCase))
            || (path.StartsWith(ClassPath, StringComparison.OrdinalIgnoreCase) && (name == RssBaseName || name == RssMaxName));

        private static InterruptWriteResult NotAdministrator() =>
            new(false, [UiText.Text("Msg_InterruptTweak_ThreadpilotMustRunAsAdministrator", "ThreadPilot must run as administrator to change interrupt settings.")]);

        private static string Describe(InterruptGuardResult guard) => guard switch
        {
            InterruptGuardResult.StorageController => "storage controllers are never changed.",
            InterruptGuardResult.SpreadPolicyFromDriver => "the driver spreads interrupts across all CPUs; that policy is kept.",
            InterruptGuardResult.EmptyMask => "choose at least one CPU.",
            InterruptGuardResult.MaskOutsideProcessors => "the selected CPUs are not all present on this PC.",
            InterruptGuardResult.MultipleProcessorGroups => UiText.Text("Msg_InterruptTweak_PcsWithMoreThanLogical", "PCs with more than 64 logical processors are not supported."),
            InterruptGuardResult.DeviceNotWorking => "the device is not working or not present.",
            InterruptGuardResult.NetworkWithoutLink => "the network adapter has no link.",
            InterruptGuardResult.MsiNotExposedByDriver => "the driver does not declare MSI support.",
            InterruptGuardResult.MsiNotSupportedByHardware => "the hardware does not support MSI.",
            InterruptGuardResult.MsiOffByDriver => "MSI was turned off outside ThreadPilot, usually by the driver package.",
            InterruptGuardResult.MsiOnlyHardware => "the hardware supports only MSI, without line-based interrupts, so MSI cannot be turned off.",
            _ => guard.ToString(),
        };

        private string? InstanceIdOf(string path, string name, IReadOnlyDictionary<string, string> rssAdapters)
        {
            if (path.StartsWith(EnumPath, StringComparison.OrdinalIgnoreCase))
            {
                var end = path.IndexOf(InterruptManagement, StringComparison.OrdinalIgnoreCase);
                return end > EnumPath.Length ? path[EnumPath.Length..end] : null;
            }

            return IsManagedEntry(path, name)
                ? rssAdapters.FirstOrDefault(pair => pair.Value.Equals(path, StringComparison.OrdinalIgnoreCase)).Key
                : null;
        }

        private IReadOnlyCollection<string> InstanceIds(Func<RegistryTweakHistory.TrackedEntry, bool> state)
        {
            var rss = this.LoadState().RssAdapters;
            return this.registry.GetTracked(IsManagedEntry)
                .Where(entry => entry.Original != entry.Written && state(entry))
                .Select(entry => this.InstanceIdOf(entry.Path, entry.Name, rss))
                .OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private async Task<InterruptWriteResult> RestoreAsync(Func<string, string, bool> filter)
        {
            if (!this.elevationService.IsRunningAsAdministrator())
            {
                return NotAdministrator();
            }

            await this.gate.WaitAsync().ConfigureAwait(false);
            try
            {
                var touched = this.registry.GetTracked(filter).Any(entry => entry.Current != entry.Original);
                var residuals = new List<string>();
                var failures = new List<string>();

                // Before the restore, which drops the history an older version's originals are seeded from.
                var journal = this.TryLoadJournal();
                if (journal != null && (journal.Devices.Count > 0 || File.Exists(this.UndoJournalPath)))
                {
                    this.TrySaveJournal(journal);
                }

                this.registry.Restore(filter, residuals, failures);
                if (journal != null && journal.Devices.Count > 0)
                {
                    journal.SetWritten(
                        value => filter(value.Path, value.Name) && value.Written != this.registry.Read(value.Path, value.Name),
                        _ => null);
                    this.TrySaveJournal(journal);
                }
                if (touched)
                {
                    this.SaveState(this.LoadState() with { LastWriteUtc = DateTime.UtcNow });
                }

                // Residuals (later external changes kept) are reported but are not failures.
                return new InterruptWriteResult(failures.Count == 0, [.. failures, .. residuals]);
            }
            finally
            {
                this.gate.Release();
            }
        }

        private async Task<InterruptWriteResult> WriteAllAsync(IReadOnlyList<PendingWrite> writes, IReadOnlyList<NetworkRssInfo>? rssAdapters)
        {
            if (writes.Count == 0)
            {
                return InterruptWriteResult.Ok;
            }

            await this.gate.WaitAsync().ConfigureAwait(false);
            var done = new List<(PendingWrite Write, RegistryTweakHistory.RegistryValue Previous)>();
            try
            {
                // The way back is on disk before anything changes; without it nothing is written.
                InterruptUndoJournal journal;
                try
                {
                    journal = this.LoadJournal();
                    foreach (var write in writes)
                    {
                        journal.RecordOriginal(write.InstanceId, write.DeviceName, write.Path, write.Name, this.registry.Read(write.Path, write.Name));
                    }

                    this.SaveJournal(journal);
                }
                catch (Exception ex)
                {
                    this.logger.LogWarning(ex, "Could not save the interrupt undo script; nothing written");
                    return new InterruptWriteResult(false, [UndoNotSaved(ex)]);
                }

                foreach (var write in writes)
                {
                    var previous = this.registry.Read(write.Path, write.Name);

                    // Before the write: Write can throw after it changed the value, when its check fails.
                    done.Add((write, previous));
                    if (write.KeepHistory)
                    {
                        this.registry.WriteUntracked(write.Path, write.Name, RegistryTweakHistory.RegistryValue.From(write.Value, write.Kind));
                    }
                    else
                    {
                        this.registry.Write(write.Path, write.Name, write.Value, write.Kind);
                    }
                }

                var state = this.LoadState();
                var adapters = new Dictionary<string, string>(state.RssAdapters, StringComparer.OrdinalIgnoreCase);
                foreach (var adapter in rssAdapters ?? [])
                {
                    adapters[adapter.InstanceId] = adapter.ClassKeyPath;
                }

                this.SaveState(new InterruptTweakState(DateTime.UtcNow, adapters));
                foreach (var write in writes)
                {
                    journal.SetWritten(
                        value => value.Path.Equals(write.Path, StringComparison.OrdinalIgnoreCase) && value.Name == write.Name,
                        _ => RegistryTweakHistory.RegistryValue.From(write.Value, write.Kind));
                }

                this.TrySaveJournal(journal);
                return InterruptWriteResult.Ok;
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Interrupt write failed; rolling back {Count} value(s)", done.Count);
                foreach (var (write, previous) in Enumerable.Reverse(done))
                {
                    try
                    {
                        if (write.KeepHistory)
                        {
                            this.registry.WriteUntracked(write.Path, write.Name, previous);
                        }
                        else
                        {
                            this.registry.Write(write.Path, write.Name, previous.ToObject(), previous.Kind);
                        }
                    }
                    catch (Exception rollbackError)
                    {
                        this.logger.LogWarning(rollbackError, "Could not roll back {Path}\\{Name}", write.Path, write.Name);
                    }
                }

                return new InterruptWriteResult(false, [UiText.Text("Msg_InterruptTweak_WindowsRefusedTheChangeValues", "Windows refused the change ({0}). Values written in this step were put back.", ex.Message)]);
            }
            finally
            {
                this.gate.Release();
            }
        }

        public InterruptUndoStatus GetUndoStatus()
        {
            this.gate.Wait();
            try
            {
                var path = this.UndoScriptPath;
                try
                {
                    var isNew = !File.Exists(this.UndoJournalPath);
                    var journal = this.LoadJournal();
                    if (isNew)
                    {
                        if (journal.Devices.Count == 0)
                        {
                            return new InterruptUndoStatus(File.Exists(path) ? InterruptUndoState.OutOfSync : InterruptUndoState.NoChanges, path);
                        }

                        // Changes made by a version without the journal.
                        this.SaveJournal(journal);
                    }

                    var current = File.Exists(path) && File.ReadAllText(path) == journal.ToScript();
                    var state = !current ? InterruptUndoState.OutOfSync
                        : journal.Devices.Count == 0 ? InterruptUndoState.NoChanges
                        : InterruptUndoState.Ready;
                    return new InterruptUndoStatus(state, path);
                }
                catch (Exception ex)
                {
                    this.logger.LogWarning(ex, "Could not check the interrupt undo script");
                    return new InterruptUndoStatus(InterruptUndoState.OutOfSync, path);
                }
            }
            finally
            {
                this.gate.Release();
            }
        }

        public Task<InterruptWriteResult> RegenerateUndoScriptAsync() => this.ChangeJournalAsync(this.LoadJournal);

        public Task<InterruptWriteResult> ResetUndoJournalAsync() => this.ChangeJournalAsync(() => new InterruptUndoJournal([]));

        private static string UndoNotSaved(Exception ex) =>
            UiText.Text("Msg_InterruptTweak_UndoNotSaved", "The undo script could not be saved ({0}), so nothing was changed.", ex.Message);

        private async Task<InterruptWriteResult> ChangeJournalAsync(Func<InterruptUndoJournal> next)
        {
            await this.gate.WaitAsync().ConfigureAwait(false);
            try
            {
                this.SaveJournal(next());
                return InterruptWriteResult.Ok;
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Could not save the interrupt undo script");
                return new InterruptWriteResult(false, [ex.Message]);
            }
            finally
            {
                this.gate.Release();
            }
        }

        /// <summary>
        /// The journal on disk; without a file, the originals ThreadPilot already tracked. Throws on an unreadable file,
        /// which is then left as it is: its originals cannot be rebuilt.
        /// </summary>
        private InterruptUndoJournal LoadJournal()
        {
            if (File.Exists(this.UndoJournalPath))
            {
                var stored = JsonSerializer.Deserialize<InterruptUndoJournal>(File.ReadAllText(this.UndoJournalPath));
                return stored?.Devices != null ? stored : throw new InvalidDataException("The interrupt undo journal is empty.");
            }

            var journal = new InterruptUndoJournal([]);
            var rss = this.LoadState().RssAdapters;
            foreach (var entry in this.registry.GetTracked(IsManagedEntry))
            {
                if (this.InstanceIdOf(entry.Path, entry.Name, rss) is not { } id)
                {
                    continue;
                }

                journal.RecordOriginal(id, id, entry.Path, entry.Name, entry.Original);
                if (entry.Current == entry.Written)
                {
                    journal.SetWritten(value => value.Path == entry.Path && value.Name == entry.Name, _ => entry.Written);
                }
            }

            return journal;
        }

        private InterruptUndoJournal? TryLoadJournal()
        {
            try
            {
                return this.LoadJournal();
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Could not read the interrupt undo journal");
                return null;
            }
        }

        /// <summary>Journal and script, each replaced atomically. The BOM keeps device names right in Windows PowerShell 5.1.</summary>
        private void SaveJournal(InterruptUndoJournal journal)
        {
            var script = journal.ToScript();
            Task.Run(async () =>
            {
                await AtomicFileWriter.WriteAllTextAsync(this.UndoJournalPath, JsonSerializer.Serialize(journal)).ConfigureAwait(false);
                await AtomicFileWriter.WriteAllTextAsync(this.UndoScriptPath, script, new UTF8Encoding(true)).ConfigureAwait(false);
            }).GetAwaiter().GetResult();
        }

        // The originals are already on disk by now; a failure leaves the last written values out of date.
        private void TrySaveJournal(InterruptUndoJournal journal)
        {
            try
            {
                this.SaveJournal(journal);
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Could not update the interrupt undo journal");
            }
        }

        private InterruptTweakState LoadState()
        {
            try
            {
                if (File.Exists(this.statePath))
                {
                    var state = JsonSerializer.Deserialize<InterruptTweakState>(File.ReadAllText(this.statePath));
                    if (state != null)
                    {
                        return state with { RssAdapters = state.RssAdapters ?? new Dictionary<string, string>() };
                    }
                }
            }
            catch (Exception ex)
            {
                this.logger.LogWarning(ex, "Could not read interrupt tweak state");
            }

            return new InterruptTweakState(null, new Dictionary<string, string>());
        }

        private void SaveState(InterruptTweakState state)
        {
            try
            {
                Task.Run(() => AtomicFileWriter.WriteAllTextAsync(this.statePath, JsonSerializer.Serialize(state))).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                // The registry change already happened; only the restart reminder is lost.
                this.logger.LogWarning(ex, "Could not save interrupt tweak state");
            }
        }

        private sealed record PendingWrite(string InstanceId, string DeviceName, string Path, string Name, object? Value, RegistryValueKind Kind, bool KeepHistory = false);

        private sealed record InterruptTweakState(DateTime? LastWriteUtc, Dictionary<string, string> RssAdapters);
    }
}
