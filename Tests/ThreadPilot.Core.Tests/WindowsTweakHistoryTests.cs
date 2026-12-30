/*
 * ThreadPilot - Uninstall restore history tests.
 */
namespace ThreadPilot.Core.Tests
{
    using Microsoft.Win32;
    using ThreadPilot.Services;

    public sealed class WindowsTweakHistoryTests
    {
        [Fact]
        public void RestoreEntries_KeepsOnlyUnconnectedAndFailedEntries()
        {
            var path = $@"Software\ThreadPilot.Tests\{Guid.NewGuid():N}";
            try
            {
                using var history = Registry.CurrentUser.CreateSubKey(path);
                foreach (var id in new[] { "restored", "changed", "unplugged", "broken" })
                {
                    history.SetValue(id, 1);
                }

                var residuals = new List<string>();
                var failures = new List<string>();
                WindowsTweakHistory.RestoreEntries(
                    history,
                    (_, id) => id switch
                    {
                        "restored" => true,
                        "changed" => false,
                        "unplugged" => null,
                        _ => throw new InvalidOperationException("refused"),
                    },
                    residuals,
                    failures);

                Assert.Equal(["broken", "unplugged"], history.GetValueNames().Order());
                Assert.Equal(
                    [
                        "changed: a later change was preserved.",
                        "unplugged: the device is not connected, so it was not restored. Recovery entry retained.",
                    ],
                    residuals.Order());
                Assert.StartsWith("broken: restore failed", Assert.Single(failures));
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
            }
        }
    }
}
