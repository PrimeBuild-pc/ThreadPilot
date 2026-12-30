namespace ThreadPilot.Core.Tests
{
    using System.Diagnostics;
    using Microsoft.Extensions.Logging.Abstractions;
    using Moq;
    using ThreadPilot.Models;
    using ThreadPilot.Services;

    public sealed class ForegroundMaskShortcutServiceTests
    {
        [Fact]
        public async Task ApplyAsync_WithoutForegroundProcess_ChangesNothing()
        {
            var harness = new Harness();
            harness.Foreground.Setup(service => service.TryGetForegroundProcessId()).Returns((int?)null);

            var result = await harness.Service.ApplyAsync();

            Assert.False(result.Success);
            harness.VerifyNothingApplied();
        }

        [Theory]
        [InlineData(false, false)] // refused by name
        [InlineData(true, true)] // the live process is protected
        public async Task ApplyAsync_OnProtectedProcess_ChangesNothing(bool nameAllowed, bool isProtected)
        {
            var harness = new Harness();
            harness.Security.Setup(service => service.ValidateProcessOperation("game", "SetProcessAffinity")).Returns(nameAllowed);
            harness.Security.Setup(service => service.IsProtected(It.IsAny<Process>())).Returns(isProtected);

            var result = await harness.Service.ApplyAsync();

            Assert.False(result.Success);
            harness.VerifyNothingApplied();
        }

        [Fact]
        public async Task ApplyAsync_WithoutChosenMask_ChangesNothing()
        {
            var harness = new Harness();
            harness.Settings.ShortcutCpuMaskId = string.Empty;

            var result = await harness.Service.ApplyAsync();

            Assert.False(result.Success);
            harness.VerifyNothingApplied();
        }

        [Fact]
        public async Task ApplyAsync_AppliesTheChosenMaskWithTheDefaultMode()
        {
            var harness = new Harness();

            var result = await harness.Service.ApplyAsync();

            Assert.True(result.Success);
            harness.Affinity.Verify(
                service => service.ApplyCoreMaskAsync(harness.Process, harness.Mask, harness.Settings.DefaultCpuAssignmentMode, It.IsAny<CancellationToken>()),
                Times.Once);
            harness.Masks.Verify(service => service.RegisterMaskApplication(harness.Process.ProcessId, harness.Mask.Id), Times.Once);
        }

        [Fact]
        public async Task ClearAsync_WithoutRememberedState_ReleasesToAllCores()
        {
            var harness = new Harness();

            var result = await harness.Service.ClearAsync();

            Assert.True(result.Success);
            harness.Processes.Verify(service => service.ClearProcessCpuSetAsync(harness.Process), Times.Once);
            harness.Affinity.Verify(
                service => service.ApplyCoreMaskAsync(harness.Process, harness.AllCores, CpuAssignmentMode.AffinityMask, It.IsAny<CancellationToken>()),
                Times.Once);
            harness.Masks.Verify(service => service.UnregisterMaskApplication(harness.Process.ProcessId), Times.Once);
        }

        private sealed class Harness
        {
            public Harness()
            {
                using var current = System.Diagnostics.Process.GetCurrentProcess();

                // Any live PID other than our own: the service never targets ThreadPilot itself.
                this.Process = new ProcessModel { ProcessId = current.Id + 1, Name = "game" };
                this.Settings = new ApplicationSettingsModel { ShortcutCpuMaskId = this.Mask.Id };

                this.Foreground.Setup(service => service.TryGetForegroundProcessId()).Returns(this.Process.ProcessId);
                this.Processes.Setup(service => service.GetProcessByIdAsync(this.Process.ProcessId)).ReturnsAsync(this.Process);
                this.Security.Setup(service => service.ValidateProcessOperation("game", "SetProcessAffinity")).Returns(true);
                this.Masks.Setup(service => service.GetMaskById(this.Mask.Id)).Returns(this.Mask);
                this.Masks.Setup(service => service.GetAllCoresMask()).Returns(this.AllCores);
                this.Affinity
                    .Setup(service => service.ApplyCoreMaskAsync(this.Process, It.IsAny<CoreMask>(), It.IsAny<CpuAssignmentMode>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(AffinityApplyResult.Succeeded(1, 1));
                var settingsService = new Mock<IApplicationSettingsService>();
                settingsService.SetupGet(service => service.Settings).Returns(this.Settings);

                this.Service = new ForegroundMaskShortcutService(
                    this.Foreground.Object,
                    this.Processes.Object,
                    this.Security.Object,
                    this.Masks.Object,
                    this.Affinity.Object,
                    settingsService.Object,
                    NullLogger<ForegroundMaskShortcutService>.Instance);
            }

            public Mock<IForegroundProcessService> Foreground { get; } = new();

            public Mock<IProcessService> Processes { get; } = new();

            public Mock<ISecurityService> Security { get; } = new();

            public Mock<ICoreMaskService> Masks { get; } = new();

            public Mock<IProcessAffinityApplyCoordinator> Affinity { get; } = new();

            public ApplicationSettingsModel Settings { get; }

            public ProcessModel Process { get; }

            public CoreMask Mask { get; } = new() { Name = "P-cores" };

            public CoreMask AllCores { get; } = new() { Name = "All" };

            public ForegroundMaskShortcutService Service { get; }

            public void VerifyNothingApplied() => this.Affinity.Verify(
                service => service.ApplyCoreMaskAsync(It.IsAny<ProcessModel>(), It.IsAny<CoreMask>(), It.IsAny<CpuAssignmentMode>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }
    }
}
