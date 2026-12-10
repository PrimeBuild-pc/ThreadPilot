// Compiled into both ThreadPilot.exe and tp.exe (linked file).
namespace ThreadPilot.Cli.Protocol
{
    using System;
    using System.IO;

    /// <summary>
    /// "Start in the tray" handed from tp to the app started by the ThreadPilot_Launch task, which takes no arguments.
    /// A file and not a task argument: any program of the user can run the task, and a marker can only ask for the tray.
    /// </summary>
    public static class CliStartMarker
    {
        private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(30);

        public static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ThreadPilot", "cli-start-tray");

        public static void Write()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, string.Empty);
        }

        /// <summary>True when tp asked for the tray in the last 30 seconds; the marker is removed either way.</summary>
        public static bool TryConsume()
        {
            try
            {
                var info = new FileInfo(FilePath);
                if (!info.Exists)
                {
                    return false;
                }

                var fresh = DateTime.UtcNow - info.LastWriteTimeUtc < MaxAge;
                info.Delete();
                return fresh;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}
