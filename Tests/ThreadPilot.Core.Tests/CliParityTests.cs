/*
 * ThreadPilot - GUI/CLI parity: every command a ViewModel exposes must map to a tp command or be excluded on purpose.
 * A feature added to the GUI without a CLI answer fails here.
 */
namespace ThreadPilot.Core.Tests
{
    using System.Reflection;
    using System.Windows.Input;

    public sealed class CliParityTests
    {
        [Fact]
        public void EveryViewModelCommand_IsMappedToTheCli()
        {
            var commands = typeof(App).Assembly.GetTypes()
                .Where(t => t.Namespace == "ThreadPilot.ViewModels" && !t.IsAbstract)
                .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(p => typeof(ICommand).IsAssignableFrom(p.PropertyType))
                    .Select(p => $"{t.Name}.{p.Name}"))
                .ToHashSet(StringComparer.Ordinal);

            var unmapped = commands.Where(c => !CliParity.Map.ContainsKey(c)).Order(StringComparer.Ordinal).ToList();
            var stale = CliParity.Map.Keys.Where(c => !commands.Contains(c)).Order(StringComparer.Ordinal).ToList();

            Assert.True(unmapped.Count == 0, "ViewModel commands without a CLI mapping (add them to CliParity.Map):\n" + string.Join("\n", unmapped));
            Assert.True(stale.Count == 0, "CliParity.Map entries for commands that no longer exist:\n" + string.Join("\n", stale));
        }
    }
}
