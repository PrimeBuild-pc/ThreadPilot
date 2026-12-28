namespace ThreadPilot.Services
{
    using System;
    using System.IO;
    using System.Linq;

    /// <summary>Where an exe that gets administrator rights without a prompt may live: only where no normal program can replace it.</summary>
    public static class InstallPath
    {
        /// <summary>True when the path is inside Program Files.</summary>
        public static bool IsProtected(string? executablePath) => ProtectedRoot(executablePath) != null;

        /// <summary>
        /// Also true to the file: it exists and no folder below Program Files is a junction or link, which could lead to a
        /// folder that normal programs can write to.
        /// </summary>
        public static bool IsProtectedWithoutLinks(string? executablePath) =>
            ProtectedRoot(executablePath) is { } root && ExistsWithoutLinks(Path.GetFullPath(executablePath!), root);

        internal static bool ExistsWithoutLinks(string path, string root)
        {
            try
            {
                for (var current = path; current != null && current.Length > root.Length; current = Path.GetDirectoryName(current))
                {
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    {
                        return false;
                    }
                }

                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static string? ProtectedRoot(string? executablePath)
        {
            if (string.IsNullOrWhiteSpace(executablePath) || !Path.IsPathFullyQualified(executablePath))
            {
                return null;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(executablePath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return null;
            }

            return new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
                .Select(Environment.GetFolderPath)
                .Where(root => !string.IsNullOrWhiteSpace(root))
                .Select(Path.TrimEndingDirectorySeparator)
                .FirstOrDefault(root => fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        }
    }
}
