namespace ThreadPilot.Core.Tests;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using Moq;
using ThreadPilot.Models;
using ThreadPilot.Services;
using RegValue = ThreadPilot.Services.RegistryTweakHistory.RegistryValue;

public sealed class InterruptTweakServiceTests : IDisposable
{
    private const string NicClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}\0001";
    private const string WifiClass = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}\0002";
    private const string GpuId = @"PCI\VEN_1002&DEV_73A5\4&1";

    private readonly string statePath = Path.Combine(Path.GetTempPath(), $"tp-irq-{Guid.NewGuid():N}.json");
    private readonly FakeRegistry registry = new();

    public void Dispose() => File.Delete(this.statePath);

    [Fact]
    public void MaskBecomesEightLittleEndianBytes()
    {
        Assert.Equal(new byte[] { 0x10, 0, 0, 0, 0, 0, 0, 0 }, InterruptTweakService.MaskToBytes(0x10));
        Assert.Equal(new byte[] { 0x01, 0x02, 0, 0, 0, 0, 0, 0x80 }, InterruptTweakService.MaskToBytes(0x8000_0000_0000_0201));
    }

    [Fact]
    public async Task RefusesWhenNotAdministrator()
    {
        var result = await this.Create(admin: false).ApplyRssAsync([new RssChange(Nic(NicClass), 2, null)]);
        Assert.False(result.Success);
        Assert.Empty(this.registry.Values);
    }

    [Fact]
    public async Task RssKeepsTheDriverValueKindAndRefusesBadInput()
    {
        this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)] = new("0", RegistryValueKind.String);
        var service = this.Create();

        Assert.False((await service.ApplyRssAsync([new RssChange(Nic(NicClass) with { Connected = false }, 2, null)])).Success);
        Assert.False((await service.ApplyRssAsync([new RssChange(Nic(NicClass), 9, null)])).Success);
        Assert.False((await service.ApplyRssAsync([new RssChange(Nic(NicClass), 2, 4)])).Success); // *MaxRssProcessors not exposed
        Assert.Equal(new RegValue("0", RegistryValueKind.String), this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)]);

        Assert.True((await service.ApplyRssAsync([new RssChange(Nic(NicClass), 2, null)])).Success);
        Assert.Equal(new RegValue("2", RegistryValueKind.String), this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)]);
    }

    [Fact]
    public async Task FailedWriteRollsBackValuesWrittenInTheSameCall()
    {
        this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)] = new("0", RegistryValueKind.DWord);
        this.registry.Values[(WifiClass, InterruptTweakService.RssBaseName)] = new("0", RegistryValueKind.DWord);
        this.registry.FailOn = (WifiClass, InterruptTweakService.RssBaseName);
        var service = this.Create();

        var result = await service.ApplyRssAsync([new RssChange(Nic(NicClass), 2, null), new RssChange(Nic(WifiClass, "wifi"), 3, null)]);

        Assert.False(result.Success);
        Assert.Equal(new RegValue("0", RegistryValueKind.DWord), this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)]);
        Assert.False(service.RestartPending);
    }

    [Fact]
    public async Task WriteThatFailsVerificationIsRolledBackToo()
    {
        this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)] = new("0", RegistryValueKind.DWord);
        this.registry.FailAfterWriteOnce = true;

        Assert.False((await this.Create().ApplyRssAsync([new RssChange(Nic(NicClass), 2, null)])).Success);
        Assert.Equal(new RegValue("0", RegistryValueKind.DWord), this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)]);
    }

    [Fact]
    public async Task ManagedAndResetByDriverComeFromTrackedEntries()
    {
        var policy = InterruptTweakService.AffinityPolicyPath(GpuId);
        this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)] = new("0", RegistryValueKind.DWord);
        var service = this.Create();
        await service.ApplyRssAsync([new RssChange(Nic(NicClass), 2, null)]);
        this.registry.Write(policy, "DevicePolicy", 4, RegistryValueKind.DWord);
        this.registry.Write(@"SYSTEM\Other", "Tweak", 1, RegistryValueKind.DWord);

        Assert.Equal(new HashSet<string> { "nic", GpuId }, service.GetManagedInstanceIds().ToHashSet());
        Assert.Empty(service.GetResetByDriverInstanceIds());

        this.registry.Values.Remove((policy, "DevicePolicy")); // driver update recreated the key
        Assert.Equal(["nic"], service.GetManagedInstanceIds());
        Assert.Equal([GpuId], service.GetResetByDriverInstanceIds());
    }

    [Fact]
    public async Task ResetMaskPutsBackTrackedOriginalsWithoutCallingTheGuard()
    {
        var policy = InterruptTweakService.AffinityPolicyPath(GpuId);
        this.registry.Write(policy, "DevicePolicy", 4, RegistryValueKind.DWord);
        this.registry.Write(policy, "AssignmentSetOverride", InterruptTweakService.MaskToBytes(0x10), RegistryValueKind.Binary);

        var result = await this.Create().ApplyAsync([new InterruptChange(Gpu(), 0, null)]);

        Assert.True(result.Success, string.Join("; ", result.Failures));
        Assert.DoesNotContain(this.registry.Values.Keys, key => key.Path == policy);
    }

    [Fact]
    public async Task RestoreTouchesOnlyInterruptAndRssEntries()
    {
        var policy = InterruptTweakService.AffinityPolicyPath(GpuId);
        this.registry.Write(policy, "DevicePolicy", 4, RegistryValueKind.DWord);
        this.registry.Write(NicClass, "*InterruptModeration", 0, RegistryValueKind.DWord);
        var service = this.Create();

        Assert.True((await service.RestoreAsync([GpuId])).Success);
        Assert.False(this.registry.Values.ContainsKey((policy, "DevicePolicy")));
        Assert.True(this.registry.Values.ContainsKey((NicClass, "*InterruptModeration")));
        Assert.True(service.RestartPending);

        Assert.True((await service.RestoreAllAsync()).Success);
        Assert.True(this.registry.Values.ContainsKey((NicClass, "*InterruptModeration")));
    }

    [Fact]
    public async Task RestartPendingFollowsLastWriteAndBoot()
    {
        var boot = DateTime.UtcNow.AddMinutes(-5);
        Assert.True(InterruptTweakService.IsRestartPending(boot.AddMinutes(1), boot));
        Assert.False(InterruptTweakService.IsRestartPending(boot.AddMinutes(-1), boot));
        Assert.False(InterruptTweakService.IsRestartPending(null, boot));

        this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)] = new("0", RegistryValueKind.DWord);
        var service = this.Create();
        Assert.False(service.RestartPending);
        await service.ApplyRssAsync([new RssChange(Nic(NicClass), 2, null)]);
        Assert.True(service.RestartPending);
        this.registry.LastBootUtc = DateTime.UtcNow.AddMinutes(1);
        Assert.False(service.RestartPending);
    }

    [Fact]
    public async Task AffinityWritesPolicyFourAndBinaryMaskAndRefusesStorage()
    {
        var service = this.Create();
        var storage = Gpu() with { DeviceClass = "SCSIAdapter" };
        Assert.False((await service.ApplyAsync([new InterruptChange(storage, 0x10, null)])).Success);
        Assert.Empty(this.registry.Values);

        Assert.True((await service.ApplyAsync([new InterruptChange(Gpu(), 0x10, null)])).Success);
        var policy = InterruptTweakService.AffinityPolicyPath(GpuId);
        Assert.Equal(new RegValue("4", RegistryValueKind.DWord), this.registry.Values[(policy, "DevicePolicy")]);
        Assert.Equal(new RegValue("1000000000000000", RegistryValueKind.Binary), this.registry.Values[(policy, "AssignmentSetOverride")]);
    }

    [Fact]
    public async Task MsiIsRefusedWithoutHardwareSupportAndNeverTouchesTheMessageLimit()
    {
        var path = InterruptTweakService.MsiPath(GpuId);
        this.registry.Values[(path, "MSISupported")] = new("0", RegistryValueKind.DWord);
        this.registry.Values[(path, "MessageNumberLimit")] = new("8", RegistryValueKind.DWord);
        var service = this.Create();
        var off = Gpu() with { MsiEnabled = false };

        Assert.False((await service.ApplyAsync([new InterruptChange(off with { HardwareSupport = InterruptSupport.LineBased }, null, true)])).Success);
        Assert.False((await service.ApplyAsync([new InterruptChange(off with { MsiOffByDriver = true }, null, true)])).Success);
        Assert.Equal(new RegValue("0", RegistryValueKind.DWord), this.registry.Values[(path, "MSISupported")]);

        Assert.True((await service.ApplyAsync([new InterruptChange(off with { HardwareSupport = InterruptSupport.MsiX }, null, true)])).Success);
        Assert.Equal(new RegValue("1", RegistryValueKind.DWord), this.registry.Values[(path, "MSISupported")]);
        Assert.Equal(new RegValue("8", RegistryValueKind.DWord), this.registry.Values[(path, "MessageNumberLimit")]);
    }

    [Fact]
    public async Task MsiOnlyDeviceRefusesOffButRestoreStillPutsBackTheOriginalZero()
    {
        var path = InterruptTweakService.MsiPath(GpuId);
        this.registry.Values[(path, "MSISupported")] = new("0", RegistryValueKind.DWord);
        var service = this.Create();
        var device = Gpu() with { HardwareSupport = InterruptSupport.Msi };
        Assert.True((await service.ApplyAsync([new InterruptChange(device with { MsiEnabled = false }, null, true)])).Success);

        var refused = await service.ApplyAsync([new InterruptChange(device, null, false)]);

        Assert.False(refused.Success);
        Assert.DoesNotContain(nameof(InterruptGuardResult.MsiOnlyHardware), Assert.Single(refused.Failures));
        Assert.Equal(new RegValue("1", RegistryValueKind.DWord), this.registry.Values[(path, "MSISupported")]);

        Assert.True((await service.RestoreAsync([GpuId])).Success);
        Assert.Equal(new RegValue("0", RegistryValueKind.DWord), this.registry.Values[(path, "MSISupported")]);
    }

    private static NetworkRssInfo Nic(string classKey, string id = "nic") =>
        new(id, id, classKey, Connected: true, Enabled: true, BaseProcessor: 0, MaxProcessors: null, BaseProcessorMin: 0, BaseProcessorMax: 7);

    private static InterruptDevice Gpu() =>
        new(GpuId, "GPU", "Display", Working: true, MsiCapable: true, MsiEnabled: true, MessageLimit: 1, Policy: 0, AffinityMask: 0);

    private InterruptTweakService Create(bool admin = true)
    {
        var elevation = new Mock<IElevationService>();
        elevation.Setup(e => e.IsRunningAsAdministrator()).Returns(admin);
        var topology = new Mock<ICpuTopologyProvider>();
        topology.Setup(t => t.GetTopologySnapshotAsync(It.IsAny<CancellationToken>())).ReturnsAsync(TopologyFixtures.Amd([8], null));
        return new InterruptTweakService(NullLogger<InterruptTweakService>.Instance, elevation.Object, topology.Object, this.registry, this.statePath);
    }

    /// <summary>In-memory registry that tracks writes with the same original/written rules as RegistryTweakHistory.</summary>
    private sealed class FakeRegistry : IInterruptRegistry
    {
        private readonly Dictionary<(string Path, string Name), (RegValue Original, RegValue Written)> history = [];

        public Dictionary<(string Path, string Name), RegValue> Values { get; } = [];

        public (string, string)? FailOn { get; set; }

        public bool FailAfterWriteOnce { get; set; }

        public DateTime LastBootUtc { get; set; } = DateTime.UtcNow.AddHours(-1);

        public bool KeyExists(string path) => this.Values.Keys.Any(key => key.Path == path);

        public RegistryValueKind? GetValueKind(string path, string name) =>
            this.Values.TryGetValue((path, name), out var value) ? value.Kind : null;

        public RegValue Read(string path, string name) => this.Values.GetValueOrDefault((path, name));

        public void Write(string path, string name, object? value, RegistryValueKind kind)
        {
            if (this.FailOn == (path, name))
            {
                throw new IOException("access denied");
            }

            var written = RegValue.From(value, kind);
            var current = this.Read(path, name);
            if (current == written)
            {
                return;
            }

            var original = this.history.TryGetValue((path, name), out var previous) && previous.Written == current ? previous.Original : current;
            this.history[(path, name)] = (original, written);
            this.Set(path, name, written);
            if (this.FailAfterWriteOnce)
            {
                this.FailAfterWriteOnce = false;
                throw new InvalidOperationException("Could not verify");
            }
        }

        public IReadOnlyList<RegistryTweakHistory.TrackedEntry> GetTracked(Func<string, string, bool> filter) =>
            this.history.Where(pair => filter(pair.Key.Path, pair.Key.Name))
                .Select(pair => new RegistryTweakHistory.TrackedEntry(pair.Key.Path, pair.Key.Name, pair.Value.Original, pair.Value.Written, this.Read(pair.Key.Path, pair.Key.Name)))
                .ToList();

        public void Restore(Func<string, string, bool> filter, List<string> residuals, List<string> failures)
        {
            foreach (var entry in this.GetTracked(filter))
            {
                if (RegistryTweakHistory.ShouldRestore(entry.Current, entry.Original, entry.Written))
                {
                    this.Set(entry.Path, entry.Name, entry.Original);
                }
                else if (entry.Current != entry.Original)
                {
                    residuals.Add(entry.Name);
                }

                this.history.Remove((entry.Path, entry.Name));
            }
        }

        private void Set(string path, string name, RegValue value)
        {
            if (value.Text == null)
            {
                this.Values.Remove((path, name));
            }
            else
            {
                this.Values[(path, name)] = value;
            }
        }
    }
}
