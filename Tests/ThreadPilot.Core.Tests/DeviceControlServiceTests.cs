namespace ThreadPilot.Core.Tests;

using Microsoft.Extensions.Logging.Abstractions;
using ThreadPilot.Models;
using ThreadPilot.Services;
using ThreadPilot.Services.Abstractions;

public sealed class DeviceControlServiceTests : IDisposable
{
    private const string GpuId = @"PCI\VEN_10DE&DEV_2684&SUBSYS_00000000&REV_A1\4&2B3C1D2E&0&0008";
    private const string UsbId = @"PCI\VEN_8086&DEV_7A60&SUBSYS_00000000&REV_11\3&11583659&0&A0";
    private const string NicId = @"PCI\VEN_8086&DEV_125C&SUBSYS_00000000&REV_04\6&1&0&00E0";

    private readonly string statePath = Path.Combine(Path.GetTempPath(), $"tp-devctl-{Guid.NewGuid():N}.json");
    private readonly FakeRunner runner = new();
    private readonly FakeStateReader states = new();
    private bool admin = true;

    public void Dispose() => File.Delete(this.statePath);

    [Fact]
    public async Task PassesTheInstanceIdAsOneArgumentToPnpUtil()
    {
        var result = await this.Create().SetEnabledAsync(Device(GpuId), enabled: false);

        Assert.True(result.Success);
        var call = Assert.Single(this.runner.Calls);
        Assert.Equal(DeviceControlService.PnpUtilPath, call.FileName);
        Assert.Equal(["/disable-device", GpuId], call.Arguments);
    }

    [Fact]
    public void MapsExitCodes()
    {
        Assert.Equal(DeviceControlResult.Ok, DeviceControlService.MapExitCode(new(0, "ok", string.Empty), "/enable-device", "GPU"));
        Assert.Equal(new DeviceControlResult(true, true, null), DeviceControlService.MapExitCode(new(3010, string.Empty, string.Empty), "/restart-device", "GPU"));

        var failed = DeviceControlService.MapExitCode(new(5, "Disabling device:\r\n   PCI\\X\r\nFailed to disable device: Access is denied.\r\n", string.Empty), "/disable-device", "GPU");
        Assert.False(failed.Success);
        Assert.Contains("exit code 5", failed.Error);
        Assert.Contains("Access is denied.", failed.Error);
        Assert.DoesNotContain("\n", failed.Error);

        var timeout = DeviceControlService.MapExitCode(new(-1, string.Empty, new string('x', 2000)), "/restart-device", "GPU");
        Assert.True(timeout.Error!.Length < 600);
    }

    [Theory]
    [InlineData("SCSIAdapter", DeviceControlGuard.StorageController)]
    [InlineData("hdc", DeviceControlGuard.StorageController)]
    [InlineData("System", DeviceControlGuard.SystemDevice)]
    [InlineData("Display", DeviceControlGuard.Allowed)]
    public void GuardsStorageAndSystemDevicesForEveryAction(string deviceClass, DeviceControlGuard expected)
    {
        var service = this.Create();
        var device = Device(GpuId, deviceClass);
        Assert.Equal(expected, service.Check(device, DeviceControlAction.Disable));
        Assert.Equal(expected, service.Check(device, DeviceControlAction.Restart));
        Assert.Equal(expected == DeviceControlGuard.Allowed ? DeviceControlGuard.AlreadyInState : expected, service.Check(device, DeviceControlAction.Enable));
    }

    [Fact]
    public void GuardsActionsThatChangeNothingAndRestartOfStoppedDevices()
    {
        var service = this.Create();
        var disabled = Device(GpuId, disabled: true);
        Assert.Equal(DeviceControlGuard.AlreadyInState, service.Check(disabled, DeviceControlAction.Disable));
        Assert.Equal(DeviceControlGuard.Allowed, service.Check(disabled, DeviceControlAction.Enable));
        Assert.Equal(DeviceControlGuard.AlreadyInState, service.Check(disabled, DeviceControlAction.Restart));
        Assert.Equal(DeviceControlGuard.AlreadyInState, service.Check(Device(GpuId) with { Working = false, ProblemCode = 10 }, DeviceControlAction.Restart));
    }

    [Fact]
    public async Task RefusesGuardedDevicesWithoutRunningPnpUtil()
    {
        var service = this.Create();

        var storage = await service.SetEnabledAsync(Device(GpuId, "SCSIAdapter"), enabled: false);
        var system = await service.RestartAsync([Device(GpuId, "System")]);
        var already = await service.SetEnabledAsync(Device(GpuId), enabled: true);

        Assert.False(storage.Success);
        Assert.Contains("storage controller", storage.Error);
        Assert.False(system.Success);
        Assert.False(already.Success);
        Assert.Empty(this.runner.Calls);
    }

    [Fact]
    public async Task RefusesWhenNotAdministrator()
    {
        this.admin = false;
        var service = this.Create();

        Assert.False((await service.SetEnabledAsync(Device(GpuId), enabled: false)).Success);
        Assert.False((await service.RestartAsync([Device(GpuId)])).Success);
        Assert.False((await service.EnableAllDisabledByThreadPilotAsync()).Success);
        Assert.Empty(this.runner.Calls);
    }

    [Fact]
    public async Task RemembersDevicesItDisabledAndForgetsThemWhenEnabled()
    {
        var service = this.Create();
        await service.SetEnabledAsync(Device(GpuId), enabled: false);
        await service.SetEnabledAsync(Device(UsbId), enabled: false);
        this.states.Codes[GpuId] = 22;
        this.states.Codes[UsbId] = 22;

        Assert.Equal([GpuId, UsbId], service.GetDisabledByThreadPilot().Order());

        await service.SetEnabledAsync(Device(GpuId, disabled: true), enabled: true);
        Assert.Equal([UsbId], service.GetDisabledByThreadPilot());

        // The user enabled it in Device Manager: forgotten, and survives a new service instance.
        this.states.Codes[UsbId] = 0;
        Assert.Empty(service.GetDisabledByThreadPilot());
        this.states.Codes[UsbId] = 22;
        Assert.Empty(this.Create().GetDisabledByThreadPilot());
    }

    [Fact]
    public async Task FailedDisableIsNotRememberedAndUnpluggedDeviceIsKept()
    {
        var service = this.Create();
        this.runner.ExitCodes[NicId] = 5;
        this.states.Codes[NicId] = 0;
        Assert.False((await service.SetEnabledAsync(Device(NicId), enabled: false)).Success);
        Assert.False(File.Exists(this.statePath));

        await service.SetEnabledAsync(Device(UsbId), enabled: false);
        Assert.Empty(service.GetDisabledByThreadPilot());
        this.states.Codes[UsbId] = 22;
        Assert.Equal([UsbId], service.GetDisabledByThreadPilot());
    }

    [Fact]
    public async Task DeviceThatWentOffBeforeTheTimeoutIsRemembered()
    {
        this.runner.ExitCodes[NicId] = -1;
        this.states.Codes[NicId] = 22;

        Assert.False((await this.Create().SetEnabledAsync(Device(NicId), enabled: false)).Success);

        Assert.Equal([NicId], this.Create().GetDisabledByThreadPilot());
    }

    [Fact]
    public async Task DeviceIsRememberedBeforePnpUtilRuns()
    {
        var saved = false;
        this.runner.OnRun = () => saved = File.Exists(this.statePath);

        await this.Create().SetEnabledAsync(Device(NicId), enabled: false);

        Assert.True(saved);
    }

    [Theory]
    [InlineData(14, 1, 22)] // disabled, but Windows completes it at the next restart
    [InlineData(0, 0x401, 22)]
    [InlineData(14, 0, 14)]
    [InlineData(0, null, 0)]
    public void DisableWaitingForARestartCountsAsDisabled(int problemCode, object? configFlags, int expected) =>
        Assert.Equal(expected, WmiDeviceStateReader.EffectiveProblemCode(problemCode, configFlags));

    [Fact]
    public async Task EnableAllKeepsTheEntriesThatFailed()
    {
        var service = this.Create();
        await service.SetEnabledAsync(Device(GpuId), enabled: false);
        await service.SetEnabledAsync(Device(UsbId), enabled: false);
        await service.SetEnabledAsync(Device(NicId), enabled: false);
        this.states.Codes[GpuId] = 22;
        this.states.Codes[UsbId] = 22;
        this.states.Codes[NicId] = 0; // enabled by the user meanwhile
        this.runner.Calls.Clear();
        this.runner.ExitCodes[UsbId] = 1;

        var result = await service.EnableAllDisabledByThreadPilotAsync();

        Assert.False(result.Success);
        Assert.Contains("exit code 1", result.Error);
        Assert.Equal(2, this.runner.Calls.Count);
        Assert.All(this.runner.Calls, call => Assert.Equal("/enable-device", call.Arguments[0]));
        this.states.Codes[GpuId] = 0;
        Assert.Equal([UsbId], this.Create().GetDisabledByThreadPilot());
    }

    [Fact]
    public async Task RestartGoesInOrderAndStopsAtTheFirstFailure()
    {
        this.runner.ExitCodes[UsbId] = 1;
        var result = await this.Create().RestartAsync([Device(GpuId), Device(UsbId, name: "USB"), Device(NicId)]);

        Assert.False(result.Success);
        Assert.Equal([GpuId, UsbId], this.runner.Calls.Select(call => call.Arguments[1]));
        Assert.All(this.runner.Calls, call => Assert.Equal("/restart-device", call.Arguments[0]));
        Assert.StartsWith("Restarted: Device.", result.Error);
        Assert.Contains("Stopped at USB", result.Error);
    }

    [Fact]
    public async Task RestartReportsRebootNeededWhenADeviceCannotRestartLive()
    {
        this.runner.ExitCodes[UsbId] = 3010;
        var result = await this.Create().RestartAsync([Device(GpuId), Device(UsbId)]);

        Assert.True(result.Success);
        Assert.True(result.RestartRequired);
        Assert.Equal(2, this.runner.Calls.Count);
    }

    private static InterruptDevice Device(string id, string deviceClass = "Display", bool disabled = false, string name = "Device") =>
        new(id, name, deviceClass, Working: !disabled, MsiCapable: true, MsiEnabled: true, MessageLimit: null, Policy: 0, AffinityMask: 0,
            ProblemCode: disabled ? InterruptDevice.DisabledProblemCode : 0);

    private DeviceControlService Create() =>
        new(NullLogger<DeviceControlService>.Instance, () => this.admin, this.runner, this.states, this.statePath);

    private sealed record Call(string FileName, IReadOnlyList<string> Arguments);

    private sealed class FakeRunner : IProcessRunner
    {
        public List<Call> Calls { get; } = [];

        public Dictionary<string, int> ExitCodes { get; } = [];

        public Action? OnRun { get; set; }

        public Task<ProcessRunResult> RunAsync(string fileName, IReadOnlyList<string> arguments, TimeSpan timeout)
        {
            this.Calls.Add(new Call(fileName, arguments.ToList()));
            this.OnRun?.Invoke();
            return Task.FromResult(new ProcessRunResult(this.ExitCodes.GetValueOrDefault(arguments[1]), "pnputil output", string.Empty));
        }
    }

    private sealed class FakeStateReader : IDeviceStateReader
    {
        // Missing entry = device not present.
        public Dictionary<string, int> Codes { get; } = [];

        public int? GetProblemCode(string instanceId) => this.Codes.TryGetValue(instanceId, out var code) ? code : null;
    }
}
