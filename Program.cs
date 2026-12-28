namespace ThreadPilot
{
    using System;
    using System.Runtime.CompilerServices;
    using Microsoft.Extensions.Logging.Abstractions;
    using ThreadPilot.Cli.Protocol;
    using ThreadPilot.Services;

    /// <summary>
    /// Entry point. The broker runs as SYSTEM, so it must end before WPF, the service container or any file of the user is
    /// touched; the same goes for the step Setup runs.
    /// </summary>
    public static class Program
    {
        /// <summary>Setup, after copying the files: replaces the scheduled tasks of versions up to 1.11.0.</summary>
        internal const string MigrateTasksArgument = "--migrate-tasks";

        [STAThread]
        public static int Main(string[] args)
        {
            switch (args)
            {
                case [LaunchTask.BrokerArgument, .. var arguments]:
                    return ElevatedBroker.Run(arguments);
                case [MigrateTasksArgument]:
                    return MigrateTasks();
                default:
                    return RunApp();
            }
        }

        // Not inlined: compiling Main must not load WPF.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RunApp()
        {
            App.Main();
            return Environment.ExitCode;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int MigrateTasks() =>
            !StoreDistribution.IsStoreBuild
                && Environment.IsPrivilegedProcess
                && new LaunchTaskService(NullLogger<LaunchTaskService>.Instance).MigrateAsync().GetAwaiter().GetResult()
                    ? 0
                    : 1;
    }
}
