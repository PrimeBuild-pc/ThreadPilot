namespace ThreadPilot.Core.Tests;

using System.IO;
using System.Text;
using ThreadPilot.Services;

public sealed class UninstallCleanupTests
{
    [Theory]
    [InlineData("""{"ProcessName":"test","Priority":32,"ProcessorAffinity":7}""", true)]
    [InlineData("""{"Settings":{},"Rules":[],"CoreMasks":[]}""", false)]
    [InlineData("{broken", false)]
    public void CleanupDistinguishesProcessProfilesFromExports(string json, bool expected)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(json)).ToArray());
        Assert.Equal(expected, UninstallCleanup.IsProcessProfile(stream));
    }

    [Fact]
    public void CleanupRemovesInterruptFilesButKeepsTheDisabledDeviceList()
    {
        var folder = Directory.CreateTempSubdirectory("tp-uninstall-").FullName;
        try
        {
            var root = Directory.CreateDirectory(Path.Combine(folder, "roaming")).FullName;
            var temp = Directory.CreateDirectory(Path.Combine(folder, "temp")).FullName;
            File.WriteAllText(Path.Combine(root, "interrupt_baseline.json"), "{}");
            File.WriteAllText(Path.Combine(root, "interrupt_tweaks.json"), "{}");
            var disabled = Path.Combine(root, "disabled_devices.json");
            File.WriteAllText(disabled, "[]");

            UninstallCleanup.RemoveUserData(root, Path.Combine(folder, "local"), temp, []);
            Assert.Equal([disabled], Directory.GetFiles(root));

            File.Delete(disabled);
            var residuals = new List<string>();
            File.WriteAllText(Path.Combine(root, "interrupt_baseline.json"), "{}");
            File.WriteAllText(Path.Combine(root, "toast-icon.png"), string.Empty);
            var local = Directory.CreateDirectory(Path.Combine(folder, "local")).FullName;
            File.WriteAllText(Path.Combine(local, "cli-start-tray"), string.Empty);
            UninstallCleanup.RemoveUserData(root, local, temp, residuals);
            Assert.Empty(residuals);
            Assert.False(Directory.Exists(root));
            Assert.False(Directory.Exists(local));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, 3, true)] // UAC on, normal Explorer
    [InlineData(false, 1, true)] // standard user
    [InlineData(true, 1, true)] // UAC off
    [InlineData(true, 2, false)] // UAC on, Explorer run as administrator
    public void CleanupRefusesOnlyAnElevatedShellWithALimitedHalf(bool administrator, int elevationType, bool expected) =>
        Assert.Equal(expected, UninstallCleanup.IsSafeShellToken(administrator, elevationType));

    [Theory]
    [InlineData("SETTINGS.JSON", true)]
    [InlineData("settings.json.bak", true)]
    [InlineData(".settings.json.002b3091041f4e929d7d4b35f4b97320.tmp", true)]
    [InlineData("settings.json.corrupt-20270101120000", true)]
    [InlineData("settings.json.unreadable.20270101120000000.002b3091041f4e929d7d4b35f4b97320", true)]
    [InlineData("other.json.corrupt-20270101120000", false)]
    [InlineData(".settings.json.random.tmp", false)]
    [InlineData(".export.json.002b3091041f4e929d7d4b35f4b97320.tmp", false)]
    [InlineData("device_tweak_backups.json.bak", false)]
    public void CleanupRecognizesOnlyTheDataFileAndItsAtomicArtifacts(string name, bool expected)
    {
        Assert.Equal(expected, UninstallCleanup.MatchesDataArtifact(name,
            candidate => candidate.Equals("settings.json", StringComparison.OrdinalIgnoreCase)));
    }
}
