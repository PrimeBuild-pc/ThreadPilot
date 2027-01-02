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

    private const string NicId = @"PCI\VEN_10EC&DEV_8125\4&2";
    private const string WifiId = @"PCI\VEN_8086&DEV_2725\4&3";

    // The journal and the undo script are written next to the state file, so each test has its own folder.
    private readonly string folder = Directory.CreateTempSubdirectory("tp-irq-").FullName;
    private readonly string statePath;
    private readonly FakeRegistry registry = new();

    public InterruptTweakServiceTests() => this.statePath = Path.Combine(this.folder, "state.json");

    private string JournalPath => Path.Combine(this.folder, "interrupt_journal.json");

    private string ScriptPath => Path.Combine(this.folder, "undo-interrupts.ps1");

    public void Dispose() => Directory.Delete(this.folder, recursive: true);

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

        var result = await service.ApplyRssAsync([new RssChange(Nic(NicClass), 2, null), new RssChange(Nic(WifiClass, WifiId), 3, null)]);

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
    public async Task ManagedAndResetComeFromTrackedEntries()
    {
        var policy = InterruptTweakService.AffinityPolicyPath(GpuId);
        this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)] = new("0", RegistryValueKind.DWord);
        var service = this.Create();
        await service.ApplyRssAsync([new RssChange(Nic(NicClass), 2, null)]);
        this.registry.Write(policy, "DevicePolicy", 4, RegistryValueKind.DWord);
        this.registry.Write(@"SYSTEM\Other", "Tweak", 1, RegistryValueKind.DWord);

        Assert.Equal([GpuId], service.GetManagedInstanceIds());
        Assert.Equal([NicId], service.GetManagedRssInstanceIds());
        Assert.Empty(service.GetResetInstanceIds());

        this.registry.Values.Remove((policy, "DevicePolicy")); // driver update recreated the key
        Assert.Empty(service.GetManagedInstanceIds());
        Assert.Equal([NicId], service.GetManagedRssInstanceIds());
        Assert.Equal([GpuId], service.GetResetInstanceIds());

        this.registry.Values[(policy, "DevicePolicy")] = new("2", RegistryValueKind.DWord); // neither the original nor ours
        Assert.Equal([GpuId], service.GetResetInstanceIds());
    }

    [Fact]
    public async Task ReapplyWritesTheChosenCoreMsiAndRssAgain()
    {
        var policy = InterruptTweakService.AffinityPolicyPath(GpuId);
        var msi = InterruptTweakService.MsiPath(GpuId);
        this.registry.Values[(msi, "MSISupported")] = new("0", RegistryValueKind.DWord);
        this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)] = new("0", RegistryValueKind.String);
        this.registry.Values[(NicClass, InterruptTweakService.RssMaxName)] = new("8", RegistryValueKind.String);
        var service = this.Create();
        await service.ApplyAsync([new InterruptChange(Gpu(), 1UL << 3, true)]); // a core the suggested layout would not pick
        await service.ApplyRssAsync([new RssChange(Nic(NicClass), 2, 4)]);
        this.registry.Values.Remove((policy, "DevicePolicy"));
        this.registry.Values.Remove((policy, "AssignmentSetOverride"));
        this.registry.Values[(msi, "MSISupported")] = new("0", RegistryValueKind.DWord);
        this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)] = new("0", RegistryValueKind.String);
        this.registry.Values[(NicClass, InterruptTweakService.RssMaxName)] = new("8", RegistryValueKind.String);

        var result = await service.ReapplyAsync([Gpu()], [Nic(NicClass)]);

        Assert.True(result.Success, string.Join("; ", result.Failures));
        Assert.Empty(result.Failures);
        Assert.Equal("4", this.registry.Values[(policy, "DevicePolicy")].Text);
        Assert.Equal("0800000000000000", this.registry.Values[(policy, "AssignmentSetOverride")].Text);
        Assert.Equal("1", this.registry.Values[(msi, "MSISupported")].Text);
        Assert.Equal(new RegValue("2", RegistryValueKind.String), this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)]);
        Assert.Equal(new RegValue("4", RegistryValueKind.String), this.registry.Values[(NicClass, InterruptTweakService.RssMaxName)]);
        Assert.Empty(service.GetResetInstanceIds());
        Assert.True(service.RestartPending);

        await service.RestoreAllAsync();
        Assert.DoesNotContain(this.registry.Values.Keys, key => key.Path == policy);
        Assert.Equal("0", this.registry.Values[(msi, "MSISupported")].Text);
        Assert.Equal("8", this.registry.Values[(NicClass, InterruptTweakService.RssMaxName)].Text);
    }

    [Fact]
    public async Task ReapplyOverAnotherToolsValueKeepsTheFirstOriginal()
    {
        this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)] = new("0", RegistryValueKind.DWord);
        var service = this.Create();
        await service.ApplyRssAsync([new RssChange(Nic(NicClass), 2, null)]);
        this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)] = new("5", RegistryValueKind.DWord);

        Assert.True((await service.ReapplyAsync([], [Nic(NicClass)])).Success);
        Assert.Equal("2", this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)].Text);

        await service.RestoreAsync([NicId]); // the interrupt restore of the same device leaves RSS alone
        Assert.Equal("2", this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)].Text);

        await service.RestoreRssAsync([NicId]);
        Assert.Equal("0", this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)].Text);
    }

    [Fact]
    public async Task ReapplySkipsAbsentDevicesAndInvalidCoresAndStillWritesTheRest()
    {
        var policy = InterruptTweakService.AffinityPolicyPath(GpuId);
        const string UsbId = @"PCI\VEN_1022&DEV_43EE\5&1";
        var usbPolicy = InterruptTweakService.AffinityPolicyPath(UsbId);
        foreach (var (path, mask) in new[] { (policy, 1UL << 20), (usbPolicy, 1UL << 4) })
        {
            // Core 20 does not exist on the 8-core test PC: a CPU swap, or cores turned off in the BIOS.
            this.registry.Write(path, "DevicePolicy", 4, RegistryValueKind.DWord);
            this.registry.Write(path, "AssignmentSetOverride", InterruptTweakService.MaskToBytes(mask), RegistryValueKind.Binary);
        }

        this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)] = new("0", RegistryValueKind.DWord);
        this.registry.Values[(WifiClass, InterruptTweakService.RssBaseName)] = new("0", RegistryValueKind.DWord);
        var service = this.Create();
        await service.ApplyRssAsync([new RssChange(Nic(NicClass), 2, null), new RssChange(Nic(WifiClass, WifiId) with { BaseProcessorMax = 63 }, 40, null)]);
        this.registry.Values.Remove((policy, "DevicePolicy"));
        this.registry.Values.Remove((usbPolicy, "DevicePolicy"));
        this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)] = new("0", RegistryValueKind.DWord);
        this.registry.Values[(WifiClass, InterruptTweakService.RssBaseName)] = new("0", RegistryValueKind.DWord);

        var result = await service.ReapplyAsync([Gpu()], [Nic(NicClass), Nic(WifiClass, WifiId) with { BaseProcessorMax = 63 }]);

        Assert.True(result.Success);
        Assert.Equal(3, result.Failures.Count);
        Assert.Contains(result.Failures, note => note.StartsWith("GPU:", StringComparison.Ordinal));
        Assert.Contains(result.Failures, note => note.StartsWith(UsbId, StringComparison.Ordinal));
        Assert.DoesNotContain((policy, "DevicePolicy"), this.registry.Values.Keys);
        Assert.DoesNotContain((usbPolicy, "DevicePolicy"), this.registry.Values.Keys);
        Assert.Equal("0", this.registry.Values[(WifiClass, InterruptTweakService.RssBaseName)].Text);
        Assert.Equal("2", this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)].Text);
    }

    [Fact]
    public async Task ReapplyReportsWhatTheDriverNowRefuses()
    {
        var msi = InterruptTweakService.MsiPath(GpuId);
        this.registry.Values[(msi, "MSISupported")] = new("0", RegistryValueKind.DWord);
        var service = this.Create();
        await service.ApplyAsync([new InterruptChange(Gpu(), 1UL << 3, true)]);
        this.registry.Values[(msi, "MSISupported")] = new("0", RegistryValueKind.DWord);
        this.registry.Values[(InterruptTweakService.AffinityPolicyPath(GpuId), "DevicePolicy")] = new("5", RegistryValueKind.DWord);

        var result = await service.ReapplyAsync([Gpu() with { MsiOffByDriver = true, Policy = 5 }], []);

        Assert.False(result.Success);
        Assert.Equal(2, result.Failures.Count);
        Assert.Equal("0", this.registry.Values[(msi, "MSISupported")].Text);
    }

    [Fact]
    public async Task FailedReapplyPutsTheValueBackAndStillKnowsWhatToWrite()
    {
        this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)] = new("0", RegistryValueKind.DWord);
        var service = this.Create();
        await service.ApplyRssAsync([new RssChange(Nic(NicClass), 2, null)]);
        this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)] = new("0", RegistryValueKind.DWord);
        this.registry.FailAfterWriteOnce = true;

        Assert.False((await service.ReapplyAsync([], [Nic(NicClass)])).Success);
        Assert.Equal("0", this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)].Text);
        Assert.Equal([NicId], service.GetResetInstanceIds());

        Assert.True((await service.ReapplyAsync([], [Nic(NicClass)])).Success);
        Assert.Equal("2", this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)].Text);
    }

    [Fact]
    public async Task ReapplyNeedsAdministrator()
    {
        Assert.False((await this.Create(admin: false).ReapplyAsync([Gpu()], [])).Success);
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

    [Fact]
    public async Task JournalKeepsTheFirstOriginalUntilItIsReset()
    {
        var msi = InterruptTweakService.MsiPath(GpuId);
        this.registry.Values[(msi, "MSISupported")] = new("0", RegistryValueKind.DWord);
        this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)] = new("0", RegistryValueKind.String);
        var service = this.Create();
        await service.ApplyAsync([new InterruptChange(Gpu(), 1UL << 3, true)]);
        await service.ApplyRssAsync([new RssChange(Nic(NicClass), 2, null)]);

        // Another tool changes a value, then ThreadPilot writes it again.
        this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)] = new("5", RegistryValueKind.String);
        await service.ApplyRssAsync([new RssChange(Nic(NicClass), 4, null)]);

        var rss = this.Journaled(NicId, InterruptTweakService.RssBaseName);
        Assert.Equal(new RegValue("0", RegistryValueKind.String), rss.Original);
        Assert.Equal(new RegValue("4", RegistryValueKind.String), rss.Written);
        Assert.Equal(new RegValue("0", RegistryValueKind.DWord), this.Journaled(GpuId, "MSISupported").Original);
        Assert.Null(this.Journaled(GpuId, "AssignmentSetOverride").Original.Text);
        Assert.Equal("0800000000000000", this.Journaled(GpuId, "AssignmentSetOverride").Written?.Text);

        // Restoring in the app removes what is written, never the recorded original.
        Assert.True((await service.RestoreAllAsync()).Success);
        Assert.Null(this.Journaled(NicId, InterruptTweakService.RssBaseName).Written);
        Assert.Equal("0", this.Journaled(NicId, InterruptTweakService.RssBaseName).Original.Text);

        Assert.True((await service.ResetUndoJournalAsync()).Success);
        Assert.Equal(InterruptUndoState.NoChanges, service.GetUndoStatus().State);
        this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)] = new("5", RegistryValueKind.String);
        await service.ApplyRssAsync([new RssChange(Nic(NicClass), 2, null)]);
        Assert.Equal("5", this.Journaled(NicId, InterruptTweakService.RssBaseName).Original.Text);
    }

    [Fact]
    public async Task NothingIsWrittenWhenTheUndoScriptCannotBeSaved()
    {
        Directory.CreateDirectory(this.ScriptPath);
        this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)] = new("0", RegistryValueKind.DWord);

        var result = await this.Create().ApplyRssAsync([new RssChange(Nic(NicClass), 2, null)]);

        Assert.False(result.Success);
        Assert.Equal("0", this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)].Text);
    }

    [Fact]
    public async Task UndoStatusReportsAStaleScriptAndADamagedJournal()
    {
        this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)] = new("0", RegistryValueKind.DWord);
        var service = this.Create();
        Assert.Equal(InterruptUndoState.NoChanges, service.GetUndoStatus().State);
        await service.ApplyRssAsync([new RssChange(Nic(NicClass), 2, null)]);
        Assert.Equal(new InterruptUndoStatus(InterruptUndoState.Ready, this.ScriptPath), service.GetUndoStatus());

        File.AppendAllText(this.ScriptPath, "# edited");
        Assert.Equal(InterruptUndoState.OutOfSync, service.GetUndoStatus().State);
        Assert.True((await service.RegenerateUndoScriptAsync()).Success);
        Assert.Equal(InterruptUndoState.Ready, service.GetUndoStatus().State);

        File.WriteAllText(this.JournalPath, "{ broken");
        Assert.Equal(InterruptUndoState.OutOfSync, service.GetUndoStatus().State);
        Assert.False((await service.ApplyRssAsync([new RssChange(Nic(NicClass), 3, null)])).Success);
        Assert.False((await service.RegenerateUndoScriptAsync()).Success);
        Assert.Equal("{ broken", File.ReadAllText(this.JournalPath));
        Assert.Equal("2", this.registry.Values[(NicClass, InterruptTweakService.RssBaseName)].Text);
    }

    [Fact]
    public async Task DriftNamesTheDeviceTheValuesAndTheDriverUpdate()
    {
        var service = await this.ApplyGpuMsiWithDriver("1.0");
        Assert.Empty(service.CheckDrift());

        this.SetDriver("2.0");
        this.registry.Values[(InterruptTweakService.MsiPath(GpuId), "MSISupported")] = new("0", RegistryValueKind.DWord);
        var drift = Assert.Single(this.Create().CheckDrift());

        Assert.Equal((GpuId, "GPU", InterruptDriftCause.DriverUpdated), (drift.InstanceId, drift.DeviceName, drift.Cause));
        Assert.Equal([InterruptSetting.Msi], drift.Settings);
        Assert.Equal(new InterruptEvidence(InterruptEvidenceKind.DriverVersion, "1.0", "2.0"), Assert.Single(drift.Evidence));
        Assert.False(drift.Muted);

        // Looking changes nothing in Windows; writing again does, keeps the original and takes the new driver.
        Assert.Equal("0", this.registry.Values[(InterruptTweakService.MsiPath(GpuId), "MSISupported")].Text);
        Assert.True((await service.ReapplyAsync([Gpu() with { MsiEnabled = false }], [])).Success);
        Assert.Equal("1", this.registry.Values[(InterruptTweakService.MsiPath(GpuId), "MSISupported")].Text);
        Assert.Empty(service.CheckDrift());
        Assert.Equal("0", this.Journaled(GpuId, "MSISupported").Original.Text);
        Assert.Contains("\"Version\":\"2.0\"", File.ReadAllText(this.JournalPath));
    }

    [Fact]
    public async Task ADismissedOrSnoozedDriftStaysQuietUntilTheValuesChangeOrTheTimeIsUp()
    {
        var msi = InterruptTweakService.MsiPath(GpuId);
        var service = await this.ApplyGpuMsiWithDriver("1.0");
        this.registry.Values[(msi, "MSISupported")] = new("0", RegistryValueKind.DWord);

        service.SetDriftDecision(service.CheckDrift(), hidden: false, period: null);
        var drift = Assert.Single(service.CheckDrift());
        Assert.True(drift is { Muted: true, Hidden: false });

        service.SetDriftDecision([drift], hidden: true, period: null);
        Assert.True(Assert.Single(this.Create().CheckDrift()) is { Muted: true, Hidden: true });
        Assert.False((await service.ReapplyAsync([Gpu() with { MsiEnabled = false }], [])).Success);
        Assert.Equal("0", this.registry.Values[(msi, "MSISupported")].Text);

        service.SetDriftDecision([drift], hidden: true, period: TimeSpan.FromSeconds(-1));
        Assert.False(Assert.Single(service.CheckDrift()).Muted);

        // The same values again after they were back in place are a new event.
        service.SetDriftDecision([drift], hidden: true, period: null);
        this.registry.Values[(msi, "MSISupported")] = new("1", RegistryValueKind.DWord);
        Assert.Empty(service.CheckDrift());
        this.registry.Values[(msi, "MSISupported")] = new("0", RegistryValueKind.DWord);
        Assert.False(Assert.Single(service.CheckDrift()).Muted);
    }

    [Theory]
    [InlineData("2.0", "a", "1", (int)InterruptDriftCause.DriverUpdated)]
    [InlineData("1.0", "b", "2", (int)InterruptDriftCause.DeviceReinstalled)]
    [InlineData("1.0", "a", "2", (int)InterruptDriftCause.WindowsUpdated)]
    [InlineData("1.0", "a", "1", (int)InterruptDriftCause.ChangedOutside)]
    public void DriftCauseComesFromWhatChangedSinceTheValuesWereSeen(string version, string driverKey, string build, int cause)
    {
        var before = new InterruptDriverFingerprint("1.0", "1-1-2026", "Vendor", "1", "a");

        Assert.Equal((InterruptDriftCause)cause, InterruptDriftAnalysis.Attribute(before, before with { Version = version, DriverKey = driverKey, WindowsBuild = build }).Cause);
        Assert.Equal(InterruptDriftCause.Unknown, InterruptDriftAnalysis.Attribute(null, before).Cause);
    }

    [Fact]
    public void AValueResetBeforeTheJournalExistedIsStillReported()
    {
        var msi = InterruptTweakService.MsiPath(GpuId);
        this.registry.Values[(InterruptTweakService.EnumPath + GpuId, "DeviceDesc")] = new("@oem1.inf,%gpu%;The GPU", RegistryValueKind.String);
        this.registry.Values[(msi, "MSISupported")] = new("0", RegistryValueKind.DWord);
        this.registry.Write(msi, "MSISupported", 1, RegistryValueKind.DWord);
        this.registry.Values[(msi, "MSISupported")] = new("0", RegistryValueKind.DWord);

        var drift = Assert.Single(this.Create().CheckDrift());

        Assert.Equal(("The GPU", InterruptDriftCause.Unknown), (drift.DeviceName, drift.Cause));
    }

    private void SetDriver(string version)
    {
        this.registry.Values[(InterruptTweakService.EnumPath + GpuId, "Driver")] = new(@"{guid}\0000", RegistryValueKind.String);
        this.registry.Values[(InterruptTweakService.ClassPath + @"{guid}\0000", "DriverVersion")] = new(version, RegistryValueKind.String);
    }

    private async Task<InterruptTweakService> ApplyGpuMsiWithDriver(string version)
    {
        this.SetDriver(version);
        this.registry.Values[(InterruptTweakService.MsiPath(GpuId), "MSISupported")] = new("0", RegistryValueKind.DWord);
        var service = this.Create();
        Assert.True((await service.ApplyAsync([new InterruptChange(Gpu() with { MsiEnabled = false }, null, true)])).Success);
        return service;
    }

    [Fact]
    public void ChangesMadeBeforeTheJournalExistedAreSeededWithTheirOriginals()
    {
        var policy = InterruptTweakService.AffinityPolicyPath(GpuId);
        this.registry.Write(policy, "DevicePolicy", 4, RegistryValueKind.DWord);

        Assert.Equal(InterruptUndoState.Ready, this.Create().GetUndoStatus().State);
        Assert.Null(this.Journaled(GpuId, "DevicePolicy").Original.Text);
        Assert.Contains("DevicePolicy", File.ReadAllText(this.ScriptPath));
    }

    [Theory]
    [InlineData(GpuId, @"SYSTEM\CurrentControlSet\Services\Tcpip", "Start", "1")]
    [InlineData(GpuId, @"SYSTEM\CurrentControlSet\Enum\PCI\VEN_1\1\Device Parameters\Interrupt Management\Affinity Policy", "DevicePolicy", "1")]
    [InlineData(GpuId, NicClass, "DriverDesc", "1")]
    [InlineData("x\r\ny\\z", NicClass, "*RssBaseProcNumber", "1")]
    [InlineData(NicId, NicClass, "*RssBaseProcNumber", "1; Stop-Computer")]
    public void JournalRefusesWhatTheScriptMustNotWrite(string id, string path, string name, string data)
    {
        var journal = new InterruptUndoJournal([]);
        Assert.Throws<InvalidOperationException>(() => journal.RecordOriginal(id, "x", path, name, new(data, RegistryValueKind.DWord)));

        // A journal edited on disk is checked again before it becomes a script.
        journal.Devices.Add(new InterruptJournalDevice(id, "x", [new(path, name, new(data, RegistryValueKind.DWord), null)]));
        Assert.Throws<InvalidOperationException>(() => journal.ToScript());
    }

    [Fact]
    public void UndoScriptRestoresReadsBackAndReportsEachDevice()
    {
        const string GoneId = @"PCI\VEN_1022&DEV_43EE\5&1";
        var affinity = InterruptTweakService.AffinityPolicyPath(GpuId);
        var msi = InterruptTweakService.MsiPath(GpuId);
        const string HostileName = "GPU' ; throw 'injected' # \u2019$(throw 'x')\r\nthrow 'newline'";
        var journal = new InterruptUndoJournal([]);
        journal.RecordOriginal(GpuId, HostileName, msi, "MSISupported", new("0", RegistryValueKind.DWord));
        journal.RecordOriginal(GpuId, HostileName, affinity, "DevicePolicy", default);
        journal.RecordOriginal(GpuId, HostileName, affinity, "AssignmentSetOverride", new("1000000000000000", RegistryValueKind.Binary));
        journal.RecordOriginal(NicId, "NIC", NicClass, InterruptTweakService.RssBaseName, new("0", RegistryValueKind.String));
        journal.RecordOriginal(GoneId, "USB", InterruptTweakService.MsiPath(GoneId), "MSISupported", new("1", RegistryValueKind.DWord));

        // The real script, pointed at a throwaway key instead of HKLM and told it is elevated.
        var sandbox = $@"Software\ThreadPilotTests\{Guid.NewGuid():N}";
        var script = journal.ToScript()
            .Replace("[Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)", $"[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('{sandbox}', $true)")
            .Replace("if (-not $DryRun -and -not $admin)", "if ($false)");
        Assert.Contains(sandbox, script);
        File.WriteAllText(this.ScriptPath, script, new System.Text.UTF8Encoding(true));

        using var root = Registry.CurrentUser.CreateSubKey(sandbox);
        try
        {
            using (var key = root.CreateSubKey(msi))
            {
                key.SetValue("MSISupported", 1, RegistryValueKind.DWord);
                key.SetValue("MessageNumberLimit", 8, RegistryValueKind.DWord);
            }

            using (var key = root.CreateSubKey(affinity))
            {
                key.SetValue("DevicePolicy", 4, RegistryValueKind.DWord);
                key.SetValue("AssignmentSetOverride", new byte[] { 8, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
            }

            using (var key = root.CreateSubKey(NicClass))
            {
                key.SetValue("DeviceInstanceID", NicId);
                key.SetValue(InterruptTweakService.RssBaseName, "2");
            }

            var (dryCode, dryOutput) = this.RunScript("-DryRun");
            Assert.True(dryCode == 0, dryOutput);
            Assert.Contains("PLAN  ", dryOutput);
            Assert.Equal(1, Value(msi, "MSISupported"));
            Assert.Equal("2", Value(NicClass, InterruptTweakService.RssBaseName));

            var (code, output) = this.RunScript();
            Assert.True(code == 0, output);
            Assert.Equal(0, Value(msi, "MSISupported"));
            Assert.Equal(8, Value(msi, "MessageNumberLimit"));
            Assert.Null(Value(affinity, "DevicePolicy"));
            Assert.Equal(new byte[] { 0x10, 0, 0, 0, 0, 0, 0, 0 }, Value(affinity, "AssignmentSetOverride"));
            Assert.Equal("0", Value(NicClass, InterruptTweakService.RssBaseName));
            Assert.Contains("PASS  GPU", output);
            Assert.Contains($"PASS  NIC [{NicId}]", output);
            Assert.Contains($"SKIP  USB [{GoneId}]", output);

            var (againCode, again) = this.RunScript();
            Assert.True(againCode == 0, again);
            Assert.Contains($"PASS  NIC [{NicId}]", again);

            // A value that cannot be restored fails its device and the exit code.
            File.WriteAllText(this.ScriptPath, script.Replace("Name = 'MSISupported'; Kind = 'DWord'; Value = '0'", "Name = 'MSISupported'; Kind = 'DWord'; Value = 'zero'"), new System.Text.UTF8Encoding(true));
            var (failCode, failed) = this.RunScript();
            Assert.True(failCode == 1, failed);
            Assert.Contains("FAIL  GPU", failed);
            Assert.Contains($"PASS  NIC [{NicId}]", failed);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(sandbox, throwOnMissingSubKey: false);
        }

        object? Value(string path, string name)
        {
            using var key = root.OpenSubKey(path);
            return key?.GetValue(name);
        }
    }

    private (int ExitCode, string Output) RunScript(params string[] arguments)
    {
        var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", this.ScriptPath }.Concat(arguments))
        {
            start.ArgumentList.Add(argument);
        }

        // A PowerShell 7 parent leaves a module path that Windows PowerShell cannot load from.
        start.Environment.Remove("PSModulePath");
        using var process = System.Diagnostics.Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output + error.Result);
    }

    private InterruptJournalValue Journaled(string id, string name) =>
        System.Text.Json.JsonSerializer.Deserialize<InterruptUndoJournal>(File.ReadAllText(this.JournalPath))!
            .Devices.Single(device => device.InstanceId == id).Values.Single(value => value.Name == name);

    private static NetworkRssInfo Nic(string classKey, string id = NicId) =>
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
            this.WriteUntracked(path, name, written);
        }

        public void WriteUntracked(string path, string name, RegValue value)
        {
            this.Set(path, name, value);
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
