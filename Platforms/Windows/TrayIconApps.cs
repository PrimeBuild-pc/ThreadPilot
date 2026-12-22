namespace ThreadPilot.Platforms.Windows
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Security;
    using Microsoft.Win32;
    using ThreadPilot.Models;

    /// <summary>
    /// Finds the apps running in the notification area. Windows has no API to list the icons of other
    /// processes, but Windows 11 records every program that has put one there.
    /// </summary>
    /// <remarks>
    /// Limits: Windows 10 has no such record, so tray-only apps stay hidden there. The record outlives the
    /// icon, so a program that showed one once still counts while it runs.
    /// </remarks>
    internal static class TrayIconApps
    {
        private const string SettingsKey = @"Control Panel\NotifyIconSettings";

        // They host other things or are the shell itself: an icon once shown says nothing about them.
        private static readonly string[] Hosts = { "explorer.exe", "rundll32.exe", "dotnet.exe" };

        private const long CacheMilliseconds = 30_000;

        // Replaced as a whole and never mutated, so overlapping enumerations can share it.
        private static volatile Snapshot? cache;

        /// <summary>Gets the programs on record, read again at most every 30 seconds.</summary>
        public static IReadOnlySet<string> ReadExecutablePaths()
        {
            var current = cache;
            if (current == null || Environment.TickCount64 - current.ReadAt >= CacheMilliseconds)
            {
                cache = current = new Snapshot(ReadSafely(ReadRegistry), Environment.TickCount64);
            }

            return current.Paths;
        }

        // The filter is optional: a record that cannot be read must not fail the process list.
        internal static HashSet<string> ReadSafely(Action<HashSet<string>> read)
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                read(paths);
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
            {
                // Keep what was read so far.
            }

            return paths;
        }

        private static void ReadRegistry(HashSet<string> paths)
        {
            using var settings = Registry.CurrentUser.OpenSubKey(SettingsKey);
            foreach (var name in settings?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                using var icon = settings!.OpenSubKey(name);
                if (icon?.GetValue("ExecutablePath") is string path && !Hosts.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
                {
                    paths.Add(ExpandKnownFolder(path));
                }
            }
        }

        /// <summary>Marks one process, the oldest, of each tray program that shows no window.</summary>
        public static void Mark(IEnumerable<ProcessModel> processes, IReadOnlySet<string> trayPaths)
        {
            // Browsers and Electron apps run many processes from one executable: listing them all would
            // bury the list, and the one they were started as is the app.
            foreach (var app in processes.Where(p => trayPaths.Contains(p.ExecutablePath)).GroupBy(p => p.ExecutablePath, StringComparer.OrdinalIgnoreCase))
            {
                if (!app.Any(p => p.HasVisibleWindow))
                {
                    app.OrderBy(p => p.StartTimeUtc ?? DateTime.MaxValue).First().IsTrayApp = true;
                }
            }
        }

        // Paths under the system folders are stored as "{known folder id}\rest".
        internal static string ExpandKnownFolder(string path)
        {
            var end = path.IndexOf('}');
            if (!path.StartsWith('{') || end < 0 || !Guid.TryParse(path.AsSpan(0, end + 1), out var id))
            {
                return path;
            }

            var folder = id.ToString().ToUpperInvariant() switch
            {
                "6D809377-6AF0-444B-8957-A3773F02200E" => Environment.GetEnvironmentVariable("ProgramW6432"),
                "7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E" => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "F38BF404-1D43-42F2-9305-67DE0B28FC23" => Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "1AC14E77-02E7-4E5D-B744-2EB1AE5198B7" => Environment.GetFolderPath(Environment.SpecialFolder.System),
                "D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27" => Environment.GetFolderPath(Environment.SpecialFolder.SystemX86),
                _ => null,
            };
            return folder == null ? path : folder + path[(end + 1)..];
        }

        private sealed record Snapshot(HashSet<string> Paths, long ReadAt);
    }
}
