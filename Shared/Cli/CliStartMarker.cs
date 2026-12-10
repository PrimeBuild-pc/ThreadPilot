// Compiled into both ThreadPilot.exe and tp.exe (linked file).
namespace ThreadPilot.Cli.Protocol
{
    using System;
    using System.IO;

    /// <summary>
    /// "Start in the tray" handed from tp to the app started by the ThreadPilot_Launch task, which takes no arguments.
    /// A file and not a task argument: any program of the user can run the task, and a marker can only ask for the tray.
    /// The elevated app only reads the marker's time, never writes or deletes it: the user controls this path and could
    /// redirect it (junction + object manager link) to make an elevated delete hit any file.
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

        /// <summary>App side (elevated): true when tp asked for the tray in the last 30 seconds. Read only.</summary>
        public static bool IsFresh()
        {
            try
            {
                var info = new FileInfo(FilePath);
                return info.Exists && DateTime.UtcNow - info.LastWriteTimeUtc < MaxAge;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>tp side (not elevated): removes the marker once the app answered or the start failed.</summary>
        public static void Remove()
        {
            try
            {
                File.Delete(FilePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A leftover marker expires on its own after 30 seconds.
            }
        }
    }
}
